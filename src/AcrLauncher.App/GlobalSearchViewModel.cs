using System.Collections.ObjectModel;
using System.Windows.Input;
using AcrLauncher.Core;
using Avalonia.Media;

namespace AcrLauncher.App;

/// <summary>A heading in the global search's list ("CARS").</summary>
public sealed record SearchHeader(string Title, string Count);

/// <summary>One thing the global search found.</summary>
/// <param name="more">What else it is found by (its brand, stage, folder…).</param>
/// <param name="does">What a click does ("Put on Home").</param>
public sealed class SearchHit(string title, string detail, string more, string does, Action open) : Observable
{
    public string Title => title;
    public string Detail => detail;
    public string More => more;
    public string Does => does;
    public bool HasDetail => detail != "";
    /// <summary>A car's or stage's card: its picture is shown.</summary>
    public ContentCard? Card { get; init; }
    public bool HasCard => Card != null;
    public bool NoCard => Card == null;
    public Geometry? Icon { get; internal set; }
    public bool IsSelected { get; set { field = value; Raise(); } }
    internal Action Run => open;
    public ICommand? Open { get; internal set; }
}

/// <summary>One kind of thing searched: cars, stages, liveries, events, setups, mods, pages and settings.</summary>
public sealed record SearchSource(string Title, string IconKey, Func<IEnumerable<SearchHit>> All);

/// <summary>The search bar in the title bar: looks through everything the launcher shows, and opens what is picked.</summary>
public sealed class GlobalSearchViewModel(IReadOnlyList<SearchSource> sources) : Observable
{
    const int PerKind = 6;

    /// <summary>Set by the window: its icons by name.</summary>
    public Func<string, Geometry?>? IconOf { get; set; }

    public string Query { get; set { field = value ?? ""; Raise(); Fill(); } } = "";
    /// <summary>Headings (<see cref="SearchHeader"/>) and finds (<see cref="SearchHit"/>).</summary>
    public ObservableCollection<object> Rows { get; } = [];
    /// <summary>The bar has been clicked into: the list shows under it.</summary>
    public bool Active { get; set { field = value; Raise(); Raise(nameof(IsOpen)); } }
    public bool IsOpen => Active && Query.Trim() != "";
    public bool NothingFound => Query.Trim() != "" && Rows.Count == 0;

    SearchHit? _selected;
    void Select(SearchHit? hit)
    {
        if (_selected != null) _selected.IsSelected = false;
        _selected = hit;
        if (hit != null) hit.IsSelected = true;
    }

    void Fill()
    {
        Rows.Clear();
        Select(null);
        if (Query.Trim() != "")
        {
            // the kind with the best match first
            var found = sources.Select(s => (Source: s, Hits: s.All()
                    .Select(h => (Hit: h, Rank: TextSearch.Rank(h.Title, h.Detail + " " + h.More, Query))).Where(x => x.Rank != null)
                    .OrderBy(x => x.Rank).ThenBy(x => x.Hit.Title, StringComparer.CurrentCultureIgnoreCase).ToList()))
                .Where(g => g.Hits.Count > 0).OrderBy(g => g.Hits[0].Rank).ToList();
            foreach (var (source, hits) in found)
            {
                Rows.Add(new SearchHeader(source.Title, hits.Count > PerKind ? L.F("{0} of {1}", PerKind, hits.Count) : ""));
                foreach (var (hit, _) in hits.Take(PerKind))
                {
                    hit.Icon = IconOf?.Invoke(source.IconKey);
                    hit.Open = new Command(() => Go(hit));
                    Rows.Add(hit);
                }
            }
            Select(Rows.OfType<SearchHit>().FirstOrDefault());
        }
        Raise(nameof(IsOpen)); Raise(nameof(NothingFound));
    }

    /// <summary>Raised when the bar is done with (something was opened, or Esc): the window takes the cursor out of it.</summary>
    public event Action? Closed;

    void Go(SearchHit hit)
    {
        Close();
        hit.Run();
    }

    public void Close() { Query = ""; Active = false; Closed?.Invoke(); }

    /// <summary>The arrow keys: the next or previous find. Returns it, for the window to scroll to.</summary>
    public SearchHit? Step(int by)
    {
        var hits = Rows.OfType<SearchHit>().ToList();
        if (hits.Count == 0) return null;
        Select(hits[((_selected == null ? -1 : hits.IndexOf(_selected)) + by + hits.Count) % hits.Count]);
        return _selected;
    }

    public void OpenSelected() { if (_selected is { } hit) Go(hit); }
}
