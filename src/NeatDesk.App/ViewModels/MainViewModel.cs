using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using NeatDesk.Core;
using NeatDesk.Core.History;
using NeatDesk.Core.Models;

namespace NeatDesk.App.ViewModels;

public sealed record PreviewItem(string Name, string GoesTo, string Category, string Reason, string SizeText);

public sealed record SessionRow(string Id, string When, string Folder, string Summary, bool CanRestore);

public partial class MainViewModel : ObservableObject, IDisposable
{
    private const string AllCategories = "All categories";

    private readonly OrganizerService _service = new();
    private OrganizationPlan? _plan;
    private CancellationTokenSource? _cts;

    public MainViewModel()
    {
        PreviewView = CollectionViewSource.GetDefaultView(PreviewItems);
        PreviewView.Filter = o => o is PreviewItem p && Matches(p);
        _dateGroupingIndex = (int)_service.Settings.DateGrouping;
        _groupBySubject = _service.Settings.GroupBySubject;
        RefreshSessions();
    }

    public ObservableCollection<PreviewItem> PreviewItems { get; } = [];
    public ICollectionView PreviewView { get; }
    public ObservableCollection<string> Categories { get; } = [AllCategories];
    public ObservableCollection<SessionRow> Sessions { get; } = [];
    public string DataFolder => _service.DataDirectory;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AnalyzeCommand))]
    private string? _folderPath;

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
    [ObservableProperty] private string _emptyText = "Select a folder, then Analyze to see what would be organized.";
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
    [ObservableProperty] private int _dateGroupingIndex;
    [ObservableProperty] private bool _groupBySubject;

    partial void OnSearchTextChanged(string value) => PreviewView.Refresh();
    partial void OnSelectedCategoryChanged(string value) => PreviewView.Refresh();

    partial void OnGroupBySubjectChanged(bool value)
    {
        _service.Settings.GroupBySubject = value;
        SettingChanged();
    }

    partial void OnDateGroupingIndexChanged(int value)
    {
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

    [RelayCommand(CanExecute = nameof(NotBusy))]
    private void SelectFolder()
    {
        var dialog = new OpenFolderDialog { Title = "Select a folder to organize" };
        if (dialog.ShowDialog() != true) return;

        var check = _service.ValidateFolder(dialog.FolderName);
        if (!check.Allowed)
        {
            StatusText = check.Reason!;
            return;
        }
        FolderPath = dialog.FolderName;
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
            if (result.Failed > 0) text += $" {result.Failed:N0} could not be moved (in use or no permission).";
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
    private async Task RestoreAllAsync()
    {
        var answer = MessageBox.Show(
            "Put back every file NeatDesk has ever moved, across all sessions?",
            "Restore all", MessageBoxButton.OKCancel, MessageBoxImage.Question);
        if (answer == MessageBoxResult.OK) await RestoreAsync(() => _service.UndoAllAsync(), null);
    }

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
    private void OpenRules()
    {
        try
        {
            Process.Start(new ProcessStartInfo("notepad.exe", $"\"{_service.RulesPath}\"") { UseShellExecute = false });
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException)
        {
            StatusText = "Could not open the rules file: " + _service.RulesPath;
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
            StatusText = e.Message;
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

        PreviewItems.Clear();
        foreach (var m in plan.Moves)
        {
            var folder = Path.GetRelativePath(plan.Root, Path.GetDirectoryName(m.Destination)!);
            PreviewItems.Add(new PreviewItem(
                m.IsDirectory ? Path.GetFileName(m.Source) + "\\" : Path.GetFileName(m.Source),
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
        PreviewView.Refresh();
    }

    private void ClearPlan()
    {
        _plan = null;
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
