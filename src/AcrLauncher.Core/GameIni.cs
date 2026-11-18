namespace AcrLauncher.Core;

/// <summary>
/// Minimal Unreal ini editor that keeps every line it does not touch (comments, ;METADATA, other sections).
/// Used for the game's own GameUserSettings.ini; only written while the game is closed (it rewrites the file
/// when it exits).
/// </summary>
public sealed class GameIni
{
    readonly List<string> _lines;
    public string Path { get; }

    GameIni(string path, List<string> lines) { Path = path; _lines = lines; }

    public static string UserSettingsPath => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "acr", "Saved", "Config", "Windows", "GameUserSettings.ini");

    public static GameIni Load(string path) =>
        new(path, File.Exists(path) ? File.ReadAllLines(path).ToList() : []);

    public static GameIni Parse(string text, string path = "") =>
        new(path, text.Replace("\r\n", "\n").Split('\n').ToList());

    public override string ToString() => string.Join(Environment.NewLine, _lines);

    (int start, int end) Section(string section)
    {
        var head = "[" + section + "]";
        var start = _lines.FindIndex(l => l.Trim().Equals(head, StringComparison.OrdinalIgnoreCase));
        if (start < 0) return (-1, -1);
        var end = start + 1;
        while (end < _lines.Count && !_lines[end].TrimStart().StartsWith('[')) end++;
        return (start, end);
    }

    public string? Get(string section, string key)
    {
        var (s, e) = Section(section);
        for (var i = s + 1; s >= 0 && i < e; i++)
        {
            var l = _lines[i];
            var eq = l.IndexOf('=');
            if (eq > 0 && l[..eq].Trim().Equals(key, StringComparison.OrdinalIgnoreCase)) return l[(eq + 1)..].Trim();
        }
        return null;
    }

    public void Set(string section, string key, string value)
    {
        var (s, e) = Section(section);
        if (s < 0)
        {
            if (_lines.Count > 0 && _lines[^1].Trim().Length > 0) _lines.Add("");
            _lines.Add("[" + section + "]");
            _lines.Add($"{key}={value}");
            return;
        }
        for (var i = s + 1; i < e; i++)
        {
            var l = _lines[i];
            var eq = l.IndexOf('=');
            if (eq > 0 && l[..eq].Trim().Equals(key, StringComparison.OrdinalIgnoreCase)) { _lines[i] = $"{key}={value}"; return; }
        }
        // after the section's last setting, before its trailing blank lines
        var at = e;
        while (at > s + 1 && _lines[at - 1].Trim().Length == 0) at--;
        _lines.Insert(at, $"{key}={value}");
    }

    /// <summary>Writes atomically; the first save keeps the original next to it as .launcher.bak.</summary>
    public void Save()
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        var bak = Path + ".launcher.bak";
        if (File.Exists(Path) && !File.Exists(bak)) File.Copy(Path, bak);
        var tmp = Path + ".tmp";
        File.WriteAllText(tmp, ToString() + Environment.NewLine);
        File.Move(tmp, Path, overwrite: true);
    }
}
