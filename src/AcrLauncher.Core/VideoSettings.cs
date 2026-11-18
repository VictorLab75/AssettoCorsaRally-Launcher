using System.Globalization;

namespace AcrLauncher.Core;

/// <summary>"6:33.000" style times (minutes, seconds, milliseconds), as the game shows them.</summary>
public static class RaceTime
{
    public static string Format(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Round(seconds, 3));
        return $"{(int)t.TotalMinutes:00}:{t.Seconds:00}.{t.Milliseconds:000}";
    }
}

/// <summary>
/// The display keys of the game's GameUserSettings.ini ([/Script/dmengine.DMGameUserSettings]). Quality levels are
/// left alone: the game keeps its own copy of those in the save and rewrites them.
/// </summary>
public sealed class VideoSettings
{
    public const string Section = "/Script/dmengine.DMGameUserSettings";
    /// <summary>EWindowMode: 0 fullscreen, 1 windowed fullscreen (borderless), 2 windowed.</summary>
    public static readonly string[] ModeNames = ["Fullscreen", "Borderless window", "Windowed"];

    public int Width { get; set; } = 1920;
    public int Height { get; set; } = 1080;
    public int WindowMode { get; set; } = 1;
    public bool VSync { get; set; }
    public bool Hdr { get; set; }
    /// <summary>0 = no limit.</summary>
    public double FrameRateLimit { get; set; }

    public VideoSettings() { }

    public VideoSettings(GameIni ini)
    {
        int I(string k, int d) => int.TryParse(ini.Get(Section, k), out var v) ? v : d;
        bool B(string k) => ini.Get(Section, k)?.Equals("True", StringComparison.OrdinalIgnoreCase) == true;
        Width = I("ResolutionSizeX", Width);
        Height = I("ResolutionSizeY", Height);
        WindowMode = Math.Clamp(I("FullscreenMode", WindowMode), 0, 2);
        VSync = B("bUseVSync");
        Hdr = B("bUseHDRDisplayOutput");
        FrameRateLimit = double.TryParse(ini.Get(Section, "FrameRateLimit"), NumberStyles.Float, CultureInfo.InvariantCulture, out var f) ? f : 0;
    }

    public void Apply(GameIni ini)
    {
        string B(bool b) => b ? "True" : "False";
        foreach (var k in new[] { "ResolutionSizeX", "LastUserConfirmedResolutionSizeX", "DesiredScreenWidth", "LastUserConfirmedDesiredScreenWidth" })
            ini.Set(Section, k, Width.ToString(CultureInfo.InvariantCulture));
        foreach (var k in new[] { "ResolutionSizeY", "LastUserConfirmedResolutionSizeY", "DesiredScreenHeight", "LastUserConfirmedDesiredScreenHeight" })
            ini.Set(Section, k, Height.ToString(CultureInfo.InvariantCulture));
        foreach (var k in new[] { "FullscreenMode", "LastConfirmedFullscreenMode", "PreferredFullscreenMode" })
            ini.Set(Section, k, WindowMode.ToString(CultureInfo.InvariantCulture));
        ini.Set(Section, "bUseVSync", B(VSync));
        ini.Set(Section, "bUseHDRDisplayOutput", B(Hdr));
        ini.Set(Section, "FrameRateLimit", FrameRateLimit.ToString("0.000000", CultureInfo.InvariantCulture));
    }
}
