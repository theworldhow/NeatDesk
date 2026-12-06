using System.Text.RegularExpressions;
using NeatDesk.Core.Configuration;
using NeatDesk.Core.Models;

namespace NeatDesk.Core.Classification;

public sealed record ClassificationContext(RuleSet Rules);

/// <summary>
/// One source of evidence about where an item belongs. Built-in signals and future plugins
/// (AI, OCR, image recognition) implement the same contract: they vote, they never touch files.
/// </summary>
public interface IClassificationSignal
{
    string Name { get; }
    int Weight { get; }
    ClassificationVote? Evaluate(FileItem item, ClassificationContext context);
}

public static partial class NameTokenizer
{
    [GeneratedRegex(@"[A-Z]?[a-z]+|[A-Z]+(?![a-z])|\d+")]
    private static partial Regex TokenRegex();

    /// <summary>"Tax_Return2025" → tax, return, 2025. Whole words, so "Syntax" does not contain "tax".</summary>
    public static List<string> Tokenize(string name) =>
        TokenRegex().Matches(name).Select(m => m.Value.ToLowerInvariant()).ToList();

    /// <summary>Matches a word or a multi-word phrase against consecutive tokens; a trailing plural "s" is allowed.</summary>
    public static bool ContainsPhrase(IReadOnlyList<string> tokens, string phrase)
    {
        var words = phrase.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return false;
        for (var i = 0; i + words.Length <= tokens.Count; i++)
        {
            var ok = true;
            for (var j = 0; j < words.Length && ok; j++)
            {
                var t = tokens[i + j];
                ok = t == words[j] || (j == words.Length - 1 && t == words[j] + "s");
            }
            if (ok) return true;
        }
        return false;
    }
}

/// <summary>A folder holding a recognisable software project moves as one unit.</summary>
public sealed class ProjectContextSignal : IClassificationSignal
{
    public string Name => "Project";
    public int Weight => 100;

    public ClassificationVote? Evaluate(FileItem item, ClassificationContext context)
    {
        if (!item.IsDirectory) return null;
        try
        {
            foreach (var marker in context.Rules.ProjectMarkers)
            {
                var found = marker.Contains('*')
                    ? Directory.EnumerateFiles(item.Path, marker).Any()
                    : File.Exists(Path.Combine(item.Path, marker)) || Directory.Exists(Path.Combine(item.Path, marker));
                if (found) return new ClassificationVote("Projects", 1, $"project folder (contains {marker})");
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
        return null;
    }
}

public sealed class ScreenshotSignal : IClassificationSignal
{
    public string Name => "Screenshot";
    public int Weight => 90;

    public ClassificationVote? Evaluate(FileItem item, ClassificationContext context)
    {
        if (item.IsDirectory) return null;
        var type = context.Rules.CategoryForExtension(item.Extension);
        if (type is not ("Images" or "Videos")) return null;
        var tokens = NameTokenizer.Tokenize(Path.GetFileNameWithoutExtension(item.Name));
        // macOS saves screen recordings as "Screen Recording <date>.mov"; those belong with screenshots.
        if (type == "Videos")
            return NameTokenizer.ContainsPhrase(tokens, "screen recording")
                ? new ClassificationVote("Screenshots", 1, "video named \"screen recording\"")
                : null;
        foreach (var keyword in context.Rules.ScreenshotKeywords)
            if (NameTokenizer.ContainsPhrase(tokens, keyword))
                return new ClassificationVote("Screenshots", 1, $"image named \"{keyword}\"");
        return null;
    }
}

/// <summary>Keyword rules, applied to documents and images only (an installer named "java" is still an installer).</summary>
public sealed class NamePatternSignal : IClassificationSignal
{
    private static readonly HashSet<string> AppliesTo = ["Documents", "Spreadsheets", "Presentations", "Images"];

    public string Name => "Name";
    public int Weight => 70;

    public ClassificationVote? Evaluate(FileItem item, ClassificationContext context)
    {
        if (item.IsDirectory) return null;
        var byExtension = context.Rules.CategoryForExtension(item.Extension);
        if (byExtension is null || !AppliesTo.Contains(byExtension)) return null;

        var tokens = NameTokenizer.Tokenize(Path.GetFileNameWithoutExtension(item.Name));
        // The longest matching phrase wins ("boarding pass" beats "pass"); earlier rules win ties.
        ClassificationVote? best = null;
        var bestWords = 0;
        foreach (var rule in context.Rules.NameRules)
            foreach (var keyword in rule.Keywords)
            {
                var words = keyword.Count(c => c == ' ') + 1;
                if (words > bestWords && NameTokenizer.ContainsPhrase(tokens, keyword))
                {
                    best = new ClassificationVote(rule.Category, 1, $"name contains \"{keyword}\"");
                    bestWords = words;
                }
            }
        return best;
    }
}

public sealed class ExtensionSignal : IClassificationSignal
{
    public string Name => "Extension";
    public int Weight => 40;

    public ClassificationVote? Evaluate(FileItem item, ClassificationContext context)
    {
        if (item.IsDirectory) return null;
        if (item.Extension.Length == 0) return new ClassificationVote("Unknown", 0.1, "no file extension");
        var category = context.Rules.CategoryForExtension(item.Extension);
        return category is null
            ? new ClassificationVote("Miscellaneous", 0.1, $"unrecognised type .{item.Extension}")
            : new ClassificationVote(category, 1, $".{item.Extension} file");
    }
}

/// <summary>Asks every signal and keeps the strongest vote (weight × confidence).</summary>
public sealed class ClassificationEngine(RuleSet rules, IEnumerable<IClassificationSignal> signals)
{
    private readonly IClassificationSignal[] _signals = signals.ToArray();
    private readonly ClassificationContext _context = new(rules);

    public static ClassificationEngine CreateDefault(RuleSet rules, IEnumerable<IClassificationSignal>? extra = null) =>
        new(rules,
        [
            new ProjectContextSignal(), new ScreenshotSignal(), new NamePatternSignal(), new ExtensionSignal(),
            .. extra ?? [],
        ]);

    /// <summary>Returns null when nothing has an opinion; such items are left where they are.</summary>
    public ClassificationResult? Classify(FileItem item)
    {
        ClassificationResult? best = null;
        double bestScore = -1;
        foreach (var signal in _signals)
        {
            var vote = signal.Evaluate(item, _context);
            if (vote is null) continue;
            var score = signal.Weight * vote.Confidence;
            if (score > bestScore)
            {
                bestScore = score;
                best = new ClassificationResult(vote.Category, vote.Reason, signal.Name);
            }
        }
        return best;
    }
}
