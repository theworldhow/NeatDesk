using NeatDesk.Core.Models;
using NeatDesk.Core.Safety;

namespace NeatDesk.Core.Scanning;

/// <summary>Reads a folder tree without changing anything. Never follows symlinks or junctions.</summary>
public sealed class FolderScanner(SafetyGuard guard)
{
    private static readonly EnumerationOptions Options = new()
    {
        IgnoreInaccessible = true,
        AttributesToSkip = 0,
        RecurseSubdirectories = false,
    };

    public FolderSnapshot Scan(string root, CancellationToken ct = default)
    {
        root = SafetyGuard.Normalize(root);

        var allFiles = new List<FileItem>();
        var topLevel = new List<(FileSystemInfo Info, long Size)>();
        var totalFolders = 0;
        long totalBytes = 0;

        foreach (var info in Enumerate(new DirectoryInfo(root)))
        {
            ct.ThrowIfCancellationRequested();
            if (IsHiddenOrSystem(info)) continue;

            if (info is FileInfo file)
            {
                allFiles.Add(ToItem(file));
                totalBytes += file.Length;
                topLevel.Add((info, file.Length));
            }
            else if (info is DirectoryInfo dir)
            {
                totalFolders++;
                long size = 0;
                if (!IsLink(dir)) size = Walk(dir, allFiles, ref totalFolders, ct);
                totalBytes += size;
                topLevel.Add((info, size));
            }
        }

        var loose = new List<FileItem>();
        foreach (var (info, size) in topLevel)
        {
            if (IsLink(info)) continue;
            var item = info is FileInfo f
                ? ToItem(f)
                : new FileItem(info.FullName, info.Name, "", size, info.LastWriteTimeUtc, info.Attributes, true);
            if (guard.IsMovable(item)) loose.Add(item);
        }

        return new FolderSnapshot(root, loose, allFiles, topLevel.Count, totalFolders, totalBytes);
    }

    private static long Walk(DirectoryInfo start, List<FileItem> files, ref int folders, CancellationToken ct)
    {
        long bytes = 0;
        var pending = new Stack<DirectoryInfo>();
        pending.Push(start);
        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            foreach (var info in Enumerate(pending.Pop()))
            {
                if (IsHiddenOrSystem(info)) continue;
                if (info is FileInfo file)
                {
                    files.Add(ToItem(file));
                    bytes += file.Length;
                }
                else if (info is DirectoryInfo dir)
                {
                    folders++;
                    if (!IsLink(dir)) pending.Push(dir);
                }
            }
        }
        return bytes;
    }

    private static IEnumerable<FileSystemInfo> Enumerate(DirectoryInfo dir)
    {
        try
        {
            return dir.EnumerateFileSystemInfos("*", Options).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static FileItem ToItem(FileInfo f) => new(
        f.FullName,
        f.Name,
        f.Extension.TrimStart('.').ToLowerInvariant(),
        f.Length,
        f.LastWriteTimeUtc,
        f.Attributes,
        false);

    private static bool IsHiddenOrSystem(FileSystemInfo info) =>
        (info.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0;

    /// <summary>
    /// Symlinks and junctions have a link target. Cloud placeholders (OneDrive) are reparse points too,
    /// but have none, and are ordinary files as far as moving within the folder is concerned.
    /// </summary>
    private static bool IsLink(FileSystemInfo info)
    {
        if ((info.Attributes & FileAttributes.ReparsePoint) == 0) return false;
        try { return info.LinkTarget is not null; }
        catch (IOException) { return true; }
    }
}
