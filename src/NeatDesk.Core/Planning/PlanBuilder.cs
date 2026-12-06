using NeatDesk.Core.Classification;
using NeatDesk.Core.Configuration;
using NeatDesk.Core.Models;

namespace NeatDesk.Core.Planning;

public static class ConflictResolver
{
    /// <summary>Returns <paramref name="desired"/>, or "name (2).ext", "name (3).ext"… until one is free.</summary>
    public static string MakeUnique(string desired, bool isDirectory, Func<string, bool> isTaken, string suffixWord = "")
    {
        if (!isTaken(desired)) return desired;
        var dir = Path.GetDirectoryName(desired)!;
        var ext = isDirectory ? "" : Path.GetExtension(desired);
        var stem = isDirectory ? Path.GetFileName(desired) : Path.GetFileNameWithoutExtension(desired);
        if (suffixWord.Length > 0)
        {
            var named = Path.Combine(dir, $"{stem} ({suffixWord}){ext}");
            if (!isTaken(named)) return named;
        }
        for (var n = 2; ; n++)
        {
            var label = suffixWord.Length > 0 ? $"{suffixWord} {n}" : n.ToString();
            var candidate = Path.Combine(dir, $"{stem} ({label}){ext}");
            if (!isTaken(candidate)) return candidate;
        }
    }
}

/// <summary>Turns a scan into a list of proposed moves. Changes nothing on disk.</summary>
public sealed class PlanBuilder(RuleSet rules, ClassificationEngine engine)
{
    public const string DuplicatesFolder = "_Duplicates";
    private static readonly HashSet<string> DateGrouped = ["Images", "Screenshots", "Videos"];

    public OrganizationPlan Build(FolderSnapshot snapshot, DateGrouping grouping = DateGrouping.None,
        bool groupBySubject = true)
    {
        var ownFolders = new HashSet<string>(rules.Categories, StringComparer.OrdinalIgnoreCase) { DuplicatesFolder };
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var moves = new List<PlannedMove>();
        var categories = new List<string>();

        var classified = new List<(FileItem Item, ClassificationResult? Result)>();
        foreach (var item in snapshot.LooseItems.OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase))
        {
            // Folders NeatDesk itself created are already organized.
            if (item.IsDirectory && ownFolders.Contains(item.Name)) continue;
            classified.Add((item, engine.Classify(item)));
        }

        var subjects = groupBySubject ? FindSubjects(snapshot.Root, classified) : [];

        foreach (var (item, classification) in classified)
        {
            var result = classification;
            if (result is null) continue;
            if (subjects.TryGetValue(item.Path, out var subject))
                result = new ClassificationResult(subject.Folder, subject.Reason, "Subject");

            var targetDir = Path.Combine(snapshot.Root, result.Category);
            if (!item.IsDirectory && DateGrouped.Contains(result.Category))
            {
                var local = item.ModifiedUtc.ToLocalTime();
                targetDir = grouping switch
                {
                    DateGrouping.Year => Path.Combine(targetDir, local.ToString("yyyy")),
                    DateGrouping.YearMonth => Path.Combine(targetDir, local.ToString("yyyy-MM")),
                    _ => targetDir,
                };
            }

            var destination = ConflictResolver.MakeUnique(
                Path.Combine(targetDir, item.Name),
                item.IsDirectory,
                p => taken.Contains(p) || File.Exists(p) || Directory.Exists(p));
            taken.Add(destination);

            moves.Add(new PlannedMove(item.Path, destination, result.Category, result.Reason,
                item.IsDirectory, item.Size, item.ModifiedUtc));
            if (!categories.Contains(result.Category) && !Directory.Exists(Path.Combine(snapshot.Root, result.Category)))
                categories.Add(result.Category);
        }

        var clutter = snapshot.TopLevelCount == 0 ? 0 : (double)moves.Count / snapshot.TopLevelCount;
        return new OrganizationPlan(
            snapshot.Root,
            moves,
            categories,
            HealthScore.From(clutter, 0),
            HealthScore.From(0, 0));
    }

    /// <summary>
    /// Subject grouping outranks type and keyword rules, but not screenshots, project folders,
    /// or rules marked KeepSeparate (passwords stay apart from everything else).
    /// </summary>
    private Dictionary<string, SubjectAssignment> FindSubjects(
        string root, List<(FileItem Item, ClassificationResult? Result)> classified)
    {
        var separate = rules.NameRules.Where(r => r.KeepSeparate).Select(r => r.Category)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var files = classified
            .Where(c => !c.Item.IsDirectory
                && c.Result is { Signal: "Extension" or "Name" }
                && !(c.Result.Signal == "Name" && separate.Contains(c.Result.Category)))
            .Select(c => c.Item);
        // Only folders that are staying put: one about to move into Projects is not a home for files.
        var folders = classified.Where(c => c.Item.IsDirectory && c.Result is null).Select(c => c.Item.Name);

        // A file known only by its type gets a folder named after its own subject; one that a keyword
        // rule already placed (Finance, Travel…) keeps that category unless it shares a subject with others.
        // Installers and temp files are about what the file is, not a subject, so they stay by type.
        var typeOnly = classified
            .Where(c => c.Result is { Signal: "Extension", Category: not ("Installers" or "Temp Files") })
            .Select(c => c.Item.Path)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var found = SubjectGrouper.Group(files, folders, rules, f => typeOnly.Contains(f.Path));
        // A subject folder cannot be created where a file of the same name already sits.
        foreach (var path in found.Where(f => File.Exists(Path.Combine(root, f.Value.Folder))).Select(f => f.Key).ToList())
            found.Remove(path);
        return found;
    }
}
