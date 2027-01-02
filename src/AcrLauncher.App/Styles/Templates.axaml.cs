using Avalonia.Controls;
using Avalonia.Interactivity;

namespace AcrLauncher.App;

/// <summary>The templates several pages share; their clicks go to the window.</summary>
public partial class Templates : ResourceDictionary
{
    public Templates() => Avalonia.Markup.Xaml.AvaloniaXamlLoader.Load(this);

    void OnFlyoutOpened(object? s, EventArgs e) => MainWindow.Current.OnFlyoutOpened(s, e);
    void OnFlyoutChoice(object? s, RoutedEventArgs e) => MainWindow.Current.OnFlyoutChoice(s, e);
    void OnLiveryMenu(object? s, RoutedEventArgs e) => MainWindow.Current.OnLiveryMenu(s, e);
    void OnLiveryPictures(object? s, RoutedEventArgs e) => MainWindow.Current.OnLiveryPictures(s, e);
}
