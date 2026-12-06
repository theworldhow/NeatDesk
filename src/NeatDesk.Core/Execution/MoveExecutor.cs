using NeatDesk.Core.History;
using NeatDesk.Core.Models;
using NeatDesk.Core.Planning;
using NeatDesk.Core.Safety;

namespace NeatDesk.Core.Execution;

/// <summary>
/// Carries out a plan. Every step is journaled before it happens; nothing is overwritten or deleted.
/// All moves stay inside the plan's root, so each one is a rename on a single volume.
/// </summary>
public sealed class MoveExecutor(SafetyGuard guard, IOperationJournal journal)
{
    public SessionResult Execute(OrganizationPlan plan, IProgress<ExecuteProgress>? progress = null, CancellationToken ct = default)
    {
        var check = guard.CheckTarget(plan.Root);
        if (!check.Allowed) return new SessionResult(null, 0, 0, 0, false, [check.Reason!]);
        if (plan.Moves.Count == 0) return new SessionResult(null, 0, 0, 0, false, []);

        var root = SafetyGuard.Normalize(plan.Root);
        var session = journal.BeginSession(root, plan.ScoreBefore.Organization);
        var problems = new List<string>();
        int seq = 0, moved = 0, skipped = 0, failed = 0, index = 0;
        var cancelled = false;

        foreach (var move in plan.Moves)
        {
            if (ct.IsCancellationRequested) { cancelled = true; break; }
            progress?.Report(new ExecuteProgress(index++, plan.Moves.Count, Path.GetFileName(move.Source)));

            var kind = move.IsDirectory ? OpKind.MoveDirectory : OpKind.MoveFile;
            var name = Path.GetFileName(move.Source);

            if (!SafetyGuard.IsSameOrUnder(SafetyGuard.Normalize(move.Destination), root) ||
                !SafetyGuard.IsSameOrUnder(SafetyGuard.Normalize(move.Source), root))
            {
                skipped++;
                problems.Add($"{name}: outside the selected folder, skipped.");
                continue;
            }

            var changed = DescribeChange(move);
            if (changed is not null)
            {
                skipped++;
                problems.Add($"{name}: {changed}, skipped.");
                journal.Record(session, seq++, kind, move.Source, move.Destination, move.Category, changed, move.Size, OpStatus.Skipped);
                continue;
            }

            long opId = 0;
            try
            {
                EnsureDirectory(Path.GetDirectoryName(move.Destination)!, root, session, ref seq);
                var destination = ConflictResolver.MakeUnique(move.Destination, move.IsDirectory,
                    p => File.Exists(p) || Directory.Exists(p));

                opId = journal.Record(session, seq++, kind, move.Source, destination, move.Category, move.Reason, move.Size, OpStatus.Pending);
                if (move.IsDirectory) Directory.Move(move.Source, destination);
                else File.Move(move.Source, destination, overwrite: false);
                journal.SetOperationStatus(opId, OpStatus.Done);
                moved++;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                failed++;
                problems.Add($"{name}: {e.Message}");
                if (opId != 0) journal.SetOperationStatus(opId, OpStatus.Failed, e.Message);
            }
        }

        progress?.Report(new ExecuteProgress(index, plan.Moves.Count, ""));
        journal.CompleteSession(session, cancelled ? SessionStatus.Cancelled : SessionStatus.Completed, moved);
        return new SessionResult(session, moved, skipped, failed, cancelled, problems);
    }

    /// <summary>Returns why the source no longer matches what was analysed, or null if it is unchanged.</summary>
    private static string? DescribeChange(PlannedMove move)
    {
        if (move.IsDirectory)
            return Directory.Exists(move.Source) ? null : "folder no longer exists";

        var info = new FileInfo(move.Source);
        if (!info.Exists) return "file no longer exists";
        if (info.Length != move.Size || info.LastWriteTimeUtc != move.ModifiedUtc) return "file changed since analysis";
        return null;
    }

    /// <summary>Creates missing folders one level at a time so Undo knows exactly which ones are ours.</summary>
    private void EnsureDirectory(string directory, string root, string session, ref int seq)
    {
        var missing = new Stack<string>();
        var current = directory;
        while (!Directory.Exists(current) && current.Length > root.Length)
        {
            missing.Push(current);
            current = Path.GetDirectoryName(current)!;
        }
        while (missing.Count > 0)
        {
            var dir = missing.Pop();
            Directory.CreateDirectory(dir);
            journal.Record(session, seq++, OpKind.CreateDirectory, dir, dir, null, null, 0, OpStatus.Done);
        }
    }
}
