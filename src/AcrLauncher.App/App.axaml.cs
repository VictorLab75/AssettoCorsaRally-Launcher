using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace AcrLauncher.App;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        if (GameFont.On) GameFont.Apply(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            AcrLauncher.Core.StartupLog.Mark("Avalonia ready");
            string? game = null;
            var a = desktop.Args ?? [];
            var lang = Array.IndexOf(a, "--lang");
            AcrLauncher.Core.L.Set(lang >= 0 && lang + 1 < a.Length ? a[lang + 1] : AcrLauncher.Core.LauncherSettings.Load().Language);
            var i = Array.IndexOf(a, "--game");
            if (i >= 0 && i + 1 < a.Length) game = a[i + 1];
            // a failing command (file in use, odd data) must not close the launcher: say it and keep going
            MainViewModel? vm = null;
            Avalonia.Threading.Dispatcher.UIThread.UnhandledException += (_, e) =>
            {
                e.Handled = true;
                LogError(e.Exception);
                try { if (vm != null) vm.Status = AcrLauncher.Core.L.F("Error: {0}", e.Exception.Message); } catch { }
            };
            TaskScheduler.UnobservedTaskException += (_, e) => LogError(e.Exception); // background work nobody waits for
            var crashed = AcrLauncher.Core.CrashWatch.Start();
            if (crashed) AcrLauncher.Core.ActionLog.LastOneCrashed();
            ModFixesViewModel.ClosedIn = AcrLauncher.Core.ModCheckGuard.AtStart(crashed);
            vm = AcrLauncher.Core.StartupLog.Time("main view model", () => new MainViewModel(game, crashed));
            var window = AcrLauncher.Core.StartupLog.Time("window built", () => new MainWindow { DataContext = vm });
            window.Opened += (_, _) =>
            {
                AcrLauncher.Core.StartupLog.Mark("window shown");
                ActionWatch.Start();
                // the launcher started a second time: this one comes to the front instead
                if (Program.Instance is { } one) one.Show = () => Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(window.ComeForward).GetTask();
            };
            var t = Array.IndexOf(a, "--tab");
            if (t >= 0 && t + 1 < a.Length) window.SelectTab(a[t + 1]);
            var st = Array.IndexOf(a, "--stage"); // Pacenotes: open this stage once stages are loaded
            if (st >= 0 && st + 1 < a.Length && window.DataContext is MainViewModel mvm) mvm.Pacenotes.OpenWhenLoaded = a[st + 1];
            desktop.Exit += (_, _) => { AcrLauncher.Core.CrashWatch.End(); AcrLauncher.Core.ActionLog.End(); };
            desktop.MainWindow = window;
        }
        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>%LOCALAPPDATA%\AcrLauncher\errors.log: what the launcher caught instead of closing.</summary>
    internal static void LogError(Exception ex)
    {
        AcrLauncher.Core.ActionLog.Add($"error: {ex.GetType().Name}: {ex.Message}");
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AcrLauncher");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, "errors.log");
            if (File.Exists(path) && new FileInfo(path).Length > 1_000_000) File.Delete(path);
            File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {ex}{Environment.NewLine}{Environment.NewLine}");
        }
        catch { }
    }
}
