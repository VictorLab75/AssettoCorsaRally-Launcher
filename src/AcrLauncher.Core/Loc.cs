namespace AcrLauncher.Core;

/// <summary>
/// The launcher's language. The launcher's own text is written in English and looked up here by that English text
/// (<see cref="T"/>, <see cref="F"/>; the window uses <c>{vm:T '…'}</c>). The game's own text (option names, cars,
/// locations, liveries…) isn't in these tables: the content reader takes it from the game's own translation
/// (Localization/Game/&lt;code&gt;/Game.locres) for <see cref="Language"/>. Set once at start; switching needs a restart.
/// </summary>
public static class L
{
    /// <summary>Languages the launcher (and ACR Table Merger) offers in its settings: code and native name. For the
    /// game's own languages the code is its Localization folder name (<see cref="GameLanguages"/>).</summary>
    public static readonly IReadOnlyList<(string Code, string Name)> Languages =
    [
        ("en", "English"), ("fr", "Français"), ("de", "Deutsch"), ("es", "Español"), ("it", "Italiano"),
        ("pl", "Polski"), ("pt-BR", "Português (Brasil)"), ("ru", "Русский"), ("ja", "日本語"), ("zh-Hans", "简体中文"),
    ];

    /// <summary>Kept for ACR Table Merger: the same languages as the launcher's now.</summary>
    public static IReadOnlyList<(string Code, string Name)> MergerLanguages => Languages;

    /// <summary>The languages the game itself is translated in (its Localization/Game folders). In the others the
    /// game's own text (cars, options, liveries…) stays English.</summary>
    public static readonly IReadOnlySet<string> GameLanguages = new HashSet<string> { "en", "fr", "de", "es", "it", "zh-Hans" };

    public static string Language { get; private set; } = "en";
    static IReadOnlyDictionary<string, string>? _table;

    /// <summary>The code this app shows for a saved code: unknown or missing codes fall back to English.</summary>
    public static string Resolve(string? code, IReadOnlyList<(string Code, string Name)>? offered = null) =>
        code is { } c && (offered ?? Languages).Any(l => l.Code == c) ? c : "en";

    /// <summary>Sets the language from the ones <paramref name="offered"/> (default: the launcher's).</summary>
    public static void Set(string? code, IReadOnlyList<(string Code, string Name)>? offered = null)
    {
        Language = Resolve(code, offered);
        _table = Language switch
        {
            "fr" => Strings.French,
            "de" => Strings.German,
            "es" => Strings.Spanish,
            "it" => Strings.Italian,
            "pl" => Strings.Polish,
            "pt-BR" => Strings.Portuguese,
            "ru" => Strings.Russian,
            "ja" => Strings.Japanese,
            "zh-Hans" => Strings.Chinese,
            _ => null,
        };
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
