using System.Text.RegularExpressions;
using NeatDesk.Core.Configuration;
using NeatDesk.Core.Models;

namespace NeatDesk.Core.Classification;

/// <summary>Where a file goes because of what it is about, not what type it is.</summary>
public sealed record SubjectAssignment(string Folder, string Reason);

/// <summary>
/// Groups files by what they are about, reading their full names together. Reads names only; never opens a file.
///
/// Every word of a name is given a role:
///   Distinctive – names a subject (MDT, Snyk, Pharmacy, RxOutputs)
///   Descriptor  – says what kind of document it is (presentation, design, report, notes)
///   Acronym     – two capital letters (AI, XP); meaningful only next to another word
///   Id          – a reference code mixing letters and digits (APM0007975); links files, never names a folder
///   Noise       – versions, dates, numbers, "copy", "final", "autosaved"
///   Stop        – the, and, of, before…
///
/// Grouping then runs in three passes:
///   1. a file about a subject the user already has a folder for joins that folder;
///   2. the word or two-word phrase shared by the most files becomes a folder, repeatedly;
///      descriptors alone never link files ("Metrics Presentation" and "Sales Presentation" stay apart),
///      but a shared phrase does ("Status Report Jan" and "Status Report Feb" belong together);
///   3. a file that shares nothing is filed under the subject in its own name.
/// </summary>
public static partial class SubjectGrouper
{
    public const int MinimumGroupSize = 2;
    private const int MaxGroupWords = 4;
    private const int MaxOwnWords = 3;
    /// <summary>A word in more than this share of the files describes the whole folder, not a subject within it.</summary>
    private const double ContextShare = 0.6;
    private const int ContextMinimumFiles = 6;

    private enum Kind { Stop, Noise, Descriptor, Acronym, Id, Distinctive }

    private sealed record Token(string Display, string Key, Kind Kind, bool BreakBefore);

    private sealed record Named(FileItem Item, Token[] Tokens);

    [GeneratedRegex(@"[A-Za-z0-9]+")]
    private static partial Regex WordRegex();

    /// <summary>" - ", brackets and commas separate one part of a name from the next.</summary>
    [GeneratedRegex(@"\s[-–—]+\s|[(\[{,;]")]
    private static partial Regex BreakRegex();

    [GeneratedRegex(@"^([A-Z]{2,})([A-Z][a-z].*)$")]
    private static partial Regex AcronymThenWord();

    [GeneratedRegex(@"^([A-Z][a-z]+)([A-Z]{2,})$")]
    private static partial Regex WordThenAcronym();

    private static readonly HashSet<string> Stops = Set(
        "the", "and", "for", "with", "from", "into", "onto", "this", "that", "not", "are", "was", "has", "have",
        "you", "your", "our", "all", "any", "per", "via", "before", "after", "about", "over", "under", "between",
        "than", "then", "but", "its", "also", "how", "why", "what", "when", "who");

    private static readonly HashSet<string> Noise = Set(
        "copy", "new", "old", "final", "draft", "latest", "updated", "revised", "rev", "version", "ver", "temp",
        "tmp", "backup", "bak", "untitled", "autosaved", "autosave", "autorecovered", "recovered", "wip", "misc",
        "other", "stuff", "todo", "edited", "edit", "original", "orig", "duplicate", "dup", "conflicted",
        "jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "sept", "oct", "nov", "dec",
        "january", "february", "march", "april", "june", "july", "august", "september", "october", "november",
        "december", "mon", "tue", "wed", "thu", "fri", "sat", "sun", "today", "yesterday",
        "con", "aux", "nul", "prn");

    private static readonly HashSet<string> Descriptors = Set(
        "file", "folder", "doc", "document", "documentation", "book", "sheet", "workbook", "page", "list", "data",
        "info", "detail", "issue", "note", "report", "summary", "test", "sample", "example", "input", "output",
        "log", "script", "image", "img", "dsc", "pic", "photo", "picture", "scan", "scanned", "download", "export",
        "import", "attachment", "readme", "user", "request", "form", "template", "access", "presentation", "deck",
        "slide", "ppt", "design", "overview", "analysis", "review", "plan", "roadmap", "strategy", "process",
        "proposal", "guide", "manual", "instruction", "update", "status", "diagram", "feed");

    private static HashSet<string> Set(params string[] words) => new(words, StringComparer.Ordinal);

    /// <param name="files">Loose files that are candidates for grouping.</param>
    /// <param name="existingFolders">Names of the user's own top-level folders; files about the same subject join them.</param>
    /// <param name="nameAlone">Which files may get a folder of their own when they share a subject with no other file.</param>
    public static Dictionary<string, SubjectAssignment> Group(
        IEnumerable<FileItem> files, IEnumerable<string> existingFolders, RuleSet rules,
        Func<FileItem, bool>? nameAlone = null)
    {
        var ruleWords = RuleWords(rules);
        var named = files
            .Where(f => !f.IsDirectory)
            .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
            .Select(f => new Named(f, Tokenize(Path.GetFileNameWithoutExtension(f.Name), ruleWords)))
            .ToList();
        DemoteFolderWideWords(named);

        var result = new Dictionary<string, SubjectAssignment>(StringComparer.OrdinalIgnoreCase);

        // 1. Files about a subject the user already has a folder for go into that folder.
        var folders = existingFolders
            .Select(name => (Name: name, Keys: Tokenize(name, ruleWords).Select(t => t.Key).ToArray(),
                Subject: Tokenize(name, ruleWords).Any(t => t.Kind == Kind.Distinctive)))
            .Where(f => f.Subject && f.Keys.Length <= MaxGroupWords)
            .OrderByDescending(f => f.Keys.Length)
            .ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        foreach (var file in named)
        {
            var keys = file.Tokens.Select(t => t.Key).ToArray();
            foreach (var folder in folders)
            {
                if (IndexOfSequence(keys, folder.Keys) < 0) continue;
                result[file.Item.Path] = new SubjectAssignment(folder.Name, $"matches your folder \"{folder.Name}\"");
                break;
            }
        }

        // 2. The word or phrase shared by the most files becomes a subject; repeat until nothing is shared.
        var remaining = named.Where(n => !result.ContainsKey(n.Item.Path)).ToList();
        while (true)
        {
            var best = remaining
                .SelectMany(Anchors)
                .GroupBy(a => a.Key, StringComparer.Ordinal)
                .Where(g => g.Count() >= MinimumGroupSize && LeadsTheName(g))
                .OrderByDescending(g => g.Count())
                .ThenByDescending(g => g.First().Length)
                .ThenBy(g => g.Average(a => a.Start))
                .ThenBy(g => g.Key, StringComparer.Ordinal)
                .FirstOrDefault();
            if (best is null) break;

            var members = best.ToList();
            var folder = GroupName(members);
            var reason = $"related files: \"{folder}\" appears in {members.Count} names";
            foreach (var member in members)
                result[member.File.Item.Path] = new SubjectAssignment(folder, reason);
            remaining.RemoveAll(r => members.Any(m => ReferenceEquals(m.File, r)));
        }

        // 3. A file that shares nothing is filed under the subject in its own name ("FTP Script.txt" → FTP).
        foreach (var file in remaining)
        {
            if (nameAlone is null || !nameAlone(file.Item)) continue;
            var own = OwnSubject(file.Tokens);
            if (own is not null)
                result[file.Item.Path] = new SubjectAssignment(own, $"named after its subject \"{own}\"");
        }

        return result;
    }

    // ---- Reading a name --------------------------------------------------------------------------------

    private static Token[] Tokenize(string name, HashSet<string> ruleWords)
    {
        var tokens = new List<Token>();
        var previousEnd = 0;
        foreach (Match word in WordRegex().Matches(name))
        {
            var breakBefore = tokens.Count > 0 && BreakRegex().IsMatch(name[previousEnd..word.Index]);
            previousEnd = word.Index + word.Length;
            foreach (var piece in SplitWord(word.Value))
            {
                tokens.Add(new Token(Display(piece), KeyOf(piece), KindOf(piece, ruleWords), breakBefore));
                breakBefore = false;
            }
        }
        return tokens.ToArray();
    }

    /// <summary>"MDTDeep" → MDT, Deep. "CursorAI" → Cursor, AI. Product-style names such as "RxOutputs" stay whole.</summary>
    private static IEnumerable<string> SplitWord(string word)
    {
        if (word.Any(char.IsDigit)) return [word];
        // Caps-lock typing: "cHART" → "Chart".
        if (word.Length > 2 && char.IsLower(word[0]) && word.Skip(1).All(char.IsUpper))
            return [char.ToUpperInvariant(word[0]) + word[1..].ToLowerInvariant()];
        var m = AcronymThenWord().Match(word);
        if (m.Success) return new[] { m.Groups[1].Value }.Concat(SplitWord(m.Groups[2].Value));
        m = WordThenAcronym().Match(word);
        return m.Success ? [m.Groups[1].Value, m.Groups[2].Value] : [word];
    }

    private static Kind KindOf(string piece, HashSet<string> ruleWords)
    {
        var letters = piece.Count(char.IsLetter);
        if (letters == 0) return Kind.Noise;                         // 2025, 053025
        if (letters < piece.Length) return letters <= 2 ? Kind.Noise : Kind.Id;   // v2, Q4 | APM0007975
        if (piece.Length == 1) return Kind.Stop;

        var lower = piece.ToLowerInvariant();
        var key = KeyOf(piece);
        if (Stops.Contains(lower)) return Kind.Stop;
        if (Noise.Contains(lower)) return Kind.Noise;
        if (piece.Length == 2) return piece.All(char.IsUpper) ? Kind.Acronym : Kind.Stop;
        if (Descriptors.Contains(lower) || Descriptors.Contains(key) || ruleWords.Contains(lower) || ruleWords.Contains(key))
            return Kind.Descriptor;
        return Kind.Distinctive;
    }

    /// <summary>Lower-case, with a plain plural "s" removed so "Claim" and "Claims" match.</summary>
    private static string KeyOf(string piece)
    {
        var lower = piece.ToLowerInvariant();
        return lower.Length > 3 && lower.EndsWith('s') && !lower.EndsWith("ss") && !lower.EndsWith("us") && !lower.EndsWith("is")
            ? lower[..^1]
            : lower;
    }

    /// <summary>"snyk" → "Snyk", "PHARMACY" → "Pharmacy"; short acronyms such as "MDT" and mixed names such as "RxOutputs" are kept.</summary>
    private static string Display(string piece)
    {
        if (char.IsLower(piece[0])) return char.ToUpperInvariant(piece[0]) + piece[1..];
        return piece.Length >= 5 && piece.All(char.IsUpper) ? piece[0] + piece[1..].ToLowerInvariant() : piece;
    }

    /// <summary>Words the category rules already use ("invoice" → Finance) describe a document; they are not subjects.</summary>
    private static HashSet<string> RuleWords(RuleSet rules)
    {
        var words = new HashSet<string>(StringComparer.Ordinal);
        var phrases = rules.NameRules.SelectMany(r => r.Keywords).Concat(rules.ScreenshotKeywords).Concat(rules.Categories);
        foreach (var phrase in phrases)
            foreach (var word in NameTokenizer.Tokenize(phrase))
                words.Add(KeyOf(word));
        return words;
    }

    /// <summary>
    /// In a folder where nearly every file says "MDT", that word tells the files apart from nothing;
    /// ignoring it lets the next level of subjects (Roadmap, Architecture…) show through.
    /// </summary>
    private static void DemoteFolderWideWords(List<Named> named)
    {
        if (named.Count < ContextMinimumFiles) return;
        var folderWide = named
            .SelectMany(n => n.Tokens.Where(t => t.Kind == Kind.Distinctive).Select(t => t.Key).Distinct())
            .GroupBy(k => k)
            .Where(g => g.Count() > named.Count * ContextShare)
            .Select(g => g.Key)
            .ToHashSet(StringComparer.Ordinal);
        if (folderWide.Count == 0) return;
        foreach (var file in named)
            for (var i = 0; i < file.Tokens.Length; i++)
                if (folderWide.Contains(file.Tokens[i].Key))
                    file.Tokens[i] = file.Tokens[i] with { Kind = Kind.Stop };
    }

    // ---- Shared subjects -------------------------------------------------------------------------------

    private sealed record Anchor(string Key, Named File, int Start, int Length);

    /// <summary>What a file offers to be grouped by: each subject word or reference code, and each two-word phrase.</summary>
    private static IEnumerable<Anchor> Anchors(Named file)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var t = file.Tokens;
        for (var i = 0; i < t.Length; i++)
        {
            if (t[i].Kind is Kind.Distinctive or Kind.Id && seen.Add(t[i].Key))
                yield return new Anchor(t[i].Key, file, i, 1);
            if (i + 1 < t.Length && Meaningful(t[i]) && Meaningful(t[i + 1]) && seen.Add(t[i].Key + " " + t[i + 1].Key))
                yield return new Anchor(t[i].Key + " " + t[i + 1].Key, file, i, 2);
        }
    }

    private static bool Meaningful(Token token) => token.Kind is not (Kind.Stop or Kind.Noise);

    /// <summary>
    /// People put the subject first. A word that only turns up deep inside names ("…SAP feeds",
    /// "…Claim feed Process") is a coincidence, so it must be among the first two meaningful words
    /// in at least half of the files. A shared reference code is strong evidence wherever it sits.
    /// </summary>
    private static bool LeadsTheName(IEnumerable<Anchor> group)
    {
        var members = group.ToList();
        if (members[0].Length == 1 && members[0].File.Tokens[members[0].Start].Kind == Kind.Id) return true;
        var leading = members.Count(m => m.File.Tokens.Take(m.Start).Count(Meaningful) <= 1);
        return leading * 2 >= members.Count;
    }

    /// <summary>
    /// The shared word or phrase, widened to the right and then the left for as long as more than
    /// two thirds of the group carry the same next word: {Chat Spark ×5, Chart Spark} → "Chat Spark".
    /// </summary>
    private static string GroupName(List<Anchor> members)
    {
        var spans = members.Select(m => (m.File.Tokens, m.Start, End: m.Start + m.Length)).ToList();
        var words = members[0].Length;

        while (words < MaxGroupWords)
        {
            var next = MajorityKey(spans.Select(s => s.End < s.Tokens.Length ? s.Tokens[s.End] : null), members.Count);
            if (next is null) break;
            spans = spans.Where(s => s.End < s.Tokens.Length && s.Tokens[s.End].Key == next)
                .Select(s => (s.Tokens, s.Start, s.End + 1)).ToList();
            words++;
        }
        while (words < MaxGroupWords)
        {
            var previous = MajorityKey(spans.Select(s => s.Start > 0 ? s.Tokens[s.Start - 1] : null), members.Count);
            if (previous is null) break;
            spans = spans.Where(s => s.Start > 0 && s.Tokens[s.Start - 1].Key == previous)
                .Select(s => (s.Tokens, s.Start - 1, s.End)).ToList();
            words++;
        }

        var (tokens, start, end) = spans[0];
        return string.Join(' ', tokens[start..end].Select(t => t.Display));
    }

    private static string? MajorityKey(IEnumerable<Token?> neighbours, int groupSize)
    {
        var top = neighbours
            .Where(t => t is { Kind: Kind.Distinctive or Kind.Descriptor or Kind.Acronym })
            .GroupBy(t => t!.Key)
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key, StringComparer.Ordinal)
            .FirstOrDefault();
        return top is not null && top.Count() * 3 > groupSize * 2 ? top.Key : null;
    }

    private static int IndexOfSequence(string[] keys, string[] sequence)
    {
        for (var i = 0; i + sequence.Length <= keys.Length; i++)
        {
            var ok = true;
            for (var j = 0; j < sequence.Length && ok; j++) ok = keys[i + j] == sequence[j];
            if (ok) return i;
        }
        return -1;
    }

    // ---- A file on its own -----------------------------------------------------------------------------

    /// <summary>
    /// The first subject word and what directly follows it, at most three words, never ending on a
    /// descriptor: "Release_Tracker_FE_v0.6" → "Release Tracker", "Metrics_Presentation" → "Metrics".
    /// With no subject word, an acronym and its neighbour: "XP Test File" → "XP Test".
    /// Null when the name says nothing about a subject ("Book1", "log").
    /// </summary>
    private static string? OwnSubject(Token[] tokens)
    {
        var start = Array.FindIndex(tokens, t => t.Kind == Kind.Distinctive);
        if (start >= 0)
        {
            var end = start + 1;
            while (end < tokens.Length && end - start < MaxOwnWords && !tokens[end].BreakBefore
                   && tokens[end].Kind is Kind.Distinctive or Kind.Descriptor)
                end++;
            while (tokens[end - 1].Kind == Kind.Descriptor) end--;
            return string.Join(' ', tokens[start..end].Select(t => t.Display));
        }

        start = Array.FindIndex(tokens, t => t.Kind == Kind.Acronym);
        if (start < 0) return null;
        var withNext = start + 1 < tokens.Length && !tokens[start + 1].BreakBefore
            && tokens[start + 1].Kind is Kind.Descriptor or Kind.Acronym;
        return string.Join(' ', tokens[start..(start + (withNext ? 2 : 1))].Select(t => t.Display));
    }
}
