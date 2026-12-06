using System.Text.Json;
using NeatDesk.Core.Models;

namespace NeatDesk.Core.Configuration;

public sealed class NameRule
{
    public string Category { get; set; } = "";
    /// <summary>Whole words or multi-word phrases, lower-case.</summary>
    public string[] Keywords { get; set; } = [];
    /// <summary>Files matching this rule are never pulled into a subject folder with other files.</summary>
    public bool KeepSeparate { get; set; }
}

/// <summary>Classification rules. Stored as rules.json so they can be tuned without a rebuild.</summary>
public sealed class RuleSet
{
    public const int CurrentVersion = 2;

    /// <summary>Lets a newer build add its new default rules to a rules.json written by an older one.</summary>
    public int Version { get; set; }
    public string[] Categories { get; set; } = [];
    public Dictionary<string, string[]> Extensions { get; set; } = new();
    public List<NameRule> NameRules { get; set; } = [];
    public string[] ScreenshotKeywords { get; set; } = [];
    public string[] ProjectMarkers { get; set; } = [];

    private Dictionary<string, string>? _byExtension;

    public string? CategoryForExtension(string extension)
    {
        if (_byExtension is null)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (category, exts) in Extensions)
                foreach (var e in exts)
                    map.TryAdd(e.TrimStart('.'), category);
            _byExtension = map;
        }
        return _byExtension.TryGetValue(extension, out var c) ? c : null;
    }

    /// <summary>Adds categories and keyword rules introduced after this file was written. Keeps every user edit.</summary>
    public bool Upgrade()
    {
        if (Version >= CurrentVersion) return false;
        var defaults = CreateDefault();
        Categories = Categories.Concat(defaults.Categories.Except(Categories, StringComparer.OrdinalIgnoreCase)).ToArray();
        var missing = defaults.NameRules
            .Where(d => !NameRules.Any(r => string.Equals(r.Category, d.Category, StringComparison.OrdinalIgnoreCase)))
            .ToList();
        NameRules.InsertRange(0, missing);
        Version = CurrentVersion;
        return true;
    }

    public static RuleSet CreateDefault() => new()
    {
        Version = CurrentVersion,
        Categories =
        [
            "Credentials", "Documents", "Spreadsheets", "Presentations", "Images", "Videos", "Audio", "Finance", "Travel",
            "Technology", "Career", "Projects", "Software", "Archives", "Installers", "Temp Files", "Downloads",
            "Screenshots", "Work", "Personal", "Miscellaneous", "Unknown",
        ],
        Extensions = new Dictionary<string, string[]>
        {
            ["Documents"] = ["pdf", "doc", "docx", "txt", "rtf", "odt", "md", "epub", "pages"],
            ["Spreadsheets"] = ["xls", "xlsx", "xlsm", "xlsb", "csv", "tsv", "ods", "numbers"],
            ["Presentations"] = ["ppt", "pptx", "pps", "ppsx", "odp", "key"],
            ["Images"] = ["jpg", "jpeg", "png", "gif", "bmp", "tif", "tiff", "webp", "heic", "heif", "svg", "ico", "raw"],
            ["Videos"] = ["mp4", "mov", "avi", "mkv", "wmv", "flv", "webm", "m4v"],
            ["Audio"] = ["mp3", "wav", "flac", "aac", "ogg", "m4a", "wma"],
            ["Archives"] = ["zip", "rar", "7z", "tar", "gz", "bz2", "xz", "tgz", "iso", "sit", "sitx"],
            ["Installers"] = ["exe", "msi", "msix", "msixbundle", "appx", "appxbundle", "dmg", "pkg", "mpkg"],
            ["Temp Files"] = ["tmp", "temp", "crdownload", "part", "opdownload", "partial", "download", "bak"],
            ["Software"] =
            [
                "cs", "java", "py", "js", "ts", "jsx", "tsx", "cpp", "c", "h", "go", "rs", "rb", "php", "html",
                "css", "json", "xml", "yml", "yaml", "sql", "sh", "ps1", "ipynb", "jar", "dll", "swift", "kt", "m", "zsh",
            ],
        },
        NameRules =
        [
            new NameRule
            {
                Category = "Credentials",
                KeepSeparate = true,
                Keywords = ["password", "passwd", "pwd", "pass", "passcode", "credential", "login", "secret"],
            },
            new NameRule
            {
                Category = "Finance",
                Keywords =
                [
                    "invoice", "tax", "statement", "receipt", "bill", "payslip", "paystub", "bank", "budget",
                    "salary", "payment", "loan", "mortgage", "insurance", "refund",
                ],
            },
            new NameRule
            {
                Category = "Career",
                Keywords =
                [
                    "resume", "cv", "interview", "certification", "certificate", "cover letter", "offer letter",
                ],
            },
            new NameRule
            {
                Category = "Travel",
                Keywords =
                [
                    "trip", "vacation", "flight", "itinerary", "hotel", "boarding pass", "passport", "booking",
                    "travel",
                ],
            },
            new NameRule
            {
                Category = "Technology",
                Keywords =
                [
                    "azure", "aws", "architecture", "databricks", "kubernetes", "docker", "api", "cloud", "devops",
                    "sql", "python", "java", "terraform",
                ],
            },
            new NameRule
            {
                Category = "Work",
                Keywords =
                [
                    "meeting", "minutes", "agenda", "project status", "status report", "requirements", "proposal",
                    "roadmap", "timesheet",
                ],
            },
        ],
        ScreenshotKeywords = ["screenshot", "screen shot", "capture", "snip", "snipping", "screen recording"],
        ProjectMarkers =
        [
            ".git", "*.sln", "*.csproj", "pom.xml", "build.gradle", "build.gradle.kts", "package.json",
            "Cargo.toml", "go.mod", "pyproject.toml", "src",
        ],
    };
}

public sealed class AppSettings
{
    public DateGrouping DateGrouping { get; set; } = DateGrouping.None;
    /// <summary>Put files that share a subject in their names into one folder named after it.</summary>
    public bool GroupBySubject { get; set; } = true;
}

/// <summary>Loads and saves the JSON configuration under the app's data folder.</summary>
public sealed class ConfigStore(string dataDir)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };

    public string RulesPath => Path.Combine(dataDir, "rules.json");
    public string SettingsPath => Path.Combine(dataDir, "settings.json");

    public RuleSet LoadRules()
    {
        var loaded = TryRead<RuleSet>(RulesPath);
        if (loaded is { Extensions.Count: > 0 })
        {
            if (loaded.Upgrade()) TryWrite(RulesPath, loaded);
            return loaded;
        }
        var rules = RuleSet.CreateDefault();
        if (!File.Exists(RulesPath)) TryWrite(RulesPath, rules);
        return rules;
    }

    public AppSettings LoadSettings() => TryRead<AppSettings>(SettingsPath) ?? new AppSettings();

    public void SaveSettings(AppSettings settings) => TryWrite(SettingsPath, settings);

    private static T? TryRead<T>(string path) where T : class
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), Json) : null;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private void TryWrite<T>(string path, T value)
    {
        try
        {
            Directory.CreateDirectory(dataDir);
            File.WriteAllText(path, JsonSerializer.Serialize(value, Json));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Configuration is best-effort; the built-in defaults still apply.
        }
    }
}
