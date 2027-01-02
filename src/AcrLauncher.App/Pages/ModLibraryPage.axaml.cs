using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace AcrLauncher.App;

public partial class ModLibraryPage : Page
{
    public ModLibraryPage() => InitializeComponent();

    /// <summary>A mod from its own site, step 2: the file the player downloaded there.</summary>
    async void OnCatalogPick(object? s, RoutedEventArgs e)
    {
        if ((s as Control)?.DataContext is not CatalogRow row) return;
        var files = await TopLevel.GetTopLevel(this)!.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = row.Name, AllowMultiple = false, FileTypeFilter = [ModsPage.ModArchives],
        });
        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path) await row.InstallFileAsync(path);
    }
}
