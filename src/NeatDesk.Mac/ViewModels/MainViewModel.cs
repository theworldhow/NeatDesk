using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NeatDesk.Core;
using NeatDesk.Core.History;
using NeatDesk.Core.Models;

namespace NeatDesk.Mac.ViewModels;

public sealed record PreviewItem(string Name, string GoesTo, string Category, string Reason, string SizeText);

public sealed record SessionRow(string Id, string When, string Folder, string Summary, bool CanRestore);

public partial class MainViewModel : ObservableObject, IDisposable
{
    private const string AllCategories = "All categories";

    private readonly OrganizerService _service = new();
    private readonly Func<Task<string?>> _pickFolder;
    private readonly List<PreviewItem> _allItems = [];
    private OrganizationPlan? _plan;
    private CancellationTokenSource? _cts;

    public MainViewModel(Func<Task<string?>> pickFolder)
    {
        _pickFolder = pickFolder;
        _dateGroupingIndex = (int)_service.Settings.DateGrouping;
        _groupBySubject = _service.Settings.GroupBySubject;
        RefreshSessions();
    }

    /// <summary>Design-time and test constructor.</summary>
    public MainViewModel() : this(() => Task.FromResult<string?>(null)) { }

    public ObservableCollection<PreviewItem> PreviewItems { get; } = [];
    public ObservableCollection<string> Categories { get; } = [AllCategories];
    public ObservableCollection<SessionRow> Sessions { get; } = [];
    public string DataFolderText => $"Settings and history are stored in {_service.DataDirectory}";
    public string VersionText => $"Version {typeof(MainViewModel).Assembly.GetName().Version?.ToString(3)}";

    public string[] DateGroupingOptions { get; } =
        ["Off", "By year (Images/2026)", "By year and month (Images/2026-11)"];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AnalyzeCommand), nameof(RevealFolderCommand))]
    [NotifyPropertyChangedFor(nameof(FolderText))]
    private string? _folderPath;

    public string FolderText => FolderPath ?? "No folder selected";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SelectFolderCommand), nameof(AnalyzeCommand), nameof(OrganizeCommand),
        nameof(UndoLastCommand), nameof(RestoreSessionCommand), nameof(RestoreAllCommand))]
    private bool _isBusy;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OrganizeCommand))]
    private bool _hasMoves;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UndoLastCommand), nameof(RestoreAllCommand))]
    private bool _canUndo;

    [ObservableProperty] private string _statusText = "Select a folder to begin.";
    [ObservableProperty] private string _emptyText = "Select a folder (or drop one here), then Analyze to see what would be organized.";
    [ObservableProperty] private bool _showEmpty = true;
    [ObservableProperty] private string _scoreText = "–";
    [ObservableProperty] private string _clutterText = "–";
    [ObservableProperty] private string _summaryText = "";
    [ObservableProperty] private double _progressValue;
    [ObservableProperty] private double _progressMax = 1;
    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private string _selectedCategory = AllCategories;
    [ObservableProperty] private bool _isHistoryOpen;
    [ObservableProperty] private bool _isSettingsOpen;
    [ObservableProperty] private bool _isConfirmRestoreAllOpen;
    [ObservableProperty] private bool _isAboutOpen;
    [ObservableProperty] private int _dateGroupingIndex;
    [ObservableProperty] private bool _groupBySubject;

    partial void OnSearchTextChanged(string value) => ApplyFilter();
    partial void OnSelectedCategoryChanged(string value) => ApplyFilter();

    partial void OnGroupBySubjectChanged(bool value)
    {
        _service.Settings.GroupBySubject = value;
        SettingChanged();
    }

    partial void OnDateGroupingIndexChanged(int value)
    {
        if (value < 0) return;
        _service.Settings.DateGrouping = (DateGrouping)value;
        SettingChanged();
    }

    private void SettingChanged()
    {
        _service.SaveSettings();
        if (_plan is not null)
        {
            ClearPlan();
            StatusText = "Setting changed. Analyze again to refresh the preview.";
        }
    }

    private bool NotBusy() => !IsBusy;
    private bool CanAnalyze() => !IsBusy && !string.IsNullOrEmpty(FolderPath);
    private bool CanOrganize() => !IsBusy && HasMoves;
    private bool CanUndoNow() => !IsBusy && CanUndo;
    private bool HasFolder() => !string.IsNullOrEmpty(FolderPath);

    [RelayCommand(CanExecute = nameof(NotBusy))]
    private async Task SelectFolderAsync() => UseFolder(await _pickFolder());

    /// <summary>Sets the folder to organize, from the picker, a folder dropped on the window, or the command line.</summary>
    public void UseFolder(string? picked)
    {
        if (string.IsNullOrEmpty(picked) || IsBusy) return;
        if (picked.Length > 1) picked = picked.TrimEnd('/');

        var check = _service.ValidateFolder(picked);
        if (!check.Allowed)
        {
            StatusText = check.Reason!;
            return;
        }
        FolderPath = picked;
        ClearPlan();
        StatusText = "Folder selected. Click Analyze to preview.";
    }

    [RelayCommand(CanExecute = nameof(CanAnalyze))]
    private async Task AnalyzeAsync()
    {
        await RunBusyAsync("Analyzing…", async ct =>
        {
            var analysis = await _service.AnalyzeAsync(FolderPath!, ct);
            ShowAnalysis(analysis, scoreBefore: null);
            StatusText = analysis.Plan.Moves.Count == 0
                ? "This folder is already organized. Nothing to move."
                : $"{analysis.Plan.Moves.Count:N0} items ready to organize. Review the preview, then click Organize.";
        });
    }

    [RelayCommand(CanExecute = nameof(CanOrganize))]
    private async Task OrganizeAsync()
    {
        var plan = _plan;
        if (plan is null) return;

        await RunBusyAsync("Organizing…", async ct =>
        {
            ProgressMax = plan.Moves.Count;
            var progress = new Progress<ExecuteProgress>(p =>
            {
                ProgressValue = p.Done;
                if (p.Current.Length > 0) StatusText = $"Moving {p.Done + 1:N0} of {p.Total:N0}: {p.Current}";
            });
            var result = await _service.ExecuteAsync(plan, progress, ct);

            var after = await _service.AnalyzeAsync(plan.Root, CancellationToken.None);
            if (result.SessionId is not null)
                _service.RecordScoreAfter(result.SessionId, after.Plan.ScoreBefore.Organization);
            ShowAnalysis(after, plan.ScoreBefore.Organization);
            RefreshSessions();

            var text = $"Organized {result.Moved:N0} items.";
            if (result.Cancelled) text += " Stopped early.";
            if (result.Skipped > 0) text += $" {result.Skipped:N0} skipped.";
            if (result.Failed > 0)
                text += $" {result.Failed:N0} could not be moved (in use, or NeatDesk needs folder access in System Settings › Privacy & Security).";
            StatusText = text + " Use Undo to put everything back.";
        });
    }

    [RelayCommand(CanExecute = nameof(CanUndoNow))]
    private async Task UndoLastAsync()
    {
        var last = _service.GetRestorableSessions().FirstOrDefault();
        if (last is not null) await RestoreAsync(() => _service.UndoAsync(last.Id), last.RootPath);
    }

    [RelayCommand(CanExecute = nameof(NotBusy))]
    private async Task RestoreSessionAsync(SessionRow? row)
    {
        if (row is null) return;
        await RestoreAsync(() => _service.UndoAsync(row.Id), row.Folder);
    }

    [RelayCommand(CanExecute = nameof(CanUndoNow))]
    private void RestoreAll() => IsConfirmRestoreAllOpen = true;

    [RelayCommand]
    private async Task ConfirmRestoreAllAsync()
    {
        IsConfirmRestoreAllOpen = false;
        await RestoreAsync(() => _service.UndoAllAsync(), null);
    }

    [RelayCommand]
    private void CancelRestoreAll() => IsConfirmRestoreAllOpen = false;

    [RelayCommand]
    private void Cancel() => _cts?.Cancel();

    [RelayCommand]
    private void ToggleHistory()
    {
        IsSettingsOpen = false;
        if (!IsHistoryOpen) RefreshSessions();
        IsHistoryOpen = !IsHistoryOpen;
    }

    [RelayCommand]
    private void ToggleSettings()
    {
        IsHistoryOpen = false;
        IsSettingsOpen = !IsSettingsOpen;
    }

    [RelayCommand]
    private void CloseAbout() => IsAboutOpen = false;

    /// <summary>Opens rules.json in the default text editor (TextEdit unless the user chose another).</summary>
    [RelayCommand]
    private void OpenRules()
    {
        if (!Open("-t", _service.RulesPath))
            StatusText = "Could not open the rules file: " + _service.RulesPath;
    }

    [RelayCommand(CanExecute = nameof(HasFolder))]
    private void RevealFolder()
    {
        if (FolderPath is not null) Open(FolderPath);
    }

    private static bool Open(params string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo("/usr/bin/open") { UseShellExecute = false };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            return p is not null;
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }

    private async Task RestoreAsync(Func<Task<UndoResult>> undo, string? folder)
    {
        await RunBusyAsync("Restoring…", async _ =>
        {
            var result = await undo();
            RefreshSessions();
            var text = $"Restored {result.Restored:N0} items to where they were.";
            if (result.Problems > 0) text += $" {result.Problems:N0} could not be restored: {result.Messages.FirstOrDefault()}";
            StatusText = text;

            if (FolderPath is not null && (folder is null || string.Equals(folder, FolderPath, StringComparison.OrdinalIgnoreCase)))
                ShowAnalysis(await _service.AnalyzeAsync(FolderPath, CancellationToken.None), scoreBefore: null);
        });
    }

    private async Task RunBusyAsync(string status, Func<CancellationToken, Task> work)
    {
        IsBusy = true;
        ProgressValue = 0;
        StatusText = status;
        _cts = new CancellationTokenSource();
        try
        {
            await work(_cts.Token);
        }
        catch (OperationCanceledException)
        {
            StatusText = "Cancelled.";
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            StatusText = e is UnauthorizedAccessException
                ? "macOS denied access to this folder. Allow NeatDesk in System Settings › Privacy & Security › Files and Folders, then try again."
                : e.Message;
        }
        finally
        {
            _cts.Dispose();
            _cts = null;
            ProgressValue = 0;
            IsBusy = false;
        }
    }

    private void ShowAnalysis(AnalysisResult analysis, int? scoreBefore)
    {
        var (snapshot, plan) = (analysis.Snapshot, analysis.Plan);
        _plan = plan;

        _allItems.Clear();
        foreach (var m in plan.Moves)
        {
            var folder = Path.GetRelativePath(plan.Root, Path.GetDirectoryName(m.Destination)!);
            _allItems.Add(new PreviewItem(
                m.IsDirectory ? Path.GetFileName(m.Source) + "/" : Path.GetFileName(m.Source),
                folder, m.Category, m.Reason, FormatSize(m.Size)));
        }

        var selected = SelectedCategory;
        Categories.Clear();
        Categories.Add(AllCategories);
        foreach (var c in plan.Moves.Select(m => m.Category).Distinct().Order()) Categories.Add(c);
        SelectedCategory = Categories.Contains(selected) ? selected : AllCategories;

        HasMoves = plan.Moves.Count > 0;
        ShowEmpty = !HasMoves;
        EmptyText = "Nothing to organize here. Loose files are already in their folders.";

        ScoreText = scoreBefore is int before
            ? $"{before}% → {plan.ScoreBefore.Organization}%"
            : HasMoves
                ? $"{plan.ScoreBefore.Organization}% → {plan.ScoreAfterProjected.Organization}% after"
                : $"{plan.ScoreBefore.Organization}%";
        ClutterText = $"{plan.ScoreBefore.Clutter}%";
        SummaryText =
            $"{snapshot.TotalFiles:N0} files · {snapshot.TotalFolders:N0} folders · {FormatSize(snapshot.TotalBytes)} · " +
            $"{plan.Moves.Count:N0} to organize · {plan.CategoriesToCreate.Count:N0} new folders";
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        PreviewItems.Clear();
        foreach (var item in _allItems.Where(Matches)) PreviewItems.Add(item);
    }

    private void ClearPlan()
    {
        _plan = null;
        _allItems.Clear();
        PreviewItems.Clear();
        HasMoves = false;
        ShowEmpty = true;
        EmptyText = "Click Analyze to see what would be organized.";
        ScoreText = "–";
        ClutterText = "–";
        SummaryText = "";
    }

    private void RefreshSessions()
    {
        var restorable = _service.GetRestorableSessions().Select(s => s.Id).ToHashSet();
        Sessions.Clear();
        foreach (var s in _service.GetSessions())
        {
            var score = s is { ScoreBefore: int b, ScoreAfter: int a } ? $" · score {b}% → {a}%" : "";
            Sessions.Add(new SessionRow(
                s.Id,
                s.StartedUtc.ToLocalTime().ToString("g"),
                s.RootPath,
                $"{s.FilesMoved:N0} moved · {Describe(s.Status)}{score}",
                restorable.Contains(s.Id)));
        }
        CanUndo = restorable.Count > 0;
    }

    private static string Describe(string status) => status switch
    {
        SessionStatus.Undone => "restored",
        SessionStatus.PartiallyUndone => "partly restored",
        SessionStatus.Cancelled => "stopped early",
        SessionStatus.Running => "interrupted",
        _ => "organized",
    };

    private bool Matches(PreviewItem p)
    {
        if (SelectedCategory != AllCategories && p.Category != SelectedCategory) return false;
        var q = SearchText.Trim();
        return q.Length == 0
               || p.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
               || p.GoesTo.Contains(q, StringComparison.OrdinalIgnoreCase)
               || p.Reason.Contains(q, StringComparison.OrdinalIgnoreCase);
    }

    private static string FormatSize(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var i = 0;
        while (value >= 1024 && i < units.Length - 1) { value /= 1024; i++; }
        return i == 0 ? $"{bytes} B" : $"{value:0.#} {units[i]}";
    }

    public void Dispose()
    {
        _cts?.Cancel();
        _service.Dispose();
    }
}
