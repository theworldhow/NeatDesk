namespace NeatDesk.Core.Models;

/// <summary>A file or folder seen during a scan. Extension is lower-case without the dot.</summary>
public sealed record FileItem(
    string Path,
    string Name,
    string Extension,
    long Size,
    DateTime ModifiedUtc,
    FileAttributes Attributes,
    bool IsDirectory)
{
    private const FileAttributes RecallOnOpen = (FileAttributes)0x40000;
    private const FileAttributes RecallOnDataAccess = (FileAttributes)0x400000;

    /// <summary>True for cloud placeholders whose content is not on disk. Reading them triggers a download.</summary>
    public bool IsCloudOnly =>
        (Attributes & (FileAttributes.Offline | RecallOnOpen | RecallOnDataAccess)) != 0;
}

public sealed record FolderSnapshot(
    string Root,
    IReadOnlyList<FileItem> LooseItems,
    IReadOnlyList<FileItem> AllFiles,
    int TopLevelCount,
    int TotalFolders,
    long TotalBytes)
{
    public int TotalFiles => AllFiles.Count;
}

public sealed record ClassificationVote(string Category, double Confidence, string Reason);

public sealed record ClassificationResult(string Category, string Reason, string Signal);

public sealed record PlannedMove(
    string Source,
    string Destination,
    string Category,
    string Reason,
    bool IsDirectory,
    long Size,
    DateTime ModifiedUtc);

/// <summary>All scores are 0-100.</summary>
public sealed record HealthScore(int Clutter, int Duplicate, int Organization)
{
    public static HealthScore From(double clutterRatio, double duplicateRatio)
    {
        var clutter = Math.Clamp(clutterRatio, 0, 1) * 100;
        var dup = Math.Clamp(duplicateRatio, 0, 1) * 100;
        var org = 100 - (0.7 * clutter + 0.3 * dup);
        return new HealthScore((int)Math.Round(clutter), (int)Math.Round(dup), (int)Math.Round(org));
    }
}

public sealed record OrganizationPlan(
    string Root,
    IReadOnlyList<PlannedMove> Moves,
    IReadOnlyList<string> CategoriesToCreate,
    HealthScore ScoreBefore,
    HealthScore ScoreAfterProjected);

public sealed record AnalysisResult(FolderSnapshot Snapshot, OrganizationPlan Plan);

public enum DateGrouping { None, Year, YearMonth }

public sealed record GuardResult(bool Allowed, string? Reason)
{
    public static GuardResult Ok { get; } = new(true, null);
    public static GuardResult Deny(string reason) => new(false, reason);
}

public sealed record ExecuteProgress(int Done, int Total, string Current);

public sealed record SessionResult(
    string? SessionId,
    int Moved,
    int Skipped,
    int Failed,
    bool Cancelled,
    IReadOnlyList<string> Problems);

public sealed record UndoResult(int Restored, int Problems, IReadOnlyList<string> Messages);
