using NeatDesk.Core.Models;

namespace NeatDesk.Core.Safety;

/// <summary>Decides which folders may be organized and which items may be moved.</summary>
public sealed class SafetyGuard
{
    private static readonly string[] ForbiddenSegments =
    [
        "$Recycle.Bin", "System Volume Information", "AppData", "System32",
        // macOS
        ".Trash", ".Trashes", ".Spotlight-V100", ".fseventsd", ".DocumentRevisions-V100",
    ];

    private static readonly HashSet<string> SkippedNames =
        new(StringComparer.OrdinalIgnoreCase) { "desktop.ini", "thumbs.db", ".DS_Store", ".localized", "Icon\r" };

    /// <summary>Shortcuts: Windows .lnk/.url and macOS .webloc/.inetloc/.fileloc.</summary>
    private static readonly HashSet<string> SkippedExtensions =
        new(StringComparer.OrdinalIgnoreCase) { "lnk", "url", "webloc", "inetloc", "fileloc" };

    private readonly string[] _protectedTrees;
    private readonly string[] _protectedExact;

    /// <param name="protectedTrees">Folders that are refused along with everything under them.</param>
    /// <param name="protectedExact">Folders that are refused themselves, but whose subfolders are fine.</param>
    public SafetyGuard(IEnumerable<string> protectedTrees, IEnumerable<string> protectedExact)
    {
        _protectedTrees = protectedTrees.Where(p => !string.IsNullOrWhiteSpace(p)).Select(Normalize).ToArray();
        _protectedExact = protectedExact.Where(p => !string.IsNullOrWhiteSpace(p)).Select(Normalize).ToArray();
    }

    public static SafetyGuard CreateDefault() =>
        OperatingSystem.IsWindows() ? CreateWindowsDefault() : CreateUnixDefault();

    /// <summary>macOS (and Linux): system trees, the user's Library, the home folder itself and volume roots.</summary>
    private static SafetyGuard CreateUnixDefault()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var trees = new List<string>
        {
            "/System", "/Library", "/Applications", "/usr", "/bin", "/sbin", "/etc", "/var", "/private",
            "/opt", "/cores", "/dev", "/tmp", "/proc", "/sys", "/boot", "/snap",
            Path.GetTempPath(),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        };
        var exact = new List<string> { "/", "/Users", "/home", "/Volumes", "/Network", "/mnt", "/media" };
        if (!string.IsNullOrEmpty(home))
        {
            exact.Add(home);
            trees.Add(Path.Combine(home, "Library"));
            trees.Add(Path.Combine(home, ".Trash"));
            trees.Add(Path.Combine(home, ".config"));
            trees.Add(Path.Combine(home, ".local"));
        }
        // A mounted disk's top level is the Mac equivalent of a drive root.
        try
        {
            if (Directory.Exists("/Volumes"))
                exact.AddRange(Directory.EnumerateDirectories("/Volumes"));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return new SafetyGuard(trees, exact);
    }

    private static SafetyGuard CreateWindowsDefault()
    {
        static string F(Environment.SpecialFolder f) => Environment.GetFolderPath(f);
        var profile = F(Environment.SpecialFolder.UserProfile);
        var trees = new List<string>
        {
            F(Environment.SpecialFolder.Windows),
            F(Environment.SpecialFolder.ProgramFiles),
            F(Environment.SpecialFolder.ProgramFilesX86),
            F(Environment.SpecialFolder.CommonApplicationData),
            F(Environment.SpecialFolder.ApplicationData),
            F(Environment.SpecialFolder.LocalApplicationData),
        };
        var exact = new List<string> { profile };
        if (!string.IsNullOrEmpty(profile))
        {
            trees.Add(Path.Combine(profile, "AppData"));
            var usersDir = Path.GetDirectoryName(profile);
            if (!string.IsNullOrEmpty(usersDir)) exact.Add(usersDir);
        }
        return new SafetyGuard(trees, exact);
    }

    public GuardResult CheckTarget(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return GuardResult.Deny("No folder selected.");

        string full;
        try { full = Normalize(path); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return GuardResult.Deny("That is not a valid folder path.");
        }

        if (!Directory.Exists(full)) return GuardResult.Deny("That folder does not exist.");

        var root = Path.GetPathRoot(full);
        if (root is not null && Same(Normalize(root), full))
            return GuardResult.Deny("A whole drive cannot be organized. Pick a folder inside it.");

        foreach (var exact in _protectedExact)
            if (Same(exact, full))
                return GuardResult.Deny("This folder is protected. Pick a folder inside it, such as Downloads, Desktop or Documents.");

        foreach (var tree in _protectedTrees)
            if (IsSameOrUnder(full, tree))
                return GuardResult.Deny("This is a protected system folder and cannot be organized.");

        var segments = full.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        foreach (var bad in ForbiddenSegments)
            if (segments.Contains(bad, StringComparer.OrdinalIgnoreCase))
                return GuardResult.Deny("This is a protected system folder and cannot be organized.");

        if ((File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0 && new DirectoryInfo(full).LinkTarget is not null)
            return GuardResult.Deny("This folder is a link to another location. Pick the real folder instead.");

        return GuardResult.Ok;
    }

    /// <summary>True when an item inside an allowed folder is safe to move.</summary>
    public bool IsMovable(FileItem item)
    {
        if ((item.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) return false;
        if (SkippedNames.Contains(item.Name)) return false;
        if (!item.IsDirectory && SkippedExtensions.Contains(item.Extension)) return false;
        return true;
    }

    public static string Normalize(string path)
    {
        var full = Path.GetFullPath(path);
        var root = Path.GetPathRoot(full);
        // Keep "C:\" intact; trim the trailing separator everywhere else.
        return root is not null && full.Length <= root.Length
            ? full
            : full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    public static bool IsSameOrUnder(string path, string parent)
    {
        if (Same(path, parent)) return true;
        var prefix = parent.EndsWith(Path.DirectorySeparatorChar) ? parent : parent + Path.DirectorySeparatorChar;
        return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
