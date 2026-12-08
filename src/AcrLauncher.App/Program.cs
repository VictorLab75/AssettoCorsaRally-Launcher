using Avalonia;

namespace AcrLauncher.App;

static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        AcrLauncher.Core.StartupLog.Mark("Main");
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont().LogToTrace();
}
