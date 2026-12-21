using System.Globalization;
using Avalonia;
using Avalonia.Controls;

namespace ConnectionMonitor.App.Localization;

/// <summary>Una lingua selezionabile; il nome è scritto nella lingua stessa.</summary>
public sealed record LanguageOption(string Code, string Name, string Culture)
{
    public override string ToString() => Name;
}

/// <summary>
/// Lingua corrente dell'interfaccia. I testi XAML sono risorse dinamiche (<c>{DynamicResource Chiave}</c>) e si
/// aggiornano da soli; i testi costruiti nel codice vanno ricalcolati su <see cref="LanguageChanged"/>.
/// Numeri e date usano <see cref="Culture"/> e non CultureInfo.CurrentCulture: quella viene catturata dai task
/// già in corso e non cambierebbe nei loro aggiornamenti.
/// </summary>
public static class Loc
{
    public static readonly IReadOnlyList<LanguageOption> Languages =
    [
        new("it", "Italiano", "it-IT"),
        new("en", "English", "en-US"),
    ];

    private static readonly ResourceDictionary Resources = [];
    private static IReadOnlyDictionary<string, string> _strings = Strings.Italian;

    public static LanguageOption Current { get; private set; } = Languages[0];

    public static CultureInfo Culture { get; private set; } = CultureInfo.GetCultureInfo("it-IT");

    public static event Action? LanguageChanged;

    /// <summary>Lingua di partenza: quella di Windows se disponibile, altrimenti l'inglese.</summary>
    public static LanguageOption Default =>
        Languages.FirstOrDefault(l => l.Code == CultureInfo.CurrentUICulture.TwoLetterISOLanguageName) ?? Languages[1];

    public static void SetLanguage(LanguageOption language)
    {
        Current = language;
        Culture = CultureInfo.GetCultureInfo(language.Culture);
        _strings = language.Code == "it" ? Strings.Italian : Strings.English;
        CultureInfo.DefaultThreadCurrentCulture = Culture;
        CultureInfo.DefaultThreadCurrentUICulture = Culture;

        if (Application.Current is { } app)
        {
            if (!app.Resources.MergedDictionaries.Contains(Resources))
            {
                app.Resources.MergedDictionaries.Add(Resources);
            }

            foreach (var (key, value) in _strings)
            {
                Resources[key] = value;
            }
        }

        LanguageChanged?.Invoke();
    }

    /// <summary>Il testo per <paramref name="key"/> nella lingua corrente (la chiave stessa se manca).</summary>
    public static string T(string key) => _strings.TryGetValue(key, out var value) ? value : key;

    /// <summary>Come <see cref="T"/>, con i segnaposto riempiti secondo la lingua corrente.</summary>
    public static string F(string key, params object?[] args) => string.Format(Culture, T(key), args);
}
