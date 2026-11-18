using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace AcrLauncher.App;

public partial class MainWindow : Window
{
    public MainWindow() => InitializeComponent();

    /// <summary>Opens on a page ("--tab home|events|setups|cars|stages|content|mods|ue4ss|settings"), e.g. for checks and screenshots.</summary>
    public void SelectTab(string name) => Vm.Go(name.ToLowerInvariant() switch
    {
        "content" or "library" => "cars",
        "pak" or "pakmods" => "mods",
        var n => n,
    });

    MainViewModel Vm => (MainViewModel)DataContext!;
    void OnNav(object? s, RoutedEventArgs e) { if (s is Control { Tag: string page }) Vm.Go(page); }
    void OnRefresh(object? s, RoutedEventArgs e) => Vm.Refresh();
    void OnLaunch(object? s, RoutedEventArgs e) => Vm.Launch();
    void OnQuickLaunch(object? s, RoutedEventArgs e) => Vm.QuickStart();
    void OnOpenMods(object? s, RoutedEventArgs e) => Vm.OpenModsFolder();
    void OnReloadContent(object? s, RoutedEventArgs e) => _ = Vm.Content.LoadAsync();
    void OnSaveContentSetup(object? s, RoutedEventArgs e) => Vm.Content.SaveSetup();
    void OnFindContentTools(object? s, RoutedEventArgs e) => Vm.Content.FindAgain();

    /// <summary>A setup slider moved. Only moves the user makes count (pointer or keyboard on it): the slider also
    /// changes its value by itself while its bounds are being bound, and that must never edit a setup.</summary>
    void OnSetupSlider(object? s, Avalonia.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (s is Slider { DataContext: SetupRow row } sl && (sl.IsPointerOver || sl.IsKeyboardFocusWithin || sl.Classes.Contains(":pressed")))
            row.Slide(e.NewValue);
    }

    static readonly FilePickerFileType SetupFiles = new("ACR setups") { Patterns = ["*" + AcrLauncher.Core.CarSetupFile.ShareExtension] };

    async void OnExportSetup(object? s, RoutedEventArgs e)
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export setup", SuggestedFileName = Vm.Setups.ExportFileName,
            DefaultExtension = AcrLauncher.Core.CarSetupFile.ShareExtension, FileTypeChoices = [SetupFiles],
        });
        if (file?.TryGetLocalPath() is { } path) Vm.Setups.Export(path);
    }

    async void OnImportSetups(object? s, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Import setups", AllowMultiple = true, FileTypeFilter = [SetupFiles],
        });
        Vm.Setups.Import(files.Select(f => f.TryGetLocalPath()).OfType<string>().ToList());
    }
}
