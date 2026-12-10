using AcrLauncher.Content;
using AcrLauncher.Content.Tuner;
using AcrLauncher.Core;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace AcrLauncher.App.Prototype;

/// <summary>
/// The Car Tuner page (ACR Launcher Prototype): the Car Tuner's web page (tuner-web) in the window, its API answered by
/// <see cref="TunerApi"/> over <see cref="TunerService"/>. It reads the cars of the pak mods that are on, as the mods
/// and their launcher fixes ship them, and the stock cars from the game's paks (with this build's mappings); a tune is
/// installed as the car's own tune pak in ~mods\AcrLauncher Tunes.
/// </summary>
public sealed class TunerPage
{
    readonly Func<GameInstall?> _game;
    readonly Func<IReadOnlyList<PakMod>> _mods;
    readonly LauncherSettings _settings;
    readonly ContentViewModel _content;
    SetupLabels? _labels;
    TunerService? _service;
    string _serviceKey = "";
    string _modsKey = "";
    readonly TunerApi _api;
    WebPageHost? _host;
    public Control View { get; }

    public TunerPage(Func<GameInstall?> game, Func<IReadOnlyList<PakMod>> mods, LauncherSettings settings, ContentViewModel content)
    {
        _game = game; _mods = mods; _settings = settings; _content = content;
        content.SetupLabelsLoaded += l => _labels = l;
        var web = Path.Combine(AppContext.BaseDirectory, "tuner-web");
        _api = new TunerApi(Service, CarImage, Path.Combine(web, "descriptions.json"), NotReady);
        var msg = new TextBlock { Margin = new(24), TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Gray, IsVisible = false };
        _host = new WebPageHost
        {
            Host = "cartuner.acrlauncher", Folder = web,
            Answer = (m, p, q, b) => { var r = _api.Handle(m, p, q, b); return (r.Status, r.ContentType, r.Body); },
        };
        _host.Failed += e => { msg.Text = e; msg.IsVisible = true; };
        View = new Grid { Margin = new(24, 0, 24, 22), Children = { _host, msg } };
    }

    /// <summary>The page is shown: when the mods that are on changed, the cars are read again.</summary>
    public void Shown()
    {
        var key = string.Join("|", _mods().Where(m => m.Enabled).Select(m => m.Name).Order(StringComparer.OrdinalIgnoreCase));
        if (key == _modsKey) return;
        var first = _modsKey.Length == 0;
        _modsKey = key;
        _service?.Reset();
        if (!first) _host?.Reload();
    }

    string? NotReady()
    {
        var g = _game();
        if (g == null) return L.T("Game not found.");
        if (ContentReader.ResolveUsmap(_settings.Usmap, g.BuildId) == null)
            return L.T("The Car Tuner reads the game's cars with this game build's mappings: make them first (Settings, Game content).");
        if (TableMerge.FindRetoc() == null) return L.T("tools\\retoc\\retoc.exe is missing next to the launcher.");
        return null;
    }

    TunerService? Service()
    {
        var g = _game();
        if (g == null) return null;
        var usmap = ContentReader.ResolveUsmap(_settings.Usmap, g.BuildId);
        var retoc = TableMerge.FindRetoc();
        if (usmap == null || retoc == null) return null;
        var key = $"{g.Root}|{g.BuildId}|{usmap}";
        lock (this)
        {
            if (_service == null || key != _serviceKey)
            {
                _service = new TunerService(new TunerSource(g, usmap, retoc), _mods, () => _labels);
                _serviceKey = key;
            }
            return _service;
        }
    }

    /// <summary>The car's picture on the car select screen, as the launcher shows it (PNG from its content cache).</summary>
    string? CarImage(string kind, string id)
    {
        var card = _content.AllCars.FirstOrDefault(c => c.Row.Equals(id, StringComparison.OrdinalIgnoreCase) && (kind == "stock") == (c.Source.ModId == null))
                   ?? _content.AllCars.FirstOrDefault(c => c.Row.Equals(id, StringComparison.OrdinalIgnoreCase));
        return card?.Image is { } img ? _content.PngOf(img) : null;
    }
}
