using NeatDesk.Core.Models;
using NeatDesk.Core.Planning;

namespace NeatDesk.Core.History;

/// <summary>Puts files back where a session found them, newest operation first.</summary>
public sealed class UndoService(IOperationJournal journal)
{
    /// <summary>Sessions that still have something to restore, newest first.</summary>
    public IReadOnlyList<SessionRecord> RestorableSessions() =>
        journal.GetSessions().Where(s => s.Status != SessionStatus.Undone && s.FilesMoved > 0
                                         || s.Status == SessionStatus.Running).ToList();

    public UndoResult Undo(string sessionId, CancellationToken ct = default)
    {
        var messages = new List<string>();
        int restored = 0, problems = 0;
        var remaining = false;

        foreach (var op in journal.GetOperations(sessionId).Where(o => o.Status == OpStatus.Done).Reverse())
        {
            if (ct.IsCancellationRequested) { remaining = true; break; }
            try
            {
                if (op.Kind == OpKind.CreateDirectory)
                {
                    // Only folders we created, and only once they are empty again.
                    if (Directory.Exists(op.DestPath) && !Directory.EnumerateFileSystemEntries(op.DestPath).Any())
                        Directory.Delete(op.DestPath, recursive: false);
                    if (!Directory.Exists(op.DestPath)) journal.SetOperationStatus(op.Id, OpStatus.Undone);
                    continue;
                }

                var isDir = op.Kind == OpKind.MoveDirectory;
                var present = isDir ? Directory.Exists(op.DestPath) : File.Exists(op.DestPath);
                if (!present)
                {
                    problems++;
                    remaining = true;
                    messages.Add($"{Path.GetFileName(op.DestPath)}: no longer at {op.DestPath}; it was moved or renamed after organizing.");
                    continue;
                }

                var target = ConflictResolver.MakeUnique(op.SourcePath, isDir,
                    p => File.Exists(p) || Directory.Exists(p), "restored");
                if (!string.Equals(target, op.SourcePath, StringComparison.OrdinalIgnoreCase))
                    messages.Add($"{Path.GetFileName(op.SourcePath)}: original name was taken, restored as {Path.GetFileName(target)}.");

                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                if (isDir) Directory.Move(op.DestPath, target);
                else File.Move(op.DestPath, target, overwrite: false);
                journal.SetOperationStatus(op.Id, OpStatus.Undone);
                restored++;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                problems++;
                remaining = true;
                messages.Add($"{Path.GetFileName(op.DestPath)}: {e.Message}");
            }
        }

        journal.SetSessionStatus(sessionId, remaining ? SessionStatus.PartiallyUndone : SessionStatus.Undone);
        return new UndoResult(restored, problems, messages);
    }

    public UndoResult UndoAll(CancellationToken ct = default)
    {
        var messages = new List<string>();
        int restored = 0, problems = 0;
        foreach (var session in RestorableSessions())
        {
            var r = Undo(session.Id, ct);
            restored += r.Restored;
            problems += r.Problems;
            messages.AddRange(r.Messages);
        }
        return new UndoResult(restored, problems, messages);
    }
}
