using NeatDesk.Core;
using NeatDesk.Core.Classification;
using NeatDesk.Core.Configuration;
using NeatDesk.Core.History;
using NeatDesk.Core.Models;
using NeatDesk.Core.Planning;
using NeatDesk.Core.Safety;

namespace NeatDesk.Core.Tests;

/// <summary>A scratch folder beside the test binaries (not under AppData, which the guard refuses).</summary>
public sealed class Sandbox : IDisposable
{
    private readonly string _base = Path.Combine(AppContext.BaseDirectory, "sandbox", Guid.NewGuid().ToString("N"));

    public Sandbox()
    {
        Root = Path.Combine(_base, "target");
        Directory.CreateDirectory(Root);
        Service = new OrganizerService(Path.Combine(_base, "data"));
    }

    public string Root { get; }
    public OrganizerService Service { get; }

    /// <summary>Tests write paths Windows-style; this makes them work on macOS and Linux too.</summary>
    public static string N(string relative) => relative.Replace('\\', Path.DirectorySeparatorChar);

    public string Add(string relative, string content = "x")
    {
        var path = Path.Combine(Root, N(relative));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    public bool Has(string relative) =>
        File.Exists(Path.Combine(Root, N(relative))) || Directory.Exists(Path.Combine(Root, N(relative)));

    /// <summary>Every file and folder under the root, with file contents.</summary>
    public SortedDictionary<string, string> Tree()
    {
        var tree = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in Directory.EnumerateDirectories(Root, "*", SearchOption.AllDirectories))
            tree[Path.GetRelativePath(Root, d) + "\\"] = "";
        foreach (var f in Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories))
            tree[Path.GetRelativePath(Root, f)] = File.ReadAllText(f);
        return tree;
    }

    public async Task<SessionResult> OrganizeAsync()
    {
        var analysis = await Service.AnalyzeAsync(Root);
        return await Service.ExecuteAsync(analysis.Plan);
    }

    public void Dispose()
    {
        Service.Dispose();
        try { Directory.Delete(_base, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}

public class ClassificationTests
{
    private static readonly ClassificationEngine Engine = ClassificationEngine.CreateDefault(RuleSet.CreateDefault());

    private static FileItem File(string name) => new(
        @"C:\x\" + name, name, Path.GetExtension(name).TrimStart('.').ToLowerInvariant(),
        10, DateTime.UtcNow, FileAttributes.Normal, false);

    [Theory]
    // The examples from the specification.
    [InlineData("Invoice_2026.pdf", "Finance")]
    [InlineData("Tax_Return_2025.pdf", "Finance")]
    [InlineData("Statement_November.pdf", "Finance")]
    [InlineData("Resume.docx", "Career")]
    [InlineData("Interview_Questions.docx", "Career")]
    [InlineData("Certification.pdf", "Career")]
    [InlineData("Screenshot_20261124.png", "Screenshots")]
    [InlineData("Screen Shot 2026-01-01.png", "Screenshots")]
    [InlineData("IMG_2291.jpg", "Images")]
    [InlineData("Photo_2026.jpg", "Images")]
    [InlineData("Meeting Notes.docx", "Work")]
    [InlineData("Project Status.xlsx", "Work")]
    [InlineData("Requirements.pdf", "Work")]
    [InlineData("Disney Trip 2026.jpg", "Travel")]
    [InlineData("Vegas Vacation.pdf", "Travel")]
    [InlineData("Flight Details.pdf", "Travel")]
    [InlineData("Azure Design.pdf", "Technology")]
    [InlineData("Architecture Review.pptx", "Technology")]
    [InlineData("Databricks Notes.docx", "Technology")]
    // Extension fallbacks and edge cases.
    [InlineData("notes.txt", "Documents")]
    [InlineData("budget2025.xlsx", "Finance")]
    [InlineData("data.xlsx", "Spreadsheets")]
    [InlineData("setup_x64.exe", "Installers")]
    [InlineData("java_installer.exe", "Installers")]
    [InlineData("backup.zip", "Archives")]
    [InlineData("movie.mp4", "Videos")]
    [InlineData("song.mp3", "Audio")]
    [InlineData("download.crdownload", "Temp Files")]
    [InlineData("Program.cs", "Software")]
    [InlineData("Syntax.pdf", "Documents")]
    [InlineData("README", "Unknown")]
    [InlineData("thing.xyz", "Miscellaneous")]
    // Passwords stand apart; a longer phrase beats a shorter one.
    [InlineData("PassNew.txt", "Credentials")]
    [InlineData("wifi passwords.docx", "Credentials")]
    [InlineData("Boarding Pass.pdf", "Travel")]
    [InlineData("Passport scan.pdf", "Travel")]
    [InlineData("Compass.pdf", "Documents")]
    // macOS file types and names.
    [InlineData("GoogleChrome.dmg", "Installers")]
    [InlineData("Zoom.pkg", "Installers")]
    [InlineData("Screenshot 2026-12-05 at 10.15.02.png", "Screenshots")]
    [InlineData("Screen Recording 2026-12-05 at 10.15.02.mov", "Screenshots")]
    [InlineData("holiday.mov", "Videos")]
    [InlineData("Budget.numbers", "Finance")]
    [InlineData("Quarterly.numbers", "Spreadsheets")]
    [InlineData("Pitch.key", "Presentations")]
    public void Classifies(string name, string expected) =>
        Assert.Equal(expected, Engine.Classify(File(name))!.Category);

    [Fact]
    public void Tokenizer_splits_words_camel_case_and_digits() =>
        Assert.Equal(["tax", "return", "2025", "final", "copy"], NameTokenizer.Tokenize("Tax_Return2025-FinalCopy"));

    [Fact]
    public void Every_result_carries_a_reason() =>
        Assert.Contains("invoice", Engine.Classify(File("Invoice_2026.pdf"))!.Reason);
}

public class SubjectGroupingTests
{
    private static async Task<Dictionary<string, string>> Plan(Sandbox box)
    {
        var analysis = await box.Service.AnalyzeAsync(box.Root);
        return analysis.Plan.Moves.ToDictionary(
            m => Path.GetFileName(m.Source), m => m.Category, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task The_desktop_from_the_screenshot_groups_by_subject()
    {
        using var box = new Sandbox();
        foreach (var name in new[]
                 {
                     "Book1.csv", "Copy of snyk_issues_detail_09_23_2025.xlsx", "FTP Script.txt", "log.png",
                     "MDT - Member Data Transition_APM0007975_actuals_data_request.xlsx",
                     "MDT - Member Data Transition_APM0007975_Forecast_File_v2.xlsx",
                     "MDT Cloud Folder Access Instructions.docx", "MDT Transaction.xlsx", "PassNew.txt",
                     "PA_PHARMACY_INPUT_BLUSTC01_20250922_013932.TXT", "Release_Tracker_FE_v0.6.6.3.accde",
                     "Rubrics_User_List.xlsx", "Wlppnt_TX_TOC_Ext_RX_20260514.txt", "XP Test File.zip",
                 })
            box.Add(name);

        var plan = await Plan(box);

        Assert.Equal("MDT", plan["MDT - Member Data Transition_APM0007975_actuals_data_request.xlsx"]);
        Assert.Equal("MDT", plan["MDT - Member Data Transition_APM0007975_Forecast_File_v2.xlsx"]);
        Assert.Equal("MDT", plan["MDT Cloud Folder Access Instructions.docx"]);
        Assert.Equal("MDT", plan["MDT Transaction.xlsx"]);
        Assert.Equal("Credentials", plan["PassNew.txt"]);
        // A file that shares nothing is filed under its own subject.
        Assert.Equal("Snyk", plan["Copy of snyk_issues_detail_09_23_2025.xlsx"]);
        Assert.Equal("FTP", plan["FTP Script.txt"]);
        Assert.Equal("Release Tracker", plan["Release_Tracker_FE_v0.6.6.3.accde"]);
        Assert.Equal("Pharmacy", plan["PA_PHARMACY_INPUT_BLUSTC01_20250922_013932.TXT"]);
        Assert.Equal("XP Test", plan["XP Test File.zip"]);
        Assert.Equal("Rubrics", plan["Rubrics_User_List.xlsx"]);
        Assert.Equal("Wlppnt", plan["Wlppnt_TX_TOC_Ext_RX_20260514.txt"]);
        // Names that say nothing about a subject still go by type.
        Assert.Equal("Spreadsheets", plan["Book1.csv"]);
        Assert.Equal("Images", plan["log.png"]);
    }

    [Fact]
    public async Task The_presentation_folder_from_the_screenshot()
    {
        using var box = new Sandbox();
        foreach (var name in new[]
                 {
                     "AI Documentation and Impact Analysis [Autosaved].pptx", "AI Documentation and Impact Analysis.pptx",
                     "before_after_reduction_template.pptx", "CDES Workload MDTTFPCRS.pptx", "CDES Workload.pptx",
                     "CET Genie_053025 (1).pptx", "CET Genie_053025.pptx", "cHART sPARK.pptx",
                     "Chat Spark - 06012025.pptx", "Chat Spark - 06102025.pptx", "Chat Spark - 06122025.pptx",
                     "Chat Spark - AI Chat Agent.pptx", "Chat Spark.pptx", "EDW - SAP feeds.pptx",
                     "esl-integration-strategy-and-roadmap.pptx", "File tracker repository.vsdx", "IBM i AI Coding.pptx",
                     "InstClaims - HighLevel Design .pptx", "IRx NRT Claim feed Process.pptx",
                     "ITPR076868_Evidence_Based_Design_Cost_Assist.pptx", "MDT - DataHub - Lunch and Learn.pptx",
                     "MDT Arch.png", "MDT Arch_Overview.png", "MDT Cognalytics Agent.pptx", "MDT Deep Dive_Detail.pptx",
                     "MDT Roadmap.pptx", "MDTDeep Dive 2022.pptx", "MDT_Overview.pptx", "Metrics_Presentation.pptx",
                     "Microsoft_Power_Virtual_Agents_Presentation (3).pptx", "Newsletter Q4 2024.pptx",
                     "RxOutputs Modernization Perspective (WIP).pptx", "RxOutputs Modernization-Naren.pptx",
                     "Smart_Documentation_CursorAI_Presentation.pptx",
                 })
            box.Add(name);

        var plan = await Plan(box);

        // Versions of one document stay together, named by their shared phrase.
        Assert.Equal("AI Documentation", plan["AI Documentation and Impact Analysis [Autosaved].pptx"]);
        Assert.Equal("AI Documentation", plan["AI Documentation and Impact Analysis.pptx"]);
        Assert.Equal("CET Genie", plan["CET Genie_053025 (1).pptx"]);
        Assert.Equal("CDES Workload", plan["CDES Workload MDTTFPCRS.pptx"]);
        // A caps-lock typo still joins its group, and the majority names the folder.
        Assert.Equal("Chat Spark", plan["cHART sPARK.pptx"]);
        Assert.Equal("Chat Spark", plan["Chat Spark - AI Chat Agent.pptx"]);
        Assert.Equal("Chat Spark", plan["Chat Spark - 06012025.pptx"]);
        // Product-style names are kept whole.
        Assert.Equal("RxOutputs Modernization", plan["RxOutputs Modernization-Naren.pptx"]);
        Assert.Equal("RxOutputs Modernization", plan["RxOutputs Modernization Perspective (WIP).pptx"]);
        Assert.Equal("MDT", plan["MDTDeep Dive 2022.pptx"]);
        Assert.Equal("MDT", plan["MDT_Overview.pptx"]);
        Assert.Equal("MDT", plan["MDT - DataHub - Lunch and Learn.pptx"]);
        // Words that say what kind of document it is never link unrelated files.
        Assert.Equal("Metrics", plan["Metrics_Presentation.pptx"]);
        Assert.Equal("Microsoft Power Virtual", plan["Microsoft_Power_Virtual_Agents_Presentation (3).pptx"]);
        Assert.Equal("Smart Documentation Cursor", plan["Smart_Documentation_CursorAI_Presentation.pptx"]);
        Assert.Equal("InstClaims", plan["InstClaims - HighLevel Design .pptx"]);
        Assert.Equal("Evidence Based", plan["ITPR076868_Evidence_Based_Design_Cost_Assist.pptx"]);
        // A word deep inside two names ("feed") is not a subject.
        Assert.Equal("EDW", plan["EDW - SAP feeds.pptx"]);
        Assert.Equal("IRx NRT Claim", plan["IRx NRT Claim feed Process.pptx"]);
        Assert.Equal("IBM", plan["IBM i AI Coding.pptx"]);
        Assert.Equal("Reduction", plan["before_after_reduction_template.pptx"]);
        Assert.Equal("Tracker Repository", plan["File tracker repository.vsdx"]);
        Assert.Equal("Newsletter", plan["Newsletter Q4 2024.pptx"]);
        Assert.Equal("Work", plan["esl-integration-strategy-and-roadmap.pptx"]);
    }

    [Fact]
    public async Task A_recurring_series_and_a_shared_reference_code_each_form_a_group()
    {
        using var box = new Sandbox();
        box.Add("Status Report Jan.docx");
        box.Add("Status Report Feb.docx");
        box.Add("Forecast APM0007975.xlsx");
        box.Add("Actuals for APM0007975 v2.xlsx");

        var plan = await Plan(box);

        Assert.Equal("Status Report", plan["Status Report Jan.docx"]);
        Assert.Equal("Status Report", plan["Status Report Feb.docx"]);
        Assert.Equal("APM0007975", plan["Forecast APM0007975.xlsx"]);
        Assert.Equal("APM0007975", plan["Actuals for APM0007975 v2.xlsx"]);
    }

    [Fact]
    public async Task A_word_in_nearly_every_name_is_ignored_so_finer_subjects_show()
    {
        using var box = new Sandbox();
        foreach (var name in new[]
                 {
                     "Zephyr Billing plan.docx", "Zephyr Billing costs.xlsx", "Zephyr Claims intake.docx",
                     "Zephyr Claims rules.xlsx", "Zephyr Onboarding.pptx", "Zephyr Billing deck.pptx",
                 })
            box.Add(name);

        var plan = await Plan(box);

        Assert.Equal("Billing", plan["Zephyr Billing plan.docx"]);
        Assert.Equal("Billing", plan["Zephyr Billing deck.pptx"]);
        Assert.Equal("Claims", plan["Zephyr Claims rules.xlsx"]);
        Assert.Equal("Onboarding", plan["Zephyr Onboarding.pptx"]);
    }

    [Fact]
    public async Task A_shared_phrase_names_the_folder_and_mixes_file_types()
    {
        using var box = new Sandbox();
        box.Add("Apollo Launch plan.docx");
        box.Add("apollo_launch_costs.xlsx");
        box.Add("Apollo Launch deck.pptx");
        box.Add("unrelated.pdf");

        var plan = await Plan(box);

        Assert.Equal("Apollo Launch", plan["Apollo Launch plan.docx"]);
        Assert.Equal("Apollo Launch", plan["apollo_launch_costs.xlsx"]);
        Assert.Equal("Apollo Launch", plan["Apollo Launch deck.pptx"]);
        Assert.Equal("Unrelated", plan["unrelated.pdf"]);
    }

    [Fact]
    public async Task Generic_words_numbers_and_rule_keywords_do_not_form_subjects()
    {
        using var box = new Sandbox();
        box.Add("Copy of report 2025.docx");
        box.Add("Copy of list 2025.xlsx");
        box.Add("Invoice March.pdf");
        box.Add("Invoice April.pdf");

        var plan = await Plan(box);

        Assert.Equal("Documents", plan["Copy of report 2025.docx"]);
        Assert.Equal("Spreadsheets", plan["Copy of list 2025.xlsx"]);
        Assert.Equal("Finance", plan["Invoice March.pdf"]);
        Assert.Equal("Finance", plan["Invoice April.pdf"]);
    }

    [Fact]
    public async Task Password_files_never_join_a_subject_folder()
    {
        using var box = new Sandbox();
        box.Add("Zephyr plan.docx");
        box.Add("Zephyr budget notes.docx");
        box.Add("Zephyr passwords.txt");

        var plan = await Plan(box);

        Assert.Equal("Zephyr", plan["Zephyr plan.docx"]);
        Assert.Equal("Credentials", plan["Zephyr passwords.txt"]);
    }

    [Fact]
    public async Task Screenshots_stay_screenshots()
    {
        using var box = new Sandbox();
        box.Add("Zephyr plan.docx");
        box.Add("Zephyr costs.xlsx");
        box.Add("Screenshot Zephyr.png");

        Assert.Equal("Screenshots", (await Plan(box))["Screenshot Zephyr.png"]);
    }

    [Fact]
    public async Task A_single_file_joins_an_existing_folder_about_its_subject()
    {
        using var box = new Sandbox();
        box.Add(@"Zephyr\old.docx");
        box.Add("Zephyr timeline.xlsx");

        await box.OrganizeAsync();

        Assert.True(box.Has(@"Zephyr\Zephyr timeline.xlsx"));
    }

    [Fact]
    public async Task Organize_then_undo_restores_subject_folders_too()
    {
        using var box = new Sandbox();
        box.Add("Zephyr plan.docx", "a");
        box.Add("Zephyr costs.xlsx", "b");
        box.Add("PassNew.txt", "c");
        var before = box.Tree();

        var session = await box.OrganizeAsync();
        Assert.True(box.Has(@"Zephyr\Zephyr plan.docx"));
        Assert.True(box.Has(@"Credentials\PassNew.txt"));
        Assert.Empty((await box.Service.AnalyzeAsync(box.Root)).Plan.Moves);

        await box.Service.UndoAsync(session.SessionId!);
        Assert.Equal(before, box.Tree());
    }

    [Fact]
    public async Task Turning_the_setting_off_goes_back_to_type_only()
    {
        using var box = new Sandbox();
        box.Add("Zephyr plan.docx");
        box.Add("Zephyr costs.xlsx");
        box.Service.Settings.GroupBySubject = false;

        var plan = await Plan(box);

        Assert.Equal("Documents", plan["Zephyr plan.docx"]);
        Assert.Equal("Spreadsheets", plan["Zephyr costs.xlsx"]);
    }

    [Fact]
    public void An_older_rules_file_gains_the_new_rules_and_keeps_user_edits()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "sandbox", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "rules.json"),
                """
                {
                  "Categories": ["Documents", "Recipes"],
                  "Extensions": { "Documents": ["pdf", "txt"] },
                  "NameRules": [ { "Category": "Recipes", "Keywords": ["recipe"] } ]
                }
                """);

            var rules = new ConfigStore(dir).LoadRules();

            Assert.Equal(RuleSet.CurrentVersion, rules.Version);
            Assert.Contains("Recipes", rules.Categories);
            Assert.Contains("Credentials", rules.Categories);
            Assert.Contains(rules.NameRules, r => r.Category == "Recipes");
            Assert.Contains(rules.NameRules, r => r is { Category: "Credentials", KeepSeparate: true });
            Assert.Equal(RuleSet.CurrentVersion, new ConfigStore(dir).LoadRules().Version);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}

public class SafetyGuardTests
{
    private static readonly SafetyGuard Guard = SafetyGuard.CreateDefault();

    public static TheoryData<string> Protected() => new()
    {
        Environment.GetFolderPath(Environment.SpecialFolder.Windows),
        Environment.GetFolderPath(Environment.SpecialFolder.System),
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        Path.GetTempPath(),
        Path.GetPathRoot(Environment.SystemDirectory)!,
        Path.Combine(Path.GetPathRoot(Environment.SystemDirectory)!, "$Recycle.Bin"),
    };

    [Theory]
    [MemberData(nameof(Protected))]
    public void Refuses_protected_locations(string path) => Assert.False(Guard.CheckTarget(path).Allowed, path);

    [Fact]
    public void Refuses_missing_and_empty()
    {
        Assert.False(Guard.CheckTarget(null).Allowed);
        Assert.False(Guard.CheckTarget(@"C:\definitely\not\here\neatdesk").Allowed);
    }

    [Fact]
    public void Allows_an_ordinary_folder()
    {
        using var box = new Sandbox();
        Assert.True(Guard.CheckTarget(box.Root).Allowed);
        Assert.True(Guard.CheckTarget(box.Root + Path.DirectorySeparatorChar).Allowed);
    }

    public static TheoryData<string> MacProtected() => new()
    {
        "/", "/System", "/Library", "/Applications", "/usr/local", "/private/var", "/Users", "/Volumes",
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Mobile Documents"),
    };

    [Theory]
    [MemberData(nameof(MacProtected))]
    public void Refuses_protected_mac_locations(string path)
    {
        if (OperatingSystem.IsWindows() || !Directory.Exists(path)) return;
        Assert.False(Guard.CheckTarget(path).Allowed, path);
    }

    [Fact]
    public void Mac_shortcuts_and_finder_files_are_not_movable()
    {
        static FileItem F(string name) => new("/x/" + name, name,
            Path.GetExtension(name).TrimStart('.').ToLowerInvariant(), 1, DateTime.UtcNow, FileAttributes.Normal, false);
        Assert.False(Guard.IsMovable(F("Apple.webloc")));
        Assert.False(Guard.IsMovable(F(".DS_Store")));
        Assert.True(Guard.IsMovable(F("Report.pdf")));
    }
}

public class OrganizeTests
{
    [Fact]
    public async Task Organize_then_undo_restores_the_folder_exactly()
    {
        using var box = new Sandbox();
        box.Add("Invoice_2026.pdf", "invoice");
        box.Add("Screenshot_1.png", "shot");
        box.Add("setup.exe", "exe");
        box.Add("stuff.zip", "zip");
        box.Add("README", "readme");
        box.Add(@"my-api\pom.xml", "<project/>");
        box.Add(@"my-api\src\Main.java", "class Main {}");
        box.Add(@"Holiday pics\a.jpg", "a");
        var before = box.Tree();

        var result = await box.OrganizeAsync();

        Assert.Equal(6, result.Moved);
        Assert.Equal(0, result.Failed + result.Skipped);
        Assert.True(box.Has(@"Finance\Invoice_2026.pdf"));
        Assert.True(box.Has(@"Screenshots\Screenshot_1.png"));
        Assert.True(box.Has(@"Installers\setup.exe"));
        Assert.True(box.Has(@"Archives\stuff.zip"));
        Assert.True(box.Has(@"Unknown\README"));
        // Projects move whole; other subfolders are left alone.
        Assert.True(box.Has(@"Projects\my-api\src\Main.java"));
        Assert.True(box.Has(@"Holiday pics\a.jpg"));
        Assert.False(box.Has("setup.exe"));

        var undo = await box.Service.UndoAsync(result.SessionId!);

        Assert.Equal(6, undo.Restored);
        Assert.Equal(0, undo.Problems);
        Assert.Equal(before, box.Tree());
        Assert.Equal(SessionStatus.Undone, box.Service.GetSessions().Single().Status);
    }

    [Fact]
    public async Task Second_run_has_nothing_to_do()
    {
        using var box = new Sandbox();
        box.Add("a.pdf");
        box.Add("b.png");
        await box.OrganizeAsync();

        var again = await box.Service.AnalyzeAsync(box.Root);

        Assert.Empty(again.Plan.Moves);
        Assert.Equal(100, again.Plan.ScoreBefore.Organization);
    }

    [Fact]
    public async Task Name_collisions_never_overwrite()
    {
        using var box = new Sandbox();
        box.Add(@"Documents\report.pdf", "old");
        box.Add("report.pdf", "new");

        var result = await box.OrganizeAsync();

        Assert.Equal(1, result.Moved);
        Assert.Equal("old", File.ReadAllText(Path.Combine(box.Root, Sandbox.N(@"Documents\report.pdf"))));
        Assert.Equal("new", File.ReadAllText(Path.Combine(box.Root, Sandbox.N(@"Documents\report (2).pdf"))));
    }

    [Fact]
    public async Task A_file_changed_after_analysis_is_skipped()
    {
        using var box = new Sandbox();
        var path = box.Add("notes.txt", "one");
        var analysis = await box.Service.AnalyzeAsync(box.Root);
        File.WriteAllText(path, "one two three");

        var result = await box.Service.ExecuteAsync(analysis.Plan);

        Assert.Equal(0, result.Moved);
        Assert.Equal(1, result.Skipped);
        Assert.True(box.Has("notes.txt"));
    }

    [Fact]
    public async Task Hidden_files_and_shortcuts_are_left_alone()
    {
        using var box = new Sandbox();
        var hidden = box.Add("secret.pdf");
        File.SetAttributes(hidden, FileAttributes.Hidden);
        box.Add("App.lnk");
        box.Add("desktop.ini");

        var analysis = await box.Service.AnalyzeAsync(box.Root);

        Assert.Empty(analysis.Plan.Moves);
        File.SetAttributes(hidden, FileAttributes.Normal);
    }

    [Fact]
    public async Task Undo_keeps_both_files_when_the_original_name_was_reused()
    {
        using var box = new Sandbox();
        box.Add("a.pdf", "first");
        var result = await box.OrganizeAsync();
        box.Add("a.pdf", "second");

        var undo = await box.Service.UndoAsync(result.SessionId!);

        Assert.Equal(1, undo.Restored);
        Assert.Equal("second", File.ReadAllText(Path.Combine(box.Root, "a.pdf")));
        Assert.Equal("first", File.ReadAllText(Path.Combine(box.Root, "a (restored).pdf")));
    }

    [Fact]
    public async Task Undo_leaves_category_folders_that_gained_other_files()
    {
        using var box = new Sandbox();
        box.Add("a.pdf");
        var result = await box.OrganizeAsync();
        box.Add(@"Documents\added-later.pdf");

        var undo = await box.Service.UndoAsync(result.SessionId!);

        Assert.Equal(1, undo.Restored);
        Assert.True(box.Has("a.pdf"));
        Assert.True(box.Has(@"Documents\added-later.pdf"));
    }

    [Fact]
    public async Task Date_grouping_adds_a_year_folder_for_images()
    {
        using var box = new Sandbox();
        var path = box.Add("IMG_1.jpg");
        File.SetLastWriteTime(path, new DateTime(2025, 6, 1, 12, 0, 0));
        box.Service.Settings.DateGrouping = DateGrouping.Year;

        await box.OrganizeAsync();

        Assert.True(box.Has(@"Images\2025\IMG_1.jpg"));
    }

    [Fact]
    public async Task Undo_all_restores_every_session()
    {
        using var box = new Sandbox();
        box.Add("a.pdf");
        await box.OrganizeAsync();
        box.Add("b.png");
        await box.OrganizeAsync();

        var undo = await box.Service.UndoAllAsync();

        Assert.Equal(2, undo.Restored);
        Assert.True(box.Has("a.pdf") && box.Has("b.png"));
        Assert.False(box.Has("Documents") || box.Has("Images"));
    }

    [Fact]
    public void MakeUnique_numbers_until_free()
    {
        var taken = new HashSet<string> { @"C:\x\a.txt", @"C:\x\a (2).txt" };
        Assert.Equal(@"C:\x\a (3).txt", ConflictResolver.MakeUnique(@"C:\x\a.txt", false, taken.Contains));
    }
}
