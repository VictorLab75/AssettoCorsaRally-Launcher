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
