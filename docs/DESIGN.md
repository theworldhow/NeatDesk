# NeatDesk — Smart File Organizer for Windows: Design

Status: approved. Phase 1 is built and tested; Phases 2 and 3 are not started.

## 1. Decisions that shape everything else

| # | Decision | Why |
|---|----------|-----|
| 1 | **Organize in place.** Category folders are created inside the selected folder (`Downloads\Installers`, …). | Matches the spec's Downloads example; every move stays on one volume, so each move is an atomic rename and cannot half-copy. |
| 2 | **Only loose items at the folder's top level are moved.** Existing subfolders are scanned (analytics, duplicates, large files) but left where they are, except recognised project folders, which move as one unit to `Projects\`. | Subfolders are the user's own prior organization; flattening them is the likeliest way to upset someone. Also makes re-running idempotent. |
| 3 | **Nothing is ever deleted or overwritten.** Name collisions get `name (2).ext`; duplicates are only moved to `_Duplicates\`. | "Never lose user data" is the top requirement. |
| 4 | **Journal first, then move.** Each operation is written to SQLite as `Pending` before the move and marked `Done` after. | A crash mid-session leaves a journal that can still be undone or resumed. |
| 5 | **Core engine has no UI dependency** (`NeatDesk.Core`, plain `net8.0`). WPF lives in `NeatDesk.App`. | Testable without a window; a CLI, scheduler or plugins can reuse it later. |
| 6 | **Built-in classifiers use the same interface plugins will use.** | Plugin support in Phase 3 becomes "load more of these", not a rewrite. |
| 7 | **Rules are data** (`rules.json`), not code. | Categories and keywords can be tuned without a rebuild; "Advanced rules" in Phase 3 is an editor over this file. |

Two places where the spec contradicts itself, and how this design resolves them:

- `IMG_2291.jpg` is listed under both *Photos* and the *Screenshot* patterns. Resolution: `Screenshot`, `Screen Shot`, `Capture`, `Snip` → **Screenshots**; `IMG_`, `DSC_`, `Photo` → **Images**. ("Photos" is not in the default category list; Images is.)
- Projects are sent to "Software Projects" in one place and "Projects / Technology / Development" in another. Resolution: one destination, **Projects\\**.

## 2. Architecture

```mermaid
flowchart LR
  subgraph App["NeatDesk.App (WPF, MVVM)"]
    V[MainWindow] --> VM[MainViewModel]
    VM --> HV[HistoryViewModel]
    VM --> SV[SettingsViewModel]
  end
  subgraph Core["NeatDesk.Core"]
    O[OrganizerService facade]
    G[SafetyGuard]
    S[FolderScanner]
    C[ClassificationEngine]
    P[PlanBuilder]
    X[MoveExecutor]
    U[UndoService]
    A[Analyzers: Duplicates, LargeFiles, HealthScore]
    PL[PluginHost]
  end
  subgraph Data["%LocalAppData%\\NeatDesk"]
    R[(rules.json / settings.json)]
    DB[(history.db SQLite)]
    L[(logs)]
  end
  VM --> O
  O --> G --> S --> C --> P --> X
  O --> A
  O --> U
  C --> PL
  A --> PL
  C --> R
  X --> DB
  U --> DB
  X --> L
```

Pipeline for one run:

```mermaid
sequenceDiagram
  actor User
  User->>VM: Select Folder
  VM->>Core: Validate(path)  [SafetyGuard]
  User->>VM: Analyze
  VM->>Core: ScanAsync → FolderSnapshot
  Core->>Core: Classify each loose item (signals vote)
  Core->>Core: Analyzers (duplicates, large files, score)
  Core->>VM: OrganizationPlan + AnalysisReport (preview)
  User->>VM: Organize
  VM->>Core: ExecuteAsync(plan)
  loop each PlannedMove
    Core->>DB: insert Operation (Pending)
    Core->>FS: re-verify source, Move
    Core->>DB: mark Done / Failed / Skipped
  end
  Core->>VM: SessionResult + after-score
  User->>VM: Undo
  VM->>Core: UndoSession(id) (reverse order)
```

## 3. Classification engine

Each signal inspects an item and returns zero or more votes. The engine takes the highest `Weight × Confidence`; the winning vote's `Reason` is shown in the preview so the user can see *why*.

| Order | Signal | Example | Weight |
|-------|--------|---------|--------|
| 1 | `ProjectContextSignal` — folder contains `.git`, `*.sln`, `pom.xml`, `build.gradle`, `package.json`, `Cargo.toml`, `go.mod`, `src\` + build file | `my-api\` → Projects (atomic) | 100 |
| 2 | `ScreenshotSignal` — image extension + name pattern | `Screenshot_20261124.png` → Screenshots | 90 |
| 3 | `NamePatternSignal` — keyword/regex groups from `rules.json` | `Invoice_2026.pdf` → Finance; `Resume.docx` → Career; `Flight Details.pdf` → Travel; `Azure Design.pdf` → Technology; `Meeting Notes.docx` → Work | 70 |
| 4 | `ExtensionSignal` | `.xlsx` → Spreadsheets; `.exe/.msi` → Installers; `.zip/.7z` → Archives; `.tmp/.crdownload` → Temp Files | 40 |
| 5 | Fallback | no extension / unrecognised → Unknown | 0 |

Keyword matching is on whole tokens (name split on space, `_`, `-`, `.`, camelCase), so "tax" matches `Tax_Return` but not `Syntax.pdf`.

When several keywords match, the longest phrase wins ("boarding pass" → Travel beats "pass" → Credentials).

**Subject grouping** (`SubjectGrouper`, on by default; Settings). After classification, the planner reads the full names of all loose files together. Names only are read; file contents are never opened.

*Reading a name.* The name is split into words on separators; `MDTDeep` → MDT, Deep and `CursorAI` → Cursor, AI, while product-style names (`RxOutputs`, `InstClaims`) stay whole; caps-lock typing is repaired (`cHART` → Chart). ` - `, brackets and commas mark part boundaries. Each word gets a role:

| Role | Meaning | Examples |
|------|---------|----------|
| Distinctive | names a subject | MDT, Snyk, Pharmacy, RxOutputs |
| Descriptor | says what kind of document it is; also every keyword a category rule uses | presentation, design, report, notes, invoice |
| Acronym | two capitals; meaningful only beside another word | AI, XP |
| Id | reference code mixing letters and digits; links files, never names a single file's folder | APM0007975 |
| Noise | versions, dates, numbers, copy markers | v2, 053025, (1), final, autosaved, WIP |
| Stop | grammar words | the, and, of, before |

A plain plural "s" is ignored when matching (Claim = Claims). In a folder of 6+ files, a word in more than 60% of the names describes the whole folder and is treated as a stop word, so finer subjects show through.

*Passes.*

1. **Existing folders.** A file whose name contains the name of one of the user's top-level folders joins it.
2. **Shared subjects.** Candidates are every distinctive word or Id, and every two-word phrase of meaningful words. The candidate shared by the most files (at least 2) becomes a folder; ties go to the longer phrase, then the earlier position; repeat until nothing is shared. Consequences: a descriptor alone never links files (`Metrics_Presentation` and `…Agents_Presentation` stay apart), but a shared phrase does (`Status Report Jan/Feb` → `Status Report`; versions of one document stay together). A candidate must be among the first two meaningful words in at least half of its files, because people put the subject first; a shared Id is exempt. The folder name widens right, then left, while more than two thirds of the group carry the same next word, up to 4 words (`Chat Spark` ×5 + `cHART sPARK` → `Chat Spark`).
3. **Single files.** A file that shares nothing and is known only by its type is filed under its own subject: the first distinctive word and what directly follows within the same part of the name, at most 3 words, never ending on a descriptor (`Release_Tracker_FE_v0.6.accde` → `Release Tracker`, `Metrics_Presentation` → `Metrics`). With no distinctive word, an acronym and its neighbour (`XP Test File.zip` → `XP Test`). A name with no subject (`Book1.csv`, `log.png`) falls back to its type folder. Files a keyword rule already placed (Finance, Travel…) keep that category; installers and temp files stay by type.

Subject grouping overrides extension and keyword results, but never screenshots, project folders, or rules marked `KeepSeparate` — the **Credentials** rule (password, pwd, pass, login, secret…) is marked so, keeping password files apart.


`rules.json` carries a `Version`; an older file gains newly introduced default categories and rules on load, keeping the user's edits.

Date grouping (off by default; Settings): appends `\yyyy` or `\yyyy-MM` for Images, Screenshots and Videos, using last-write time.

Default categories: Documents, Spreadsheets, Presentations, Images, Videos, Audio, Finance, Travel, Technology, Career, Projects, Software, Archives, Installers, Temp Files, Downloads, Screenshots, Work, Personal, Miscellaneous, Unknown. Only folders that actually receive files are created.

## 4. Safety model

**Refused as a target folder** (checked on Select, again on Organize): drive roots, the user-profile root, and anything equal to or under `Windows`, `Program Files`, `Program Files (x86)`, `ProgramData`, `AppData`, `$Recycle.Bin`, `System Volume Information`. Paths are normalised and resolved via `Environment.GetFolderPath` rather than string-matched.

**Never moved, even inside an allowed folder:**
- hidden or system files, `desktop.ini`, `thumbs.db`
- reparse points (symlinks, junctions) — not followed either
- `.lnk` / `.url` shortcuts (keeps Desktop and Start-menu style folders working)
- files currently locked by another process (reported as Skipped)
- NeatDesk's own category and `_Duplicates` folders

Cloud-only OneDrive files *are* moved: a rename inside the synced folder does not download them, and skipping them would make NeatDesk useless on OneDrive-backed Desktop and Documents folders. They must never be hashed in Phase 2, since reading them triggers a download.

**At execution time:** each source is re-checked (still exists, same size and last-write time as when analysed); otherwise it is skipped, not guessed at. Destination collisions get a numbered suffix. The run is cancellable between operations.

**Undo:** replays a session's `Done` operations in reverse. If the original path has since been occupied, the file is restored as `name (restored).ext` and flagged. Category folders that NeatDesk created and that are empty afterwards are removed; nothing else is. Restore Last Session, Restore Specific Session and Restore All are the same routine over different session sets.

## 5. Analysis

- **Duplicates:** group by size first; SHA-256 only where sizes collide, streamed with cancellation. Policies: Keep Newest / Keep Oldest; the non-kept copies are *proposed* for a move to `_Duplicates\`, plus a CSV report. Never automatic, never deleted.
- **Large files:** buckets at 100 MB, 500 MB, 1 GB, 5 GB; top 20 list; a recommendation per file by type (e.g. installers → safe to archive, videos → external drive, old archives → review).
- **Health score** (all 0–100):
  - Clutter = loose top-level items that would move ÷ all top-level items
  - Duplicate = bytes in redundant copies ÷ total bytes
  - Organization = 100 − (0.7 × Clutter + 0.3 × Duplicate)
  - "After" is projected from the plan in the preview, then re-measured once the run finishes.
- **Search/filter** works on the preview list (name, category, reason) before anything moves.

## 6. Class diagram (core)

```mermaid
classDiagram
  class OrganizerService {
    +ValidateFolder(path) GuardResult
    +AnalyzeAsync(path, options, progress, ct) AnalysisResult
    +ExecuteAsync(plan, progress, ct) SessionResult
    +UndoAsync(sessionIds, ct) UndoResult
  }
  class SafetyGuard { +CheckTarget(path) GuardResult +IsMovable(item) bool }
  class FolderScanner { +ScanAsync(path, ct) FolderSnapshot }
  class FolderSnapshot { +Root +LooseItems +AllFiles +TotalFolders }
  class FileItem { +Path +Name +Extension +Size +Modified +Attributes +IsDirectory }
  class IClassificationSignal { <<interface>> +Name +Weight +Evaluate(item, context) ClassificationVote? }
  class ClassificationEngine { +Classify(item, context) ClassificationResult }
  class ClassificationVote { +Category +Confidence +Reason }
  class PlanBuilder { +Build(snapshot, results, options) OrganizationPlan }
  class OrganizationPlan { +Root +Moves +CategoriesToCreate +ScoreBefore +ScoreAfterProjected }
  class PlannedMove { +Source +Destination +Category +Reason +IsDirectory +Size +Modified }
  class MoveExecutor { +ExecuteAsync(plan, journal, progress, ct) SessionResult }
  class IOperationJournal { <<interface>> +BeginSession() +RecordPending() +MarkResult() +GetSessions() +GetOperations(id) }
  class SqliteJournal
  class UndoService { +UndoAsync(sessionIds, ct) UndoResult }
  class IAnalyzer { <<interface>> +AnalyzeAsync(snapshot, ct) AnalyzerReport }
  class DuplicateAnalyzer
  class LargeFileAnalyzer
  class HealthScoreCalculator
  class PluginHost { +Signals +Analyzers +Load(dir) }

  OrganizerService --> SafetyGuard
  OrganizerService --> FolderScanner
  OrganizerService --> ClassificationEngine
  OrganizerService --> PlanBuilder
  OrganizerService --> MoveExecutor
  OrganizerService --> UndoService
  OrganizerService --> IAnalyzer
  FolderScanner --> FolderSnapshot
  FolderSnapshot o-- FileItem
  ClassificationEngine o-- IClassificationSignal
  IClassificationSignal ..> ClassificationVote
  PlanBuilder --> OrganizationPlan
  OrganizationPlan o-- PlannedMove
  MoveExecutor --> IOperationJournal
  UndoService --> IOperationJournal
  IOperationJournal <|.. SqliteJournal
  IAnalyzer <|.. DuplicateAnalyzer
  IAnalyzer <|.. LargeFileAnalyzer
  PluginHost o-- IClassificationSignal
  PluginHost o-- IAnalyzer
```

## 7. History database (`history.db`, SQLite, WAL mode)

```sql
CREATE TABLE Session (
  Id            TEXT PRIMARY KEY,        -- GUID
  RootPath      TEXT NOT NULL,
  StartedUtc    TEXT NOT NULL,
  CompletedUtc  TEXT,
  Status        TEXT NOT NULL,           -- Running | Completed | Cancelled | Failed | Undone | PartiallyUndone
  FilesMoved    INTEGER NOT NULL DEFAULT 0,
  ScoreBefore   INTEGER,
  ScoreAfter    INTEGER
);

CREATE TABLE Operation (
  Id            INTEGER PRIMARY KEY AUTOINCREMENT,
  SessionId     TEXT NOT NULL REFERENCES Session(Id),
  Seq           INTEGER NOT NULL,
  Kind          TEXT NOT NULL,           -- MoveFile | MoveDirectory | CreateDirectory
  SourcePath    TEXT NOT NULL,
  DestPath      TEXT NOT NULL,
  Category      TEXT,
  Reason        TEXT,
  SizeBytes     INTEGER,
  TimestampUtc  TEXT NOT NULL,
  Status        TEXT NOT NULL,           -- Pending | Done | Failed | Skipped | Undone
  Error         TEXT
);
CREATE INDEX IX_Operation_Session ON Operation(SessionId, Seq);
```

`CreateDirectory` rows are how Undo knows which folders it is allowed to remove. A session left `Running` at startup means a crash; the app offers to undo it.

## 8. Project structure

```
NeatDesk.sln
src/
  NeatDesk.Core/                 net8.0
    Models/          FileItem, FolderSnapshot, Category, PlannedMove, OrganizationPlan, results
    Safety/          SafetyGuard, ProtectedPaths
    Scanning/        FolderScanner
    Classification/  ClassificationEngine, IClassificationSignal, Signals/*, NameTokenizer
    Planning/        PlanBuilder, ConflictResolver
    Execution/       MoveExecutor, IFileSystem (seam for tests)
    History/         IOperationJournal, SqliteJournal, UndoService
    Analysis/        IAnalyzer, DuplicateAnalyzer, LargeFileAnalyzer, HealthScoreCalculator
    Configuration/   RuleSet, AppSettings, ConfigStore, DefaultRules.json (embedded)
    Plugins/         PluginHost, plugin contracts
    OrganizerService.cs
  NeatDesk.App/                  net8.0-windows, WPF
    App.xaml, MainWindow.xaml
    ViewModels/      MainViewModel, PreviewItemViewModel, HistoryViewModel, SettingsViewModel
    Views/           HistoryView, SettingsView (flyouts inside the one window)
    Services/        FolderPickerService, DialogService
    Themes/          Styles.xaml
tests/
  NeatDesk.Core.Tests/           xUnit; uses real temp directories
docs/DESIGN.md
```

NuGet packages: `CommunityToolkit.Mvvm`, `Microsoft.Data.Sqlite`, `xunit` (tests only). The app itself needs no network at run time; restoring these packages at build time does need nuget.org or an internal feed.

## 9. User interface (single window)

```
┌──────────────────────────────────────────────────────────────────┐
│ NeatDesk                                   History  Settings     │
│ [ Select Folder ]  C:\Users\me\Downloads   [ Analyze ] [Organize]│
├──────────────────────────────────────────────────────────────────┤
│ Organization 28% → 94%   Clutter 82%   Duplicates 12%            │
│ 1,204 files · 37 folders · 41 duplicates · 2.1 GB reclaimable    │
├──────────────────────────────────────────────────────────────────┤
│ Search [ invoices____ ]   Category [ All ▾ ]                     │
│  File                     →  Goes to        Why                  │
│  Invoice_2026.pdf            Finance        name contains invoice│
│  setup_x64.exe               Installers     .exe                 │
│  my-api\                     Projects       contains .git, pom   │
│ ─ tabs: Preview | Duplicates | Large files ───────────────────── │
├──────────────────────────────────────────────────────────────────┤
│ ▓▓▓▓▓▓▓▓░░░░ 312 / 480 moved                    [ Undo last ]    │
└──────────────────────────────────────────────────────────────────┘
```

Organize is disabled until an analysis exists and re-disabled if the folder changes. Settings holds only: date grouping (off / year / year-month), duplicate policy, and "open rules file".

## 10. Plugin design (Phase 3, seams present from Phase 1)

Contracts in `NeatDesk.Core.Plugins`: `IClassificationSignal` (AI, OCR, image and content classifiers), `IAnalyzer` (extra reports), `IFolderSource` (OneDrive, SharePoint exports, Outlook attachments). `PluginHost` loads assemblies from `%LocalAppData%\NeatDesk\plugins` into isolated `AssemblyLoadContext`s. Plugins can only *vote* and *report*; they never touch the file system — all moves still go through `PlanBuilder` → `SafetyGuard` → `MoveExecutor`, so a plugin cannot bypass preview, journaling or undo. Scheduled cleanup is a headless entry point over `OrganizerService` registered with Windows Task Scheduler.

## 11. Implementation plan

**Phase 1 — core loop (the MVP)**
1. Solution, projects, models, default `rules.json`.
2. `SafetyGuard` + tests for every protected location.
3. `FolderScanner` (skips reparse points, hidden/system, placeholders).
4. Classification engine and the four signals + table-driven tests using the spec's own examples.
5. `PlanBuilder` with conflict resolution and project-folder atomicity.
6. `SqliteJournal`, `MoveExecutor`, `UndoService` + round-trip tests: organize → undo leaves the tree byte-for-byte as it started.
7. WPF window: Select / Analyze / Organize / Undo, preview grid, search, progress.

**Phase 2 — insight**
8. `DuplicateAnalyzer`, duplicate tab, policies, CSV report.
9. `LargeFileAnalyzer`, top-20 tab, recommendations.
10. `HealthScoreCalculator`, before/after header, analytics strip.
11. History view: restore specific session / restore all; crash-recovery prompt.

**Phase 3 — extensibility**
12. Rules editor over `rules.json`.
13. `PluginHost` loading from disk + a sample plugin.
14. Scheduled cleanup via Task Scheduler.

Done for Phase 1 means: all core tests pass, and a manual run against a copy of a real Downloads folder organizes it and undoes it cleanly.

## 12. Build, test, package

Requires the .NET 8 SDK. `nuget.config` in the repo root points at nuget.org because this machine's user-level NuGet config lists no sources.

- Test: `dotnet test`
- Package: `dotnet publish src/NeatDesk.App -c Release -o dist` produces a single self-contained `dist\NeatDesk.exe` (about 64 MB, win-x64) that runs on Windows 10/11 without .NET installed. The exe is unsigned, so SmartScreen warns on first run and managed PCs may block it.
- Per-user data (`rules.json`, `settings.json`, `history.db`) is created on first run under `%LocalAppData%\NeatDesk`.

## 13. macOS version

`src/NeatDesk.Mac` is an Avalonia port of the WPF window over the same `NeatDesk.Core`; the engine itself is unchanged apart from platform-aware safety and rules.

- **Safety on macOS** (`SafetyGuard.CreateUnixDefault`): refuses `/`, `/Users`, `/Volumes` and every mounted volume's root, the home folder itself, and everything under `/System`, `/Library`, `/Applications`, `/usr`, `/private`, `/var`, `/tmp`, `~/Library`, `~/.Trash`, `~/.config` and `~/.local`. `.DS_Store`, `.localized`, dot-files and `.webloc`/`.inetloc`/`.fileloc` shortcuts are never moved. App bundles (`*.app`) are folders and are left in place.
- **Rules**: `.dmg`, `.pkg`, `.mpkg` → Installers; `.numbers` → Spreadsheets; `.key` → Presentations; `.pages` → Documents; `.heif` → Images; "Screen Recording …" videos → Screenshots.
- **Data folder**: `~/Library/Application Support/NeatDesk`.
- **Selecting a folder**: the native picker, dropping a folder on the window, or `open -a NeatDesk --args <folder>`.
- **Packaging** (`build/package-mac.sh`): self-contained `dotnet publish` for `osx-arm64` and `osx-x64`, wrapped in `NeatDesk.app` with `build/Info.plist` and the icon from `build/make_icon.py`, ad-hoc signed with the hardened runtime and JIT entitlements, then a drag-to-Applications `.dmg`. It is not notarized (that needs a paid Apple Developer ID), so first launch needs "Open Anyway".
