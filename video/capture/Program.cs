// Runs the real NeatDesk window against a sample folder and saves screenshots for the demo video.
// Uses its own data folder, so the user's real NeatDesk history is untouched.
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NeatDesk.App;
using NeatDesk.App.ViewModels;
using NeatDesk.Core;

public static class Program
{
    private static string _out = "";

    [STAThread]
    public static void Main(string[] args)
    {
        var videoDir = Path.GetFullPath(args.Length > 0 ? args[0] : ".");
        _out = Path.Combine(videoDir, "shots");
        Directory.CreateDirectory(_out);
        var demo = Path.Combine(videoDir, "demo", "Team Share");
        var data = Path.Combine(videoDir, "demo", "_data");
        if (Directory.Exists(Path.Combine(videoDir, "demo"))) Directory.Delete(Path.Combine(videoDir, "demo"), true);
        CreateSampleFolder(demo);

        var app = new Application();
        var window = new MainWindow { Width = 1280, Height = 900, WindowStartupLocation = WindowStartupLocation.CenterScreen };
        var vm = (MainViewModel)window.DataContext;

        // Point the view model at a private data folder.
        var field = typeof(MainViewModel).GetField("_service", BindingFlags.Instance | BindingFlags.NonPublic)!;
        ((OrganizerService)field.GetValue(vm)!).Dispose();
        field.SetValue(vm, new OrganizerService(data));
        typeof(MainViewModel).GetMethod("RefreshSessions", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(vm, null);

        window.Loaded += async (_, _) =>
        {
            try
            {
                await Run(window, vm, demo);
            }
            catch (Exception e)
            {
                File.WriteAllText(Path.Combine(_out, "error.txt"), e.ToString());
            }
            app.Shutdown();
        };
        app.Run(window);
    }

    private static async Task Run(MainWindow window, MainViewModel vm, string demo)
    {
        await Shot(window, "01_empty");

        vm.FolderPath = demo;
        vm.StatusText = "Folder selected. Click Analyze to preview.";
        await Shot(window, "02_selected");

        await vm.AnalyzeCommand.ExecuteAsync(null);
        await Shot(window, "03_preview");
        File.WriteAllText(Path.Combine(_out, "plan.json"), JsonSerializer.Serialize(
            vm.PreviewItems.Select(p => new { p.Name, p.GoesTo, p.Category, p.Reason, p.SizeText }),
            new JsonSerializerOptions { WriteIndented = true }));
        File.WriteAllText(Path.Combine(_out, "texts.json"), JsonSerializer.Serialize(
            new { vm.ScoreText, vm.ClutterText, vm.SummaryText, vm.StatusText }));

        vm.SearchText = "apollo";
        await Shot(window, "04_search");
        vm.SearchText = "";

        await vm.OrganizeCommand.ExecuteAsync(null);
        await Shot(window, "05_organized");
        File.WriteAllLines(Path.Combine(_out, "tree_after.txt"),
            Directory.EnumerateFileSystemEntries(demo, "*", SearchOption.AllDirectories)
                .Select(p => Path.GetRelativePath(demo, p) + (Directory.Exists(p) ? "\\" : "")).Order());
        File.WriteAllText(Path.Combine(_out, "texts_after.json"), JsonSerializer.Serialize(
            new { vm.ScoreText, vm.ClutterText, vm.SummaryText, vm.StatusText }));

        vm.ToggleHistoryCommand.Execute(null);
        await Shot(window, "06_history");
        vm.ToggleHistoryCommand.Execute(null);

        await vm.UndoLastCommand.ExecuteAsync(null);
        await Shot(window, "07_undone");
        File.WriteAllLines(Path.Combine(_out, "tree_undone.txt"),
            Directory.EnumerateFileSystemEntries(demo, "*", SearchOption.TopDirectoryOnly).Select(p => Path.GetFileName(p)).Order());
        File.WriteAllText(Path.Combine(_out, "texts_undone.json"), JsonSerializer.Serialize(new { vm.StatusText }));
    }

    private static async Task Shot(Window window, string name)
    {
        await Task.Delay(400);
        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);

        var root = (FrameworkElement)VisualTreeHelper.GetChild(window, 0);
        const double scale = 2;
        var bitmap = new RenderTargetBitmap((int)(root.ActualWidth * scale), (int)(root.ActualHeight * scale),
            96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bitmap.Render(root);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (var stream = File.Create(Path.Combine(_out, name + ".png"))) encoder.Save(stream);

        // Where the buttons and rows are, so the video can point at them.
        var boxes = new List<object>();
        Walk(root, element =>
        {
            string? label = element switch
            {
                Button { Content: string text } => "button:" + text,
                DataGridRow { DataContext: PreviewItem item } => "row:" + item.Name,
                DataGrid => "grid",
                _ => null,
            };
            if (label is null || element is not FrameworkElement { IsVisible: true } fe || fe.ActualWidth == 0) return;
            var r = fe.TransformToAncestor(root).TransformBounds(new Rect(0, 0, fe.ActualWidth, fe.ActualHeight));
            boxes.Add(new { label, x = r.X * scale, y = r.Y * scale, w = r.Width * scale, h = r.Height * scale });
        });
        File.WriteAllText(Path.Combine(_out, name + ".json"), JsonSerializer.Serialize(boxes));
    }

    private static void Walk(DependencyObject node, Action<DependencyObject> visit)
    {
        visit(node);
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
            Walk(VisualTreeHelper.GetChild(node, i), visit);
    }

    private static void CreateSampleFolder(string root)
    {
        (string Name, int Kb)[] files =
        [
            ("Apollo Launch plan.docx", 184), ("Apollo_Launch_budget.xlsx", 96), ("Apollo Launch deck v2.pptx", 4300),
            ("Apollo Launch timeline.png", 620), ("Status Report Jan.docx", 58), ("Status Report Feb.docx", 61),
            ("Status Report Mar.docx", 64), ("Vendor Onboarding checklist.xlsx", 44),
            ("Vendor Onboarding guide (1).pdf", 1200), ("Vendor Onboarding contacts.csv", 12),
            ("Invoice_2026_0142.pdf", 210), ("Tax_Return_2025.pdf", 890), ("Screenshot 2026-11-20 101502.png", 340),
            ("Screenshot 2026-11-21 164411.png", 512), ("Resume_final.docx", 72), ("Flight Details Chicago.pdf", 130),
            ("Passwords.txt", 2), ("FTP Script.txt", 3), ("Q3 Metrics_Presentation.pptx", 2800),
            ("setup_x64.exe", 48200), ("Team Offsite photo.jpg", 3900), ("old_backup.zip", 15600),
            ("Meeting Notes 11-18.docx", 39),
        ];
        Directory.CreateDirectory(root);
        var stamp = new DateTime(2026, 11, 20, 9, 0, 0);
        foreach (var (name, kb) in files)
        {
            var path = Path.Combine(root, name);
            using (var stream = File.Create(path)) stream.SetLength(kb * 1024L);
            File.SetLastWriteTime(path, stamp);
        }
        Directory.CreateDirectory(Path.Combine(root, "billing-api", "src"));
        File.WriteAllText(Path.Combine(root, "billing-api", "package.json"), "{ \"name\": \"billing-api\" }");
        File.WriteAllText(Path.Combine(root, "billing-api", "src", "index.js"), "console.log('hello');");
    }
}
