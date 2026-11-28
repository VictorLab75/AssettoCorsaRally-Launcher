namespace AcrLauncher.Core;

/// <summary>
/// The launcher's language. The launcher's own text is written in English and looked up here by that English text
/// (<see cref="T"/>, <see cref="F"/>; the window uses <c>{vm:T '…'}</c>). The game's own text (option names, cars,
/// locations, liveries…) isn't in these tables: the content reader takes it from the game's own translation
/// (Localization/Game/&lt;code&gt;/Game.locres) for <see cref="Language"/>. Set once at start; switching needs a restart.
/// </summary>
public static class L
{
    /// <summary>Languages offered in the settings: code (the game's Localization folder name) and native name.</summary>
    public static readonly IReadOnlyList<(string Code, string Name)> Languages = [("en", "English"), ("fr", "Français")];

    public static string Language { get; private set; } = "en";
    static IReadOnlyDictionary<string, string>? _table;

    /// <summary>Unknown or missing codes fall back to English.</summary>
    public static void Set(string? code)
    {
        Language = code is { } c && Languages.Any(l => l.Code == c) ? c : "en";
        _table = Language switch { "fr" => Strings.French, _ => null };
    }

    /// <summary>The text in the launcher's language (the English text when it has no translation).</summary>
    public static string T(string english) =>
        _table != null && _table.TryGetValue(english, out var s) ? s : english;

    /// <summary>A shorter form where space is tight (the key "&lt;English&gt; (short)"), else <see cref="T"/>.</summary>
    public static string Short(string english) =>
        _table != null && _table.TryGetValue(english + " (short)", out var s) ? s : T(english);

    /// <summary><see cref="string.Format(string, object?[])"/> on the translated format ({0}, {1}… stay in place).</summary>
    public static string F(string englishFormat, params object?[] args) => string.Format(T(englishFormat), args);

    /// <summary>"1 car" / "3 cars": the singular or plural form, then formatted.</summary>
    public static string N(long count, string one, string many) => F(count == 1 ? one : many, count);
}
