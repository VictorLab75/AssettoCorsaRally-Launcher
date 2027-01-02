using AcrLauncher.Core;
using Avalonia.Media.Imaging;

namespace AcrLauncher.App;

/// <summary>The icon.png of a livery that was just downloaded: the game's shine goes on when its maker left it out.</summary>
static class LiveryIconFile
{
    /// <summary>An icon that isn't 48 × 48 or can't be read stays as it came: the livery works all the same.</summary>
    public static void Shine(string livery)
    {
        try
        {
            // as it is spelled: Linux tells icon.PNG from icon.png
            if (Directory.EnumerateFiles(livery).FirstOrDefault(f => Path.GetFileName(f).Equals("icon.png", StringComparison.OrdinalIgnoreCase)) is not { } file) return;
            Pixels p;
            using (var icon = new Bitmap(file)) p = Pixels.Of(icon);
            if (p.W != LiveryShine.Size || p.H != LiveryShine.Size || !LiveryShine.Add(p.Data)) return;
            var fresh = file + ".acrl-new";
            using (var done = p.ToBitmap()) done.Save(fresh);
            File.Move(fresh, file, true);
        }
        catch (Exception ex) { ActionLog.Add($"the shine of {livery}'s icon: {ex.Message}"); }
    }
}
