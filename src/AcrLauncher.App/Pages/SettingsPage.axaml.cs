using Avalonia.Interactivity;

namespace AcrLauncher.App;

public partial class SettingsPage : Page
{
    public SettingsPage() => InitializeComponent();

    async void OnChooseGame(object? s, RoutedEventArgs e)
    {
        var dirs = await Avalonia.Controls.TopLevel.GetTopLevel(this)!.StorageProvider.OpenFolderPickerAsync(
            new Avalonia.Platform.Storage.FolderPickerOpenOptions { Title = AcrLauncher.Core.L.T("Choose the game folder…"), AllowMultiple = false });
        if (dirs.Count > 0 && Avalonia.Platform.Storage.StorageProviderExtensions.TryGetLocalPath(dirs[0]) is { } dir) Vm.ChooseGame(dir);
    }

    void OnRestart(object? s, RoutedEventArgs e) => Vm.RestartLauncher();
    void OnSaveContentSetup(object? s, RoutedEventArgs e) => Vm.Content.SaveSetup();
    void OnFindContentTools(object? s, RoutedEventArgs e) => Vm.Content.FindAgain();
}
