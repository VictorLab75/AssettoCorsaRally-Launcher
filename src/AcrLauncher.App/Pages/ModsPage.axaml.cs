using AcrLauncher.Core;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace AcrLauncher.App;

public partial class ModsPage : Page
{
    public ModsPage() => InitializeComponent();

    internal static readonly FilePickerFileType ModArchives = new(L.T("Mod archives"))
        { Patterns = AcrLauncher.Core.ModInstaller.ArchiveExtensions.Select(x => "*" + x).Concat(["*.pak", "*.utoc"]).ToList() };

    async void OnInstallPick(object? s, RoutedEventArgs e)
    {
        var files = await TopLevel.GetTopLevel(this)!.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = L.T("Install mods"), AllowMultiple = true, FileTypeFilter = [ModArchives],
        });
        var paths = files.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
        if (paths.Count > 0) await Vm.Install.OpenAsync(paths);
    }
}
