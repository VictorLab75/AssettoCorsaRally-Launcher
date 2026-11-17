using Avalonia.Controls;
using Avalonia.Interactivity;

namespace AcrLauncher.App;

public partial class MainWindow : Window
{
    public MainWindow() => InitializeComponent();

    /// <summary>Opens on a page ("--tab home|cars|stages|content|mods|ue4ss|settings"), e.g. for checks and screenshots.</summary>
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
    void OnOpenMods(object? s, RoutedEventArgs e) => Vm.OpenModsFolder();
    void OnReloadContent(object? s, RoutedEventArgs e) => _ = Vm.Content.LoadAsync();
    void OnSaveContentSetup(object? s, RoutedEventArgs e) => Vm.Content.SaveSetup();
    void OnFindContentTools(object? s, RoutedEventArgs e) => Vm.Content.FindAgain();
}
