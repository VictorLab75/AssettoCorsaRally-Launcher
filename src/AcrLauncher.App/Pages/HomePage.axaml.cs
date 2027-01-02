using Avalonia.Controls;
using Avalonia.Interactivity;

namespace AcrLauncher.App;

public partial class HomePage : Page
{
    public HomePage() => InitializeComponent();

    void OnHomeTile(object? s, RoutedEventArgs e) { if (s is Control { Tag: string what }) Vm.Home.Open(what); }
    void OnRefresh(object? s, RoutedEventArgs e) => Vm.Refresh();
    void OnLaunch(object? s, RoutedEventArgs e) => Vm.Launch();
    void OnQuickLaunch(object? s, RoutedEventArgs e) => Vm.QuickStart();
}
