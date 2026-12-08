using AcrLauncher.Core;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace AcrTableMerger.App;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var a = desktop.Args ?? [];
            string? Arg(string name) { var i = Array.IndexOf(a, name); return i >= 0 && i + 1 < a.Length ? a[i + 1] : null; }
            L.Set(Arg("--lang") ?? LauncherSettings.Load().Language, L.MergerLanguages); // the launcher's language setting
            var vm = new MainViewModel(Arg("--game"));
            // a failing command (file in use, odd data) must not close the tool: say it and keep going
            Avalonia.Threading.Dispatcher.UIThread.UnhandledException += (_, e) =>
            {
                e.Handled = true;
                LogError(e.Exception);
                try { vm.Status = L.F("Error: {0}", e.Exception.Message); } catch { }
            };
            desktop.MainWindow = new MainWindow { DataContext = vm };
        }
        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>%LOCALAPPDATA%\AcrLauncher\tablemerger-errors.log: what the tool caught instead of closing.</summary>
    static void LogError(Exception ex)
    {
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AcrLauncher");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, "tablemerger-errors.log");
            if (File.Exists(path) && new FileInfo(path).Length > 1_000_000) File.Delete(path);
            File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {ex}{Environment.NewLine}{Environment.NewLine}");
        }
        catch { }
    }
}
