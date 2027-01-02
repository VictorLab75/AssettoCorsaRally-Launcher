using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using AcrLauncher.Core;

namespace AcrLauncher.App;

/// <summary>
/// The launcher in the game's menu font (Rajdhani, Assets/Fonts), a Settings switch read once at start. Rajdhani draws
/// smaller than Inter at the same size, so sizes up to <see cref="Largest"/> are raised by <see cref="Factor"/>;
/// titles and big numbers stay. Letters it lacks (Cyrillic, Chinese, Japanese) come from Inter or Windows.
/// </summary>
static class GameFont
{
    const string Family = "avares://AcrLauncher/Assets/Fonts#Rajdhani";
    const double Largest = 15;
    /// <summary>Not a round 1.15: a raised size is then never a size the pages write (multiples of a half), so
    /// <see cref="Size"/> can tell it from one still to raise when a template hands it on to an inner control.</summary>
    const double Factor = 1.1501;

    /// <summary>On in this run: "--font game" / "--font default" for one start, else the setting.</summary>
    public static bool On { get; } = Read();

    static bool Read()
    {
        var a = Environment.GetCommandLineArgs();
        var i = Array.IndexOf(a, "--font");
        if (i >= 0 && i + 1 < a.Length) return a[i + 1] == "game";
        try { return LauncherSettings.Load().GameFont; } catch { return false; }
    }

    /// <summary>For text drawn without a control (stage map, plates).</summary>
    public static FontManagerOptions Options => new()
    {
        DefaultFamilyName = Family,
        FontFallbacks = [new FontFallback { FontFamily = new FontFamily("fonts:Inter#Inter") }],
    };

    public static double Size(double size) =>
        On && size <= Largest && Math.Abs(size * 2 - Math.Round(size * 2)) < 1e-6 ? size * Factor : size;

    public static void Apply(Application app)
    {
        app.Resources["ContentControlThemeFontFamily"] = new FontFamily(Family);
        TextBlock.FontSizeProperty.OverrideMetadata<TextBlock>(new StyledPropertyMetadata<double>(12, coerce: (_, v) => Size(v)));
        TemplatedControl.FontSizeProperty.OverrideMetadata<TemplatedControl>(new StyledPropertyMetadata<double>(12, coerce: (_, v) => Size(v)));
    }
}
