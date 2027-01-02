using Avalonia;

namespace AcrLauncher.App;

static class Program
{
    /// <summary>This launcher's claim to be the only one open.</summary>
    internal static AcrLauncher.Core.SingleInstance? Instance { get; private set; }

    [STAThread]
    public static void Main(string[] args)
    {
        // the setup's UE4SS check: no window, the answer in a file (a WinExe has no console to write to)
        if (Array.IndexOf(args, "--ensure-ue4ss") is var e and >= 0)
        {
            Environment.ExitCode = EnsureUe4ss(e + 1 < args.Length ? args[e + 1] : null,
                Array.IndexOf(args, "--game") is var gi and >= 0 && gi + 1 < args.Length ? args[gi + 1] : null);
            return;
        }
        if (AcrLauncher.Content.OodleProbe.Answer(args)) return; // a trial of an Oodle runtime: no window
        var claim = true;
#if DEBUG
        claim = !args.Contains("--another"); // a second one on purpose, for checks
#endif
        if (claim && (Instance = AcrLauncher.Core.SingleInstance.Claim()) == null) return; // one is open: it came to the front
        AcrLauncher.Content.OodleProbe.Exe = Environment.ProcessPath;
        AcrLauncher.Content.ToolsLocator.Refused += m => App.LogError(new InvalidOperationException(m));
        AcrLauncher.Core.ActionLog.Start();
        AcrLauncher.Core.StartupLog.Mark("Main");
        // what closes the launcher all the same leaves a trace
        AppDomain.CurrentDomain.UnhandledException += (_, e) => { if (e.ExceptionObject is Exception ex) App.LogError(ex); };
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        Instance?.Dispose();
    }

    /// <summary>Installs UE4SS into the game when it has none (<see cref="AcrLauncher.Core.Ue4ssRuntime"/>). Exit code:
    /// 0 installed, 1 already there, 3 game not found, 2 failed; the message goes in <paramref name="resultFile"/>.</summary>
    static int EnsureUe4ss(string? resultFile, string? gameArg)
    {
        int code; string msg;
        try
        {
            AcrLauncher.Core.GameLocator.Chosen = AcrLauncher.Core.LauncherSettings.Load().GameDir;
            if (AcrLauncher.Core.GameLocator.Find(gameArg) is not { } g) { code = 3; msg = "Assetto Corsa Rally wasn't found."; }
            else if (AcrLauncher.Core.Ue4ssRuntime.Present(g)) { code = 1; msg = "UE4SS is already in the game: left as it is."; }
            else { AcrLauncher.Core.Ue4ssRuntime.Ensure(g); code = 0; msg = $"UE4SS {AcrLauncher.Core.Ue4ssRuntime.Version} installed in the game ({g.Win64Dir})."; }
        }
        catch (Exception ex) { App.LogError(ex); code = 2; msg = ex.Message; }
        if (resultFile != null) try { File.WriteAllText(resultFile, msg); } catch { }
        return code;
    }

    public static AppBuilder BuildAvaloniaApp()
    {
        var b = AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont().LogToTrace();
        return GameFont.On ? b.With(GameFont.Options) : b;
    }
}
