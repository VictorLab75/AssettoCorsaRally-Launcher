using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace AcrLauncher.App;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            string? game = null;
            var a = desktop.Args ?? [];
            var i = Array.IndexOf(a, "--game");
            if (i >= 0 && i + 1 < a.Length) game = a[i + 1];
            var window = new MainWindow { DataContext = new MainViewModel(game) };
            var t = Array.IndexOf(a, "--tab");
            if (t >= 0 && t + 1 < a.Length) window.SelectTab(a[t + 1]);
            desktop.MainWindow = window;
        }
        base.OnFrameworkInitializationCompleted();
    }
}
