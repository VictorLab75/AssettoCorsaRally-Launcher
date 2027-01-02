using Avalonia.Interactivity;

namespace AcrLauncher.App;

public partial class LibraryPage : Page
{
    public LibraryPage() => InitializeComponent();

    void OnReloadContent(object? s, RoutedEventArgs e) => _ = Vm.Content.LoadAsync();
}
