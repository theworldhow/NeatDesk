using Microsoft.Data.Sqlite;

namespace NeatDesk.Core.History;

public static class OpKind
{
    public const string MoveFile = "MoveFile";
    public const string MoveDirectory = "MoveDirectory";
    public const string CreateDirectory = "CreateDirectory";
}

public static class OpStatus
{
    public const string Pending = "Pending";
    public const string Done = "Done";
    public const string Failed = "Failed";
    public const string Skipped = "Skipped";
    public const string Undone = "Undone";
}

public static class SessionStatus
{
    public const string Running = "Running";
    public const string Completed = "Completed";
    public const string Cancelled = "Cancelled";
    public const string Undone = "Undone";
    public const string PartiallyUndone = "PartiallyUndone";
}

public sealed record SessionRecord(
    string Id, string RootPath, DateTime StartedUtc, DateTime? CompletedUtc, string Status,
    int FilesMoved, int? ScoreBefore, int? ScoreAfter);

public sealed record OperationRecord(
    long Id, string SessionId, int Seq, string Kind, string SourcePath, string DestPath,
    string? Category, string? Reason, long SizeBytes, DateTime TimestampUtc, string Status, string? Error);

/// <summary>Durable record of every operation, written before the operation happens.</summary>
public interface IOperationJournal
{
    string BeginSession(string rootPath, int scoreBefore);
    long Record(string sessionId, int seq, string kind, string source, string dest,
        string? category, string? reason, long size, string status);
    void SetOperationStatus(long operationId, string status, string? error = null);
    void CompleteSession(string sessionId, string status, int filesMoved);
    void SetSessionStatus(string sessionId, string status);
    void SetScoreAfter(string sessionId, int scoreAfter);
    IReadOnlyList<SessionRecord> GetSessions();
    IReadOnlyList<OperationRecord> GetOperations(string sessionId);
}

public sealed class SqliteJournal : IOperationJournal, IDisposable
{
    private readonly SqliteConnection _db;
    private readonly object _gate = new();

    public SqliteJournal(string dbPath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(dbPath))!);
        _db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dbPath, Pooling = false }.ToString());
        _db.Open();
        Execute("""
            PRAGMA journal_mode=WAL;
            PRAGMA synchronous=FULL;
            CREATE TABLE IF NOT EXISTS Session (
              Id TEXT PRIMARY KEY,
              RootPath TEXT NOT NULL,
              StartedUtc TEXT NOT NULL,
              CompletedUtc TEXT,
              Status TEXT NOT NULL,
              FilesMoved INTEGER NOT NULL DEFAULT 0,
              ScoreBefore INTEGER,
              ScoreAfter INTEGER
            );
            CREATE TABLE IF NOT EXISTS Operation (
              Id INTEGER PRIMARY KEY AUTOINCREMENT,
              SessionId TEXT NOT NULL REFERENCES Session(Id),
              Seq INTEGER NOT NULL,
              Kind TEXT NOT NULL,
              SourcePath TEXT NOT NULL,
              DestPath TEXT NOT NULL,
              Category TEXT,
              Reason TEXT,
              SizeBytes INTEGER,
              TimestampUtc TEXT NOT NULL,
              Status TEXT NOT NULL,
              Error TEXT
            );
            CREATE INDEX IF NOT EXISTS IX_Operation_Session ON Operation(SessionId, Seq);
            """);
    }

    public string BeginSession(string rootPath, int scoreBefore)
    {
        var id = Guid.NewGuid().ToString("N");
        Execute("INSERT INTO Session (Id, RootPath, StartedUtc, Status, ScoreBefore) VALUES ($id, $root, $at, $st, $score)",
            ("$id", id), ("$root", rootPath), ("$at", Now()), ("$st", SessionStatus.Running), ("$score", scoreBefore));
        return id;
    }

    public long Record(string sessionId, int seq, string kind, string source, string dest,
        string? category, string? reason, long size, string status)
    {
        lock (_gate)
        {
            using var cmd = Command("""
                INSERT INTO Operation (SessionId, Seq, Kind, SourcePath, DestPath, Category, Reason, SizeBytes, TimestampUtc, Status)
                VALUES ($s, $seq, $kind, $src, $dst, $cat, $why, $size, $at, $st);
                SELECT last_insert_rowid();
                """,
                ("$s", sessionId), ("$seq", seq), ("$kind", kind), ("$src", source), ("$dst", dest),
                ("$cat", category), ("$why", reason), ("$size", size), ("$at", Now()), ("$st", status));
            return (long)cmd.ExecuteScalar()!;
        }
    }

    public void SetOperationStatus(long operationId, string status, string? error = null) =>
        Execute("UPDATE Operation SET Status = $st, Error = $err WHERE Id = $id",
            ("$st", status), ("$err", error), ("$id", operationId));

    public void CompleteSession(string sessionId, string status, int filesMoved) =>
        Execute("UPDATE Session SET Status = $st, FilesMoved = $n, CompletedUtc = $at WHERE Id = $id",
            ("$st", status), ("$n", filesMoved), ("$at", Now()), ("$id", sessionId));

    public void SetSessionStatus(string sessionId, string status) =>
        Execute("UPDATE Session SET Status = $st WHERE Id = $id", ("$st", status), ("$id", sessionId));

    public void SetScoreAfter(string sessionId, int scoreAfter) =>
        Execute("UPDATE Session SET ScoreAfter = $v WHERE Id = $id", ("$v", scoreAfter), ("$id", sessionId));

    public IReadOnlyList<SessionRecord> GetSessions()
    {
        lock (_gate)
        {
            using var cmd = Command(
                "SELECT Id, RootPath, StartedUtc, CompletedUtc, Status, FilesMoved, ScoreBefore, ScoreAfter FROM Session ORDER BY StartedUtc DESC");
            using var r = cmd.ExecuteReader();
            var list = new List<SessionRecord>();
            while (r.Read())
                list.Add(new SessionRecord(
                    r.GetString(0), r.GetString(1), Parse(r.GetString(2)),
                    r.IsDBNull(3) ? null : Parse(r.GetString(3)), r.GetString(4), r.GetInt32(5),
                    r.IsDBNull(6) ? null : r.GetInt32(6), r.IsDBNull(7) ? null : r.GetInt32(7)));
            return list;
        }
    }

    public IReadOnlyList<OperationRecord> GetOperations(string sessionId)
    {
        lock (_gate)
        {
            using var cmd = Command("""
                SELECT Id, SessionId, Seq, Kind, SourcePath, DestPath, Category, Reason, SizeBytes, TimestampUtc, Status, Error
                FROM Operation WHERE SessionId = $s ORDER BY Seq
                """, ("$s", sessionId));
            using var r = cmd.ExecuteReader();
            var list = new List<OperationRecord>();
            while (r.Read())
                list.Add(new OperationRecord(
                    r.GetInt64(0), r.GetString(1), r.GetInt32(2), r.GetString(3), r.GetString(4), r.GetString(5),
                    r.IsDBNull(6) ? null : r.GetString(6), r.IsDBNull(7) ? null : r.GetString(7),
                    r.IsDBNull(8) ? 0 : r.GetInt64(8), Parse(r.GetString(9)), r.GetString(10),
                    r.IsDBNull(11) ? null : r.GetString(11)));
            return list;
        }
    }

    public void Dispose() => _db.Dispose();

    private static string Now() => DateTime.UtcNow.ToString("O");

    private static DateTime Parse(string s) =>
        DateTime.Parse(s, null, System.Globalization.DateTimeStyles.RoundtripKind);

    private void Execute(string sql, params (string Name, object? Value)[] args)
    {
        lock (_gate)
        {
            using var cmd = Command(sql, args);
            cmd.ExecuteNonQuery();
        }
    }

    private SqliteCommand Command(string sql, params (string Name, object? Value)[] args)
    {
        var cmd = _db.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return cmd;
    }
}
