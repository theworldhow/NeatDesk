using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using NeatDesk.Mac.ViewModels;

namespace NeatDesk.Mac;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;

    public MainWindow()
    {
        InitializeComponent();
        _viewModel = new MainViewModel(PickFolderAsync);
        DataContext = _viewModel;
        Closed += (_, _) => _viewModel.Dispose();

        // Drop a folder from Finder onto the window to select it.
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, (_, e) =>
            e.DragEffects = e.Data.Contains(DataFormats.Files) ? DragDropEffects.Link : DragDropEffects.None);
        AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            var folder = e.Data.GetFiles()?.OfType<IStorageFolder>().FirstOrDefault();
            if (folder is not null) _viewModel.UseFolder(folder.TryGetLocalPath());
        });

        // "open -a NeatDesk --args <folder>" starts with that folder selected.
        var arg = Environment.GetCommandLineArgs().Skip(1).FirstOrDefault(Directory.Exists);
        if (arg is not null) _viewModel.UseFolder(arg);
    }

    public void ShowAbout() => _viewModel.IsAboutOpen = true;

    private async Task<string?> PickFolderAsync()
    {
        var start = await StorageProvider.TryGetFolderFromPathAsync(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"));
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Select a folder to organize",
            AllowMultiple = false,
            SuggestedStartLocation = start,
        });
        return folders.Count == 0 ? null : folders[0].TryGetLocalPath();
    }
}
