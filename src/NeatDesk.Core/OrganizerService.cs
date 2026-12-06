using NeatDesk.Core.Classification;
using NeatDesk.Core.Configuration;
using NeatDesk.Core.Execution;
using NeatDesk.Core.History;
using NeatDesk.Core.Models;
using NeatDesk.Core.Planning;
using NeatDesk.Core.Safety;
using NeatDesk.Core.Scanning;

namespace NeatDesk.Core;

/// <summary>The one entry point the UI (or a future CLI / scheduler) talks to.</summary>
public sealed class OrganizerService : IDisposable
{
    private readonly SafetyGuard _guard;
    private readonly FolderScanner _scanner;
    private readonly PlanBuilder _planner;
    private readonly MoveExecutor _executor;
    private readonly UndoService _undo;
    private readonly SqliteJournal _journal;
    private readonly ConfigStore _config;

    public OrganizerService(string? dataDir = null, SafetyGuard? guard = null,
        IEnumerable<IClassificationSignal>? extraSignals = null)
    {
        DataDirectory = dataDir ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NeatDesk");
        _config = new ConfigStore(DataDirectory);
        Rules = _config.LoadRules();
        Settings = _config.LoadSettings();

        _guard = guard ?? SafetyGuard.CreateDefault();
        _scanner = new FolderScanner(_guard);
        _planner = new PlanBuilder(Rules, ClassificationEngine.CreateDefault(Rules, extraSignals));
        _journal = new SqliteJournal(Path.Combine(DataDirectory, "history.db"));
        _executor = new MoveExecutor(_guard, _journal);
        _undo = new UndoService(_journal);
    }

    public string DataDirectory { get; }
    public RuleSet Rules { get; }
    public AppSettings Settings { get; }
    public string RulesPath => _config.RulesPath;

    public void SaveSettings() => _config.SaveSettings(Settings);

    public GuardResult ValidateFolder(string? path) => _guard.CheckTarget(path);

    public Task<AnalysisResult> AnalyzeAsync(string root, CancellationToken ct = default) => Task.Run(() =>
    {
        var check = _guard.CheckTarget(root);
        if (!check.Allowed) throw new InvalidOperationException(check.Reason);
        var snapshot = _scanner.Scan(root, ct);
        return new AnalysisResult(snapshot, _planner.Build(snapshot, Settings.DateGrouping, Settings.GroupBySubject));
    }, ct);

    public Task<SessionResult> ExecuteAsync(OrganizationPlan plan, IProgress<ExecuteProgress>? progress = null,
        CancellationToken ct = default) => Task.Run(() => _executor.Execute(plan, progress, ct));

    public void RecordScoreAfter(string sessionId, int score) => _journal.SetScoreAfter(sessionId, score);

    public IReadOnlyList<SessionRecord> GetSessions() => _journal.GetSessions();
    public IReadOnlyList<SessionRecord> GetRestorableSessions() => _undo.RestorableSessions();
    public IReadOnlyList<OperationRecord> GetOperations(string sessionId) => _journal.GetOperations(sessionId);

    public Task<UndoResult> UndoAsync(string sessionId, CancellationToken ct = default) =>
        Task.Run(() => _undo.Undo(sessionId, ct));

    public Task<UndoResult> UndoAllAsync(CancellationToken ct = default) => Task.Run(() => _undo.UndoAll(ct));

    public void Dispose() => _journal.Dispose();
}
