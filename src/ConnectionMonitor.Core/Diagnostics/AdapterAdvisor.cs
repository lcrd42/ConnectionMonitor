namespace ConnectionMonitor.Core.Diagnostics;

/// <summary>
/// Un'impostazione avanzata del driver. <see cref="Keyword"/> è la chiave standard (es. "*EEE"), uguale in ogni
/// lingua; i valori "display" sono quelli mostrati da Windows, già tradotti.
/// </summary>
public sealed record AdapterSetting(
    string Keyword,
    string DisplayName,
    string Value,
    string DisplayValue,
    IReadOnlyList<string> ValidValues,
    IReadOnlyList<string> ValidDisplayValues)
{
    /// <summary>Come Windows mostra <paramref name="value"/> (il valore stesso se non è nell'elenco).</summary>
    public string DisplayFor(string value)
    {
        var index = ValidValues.ToList().IndexOf(value);
        return index >= 0 && index < ValidDisplayValues.Count ? ValidDisplayValues[index] : value;
    }
}

public sealed record NetworkAdapter(
    string Name,
    string Description,
    bool IsWireless,
    bool IsConnected,
    long LinkSpeedBitsPerSecond,
    IReadOnlyList<AdapterSetting> Settings);

/// <summary>Perché un'impostazione è sconsigliata (il testo lo sceglie l'interfaccia, nella sua lingua).</summary>
public enum AdviceReason
{
    ForcedSpeedDuplex,
    EnergyEfficientEthernet,
    VendorPowerSaving,
    JumboFrames,
    SlowLink,
    GigaLite,
    PreferFiveGhz,
}

/// <summary>
/// Un consiglio. <see cref="SettingName"/>, <see cref="CurrentValue"/> e <see cref="RecommendedValue"/> sono come li
/// mostra Windows (nella sua lingua), così l'utente li ritrova uguali in Gestione dispositivi; null se il consiglio
/// non riguarda un'impostazione (es. collegamento lento: va controllato il cavo).
/// </summary>
public sealed record AdapterAdvice(
    string AdapterName, AdviceReason Reason, string? SettingName, string? CurrentValue, string? RecommendedValue);

/// <summary>
/// Controlla le impostazioni delle schede di rete collegate e suggerisce quelle migliori per una connessione stabile
/// e a bassa latenza. Regole volutamente prudenti: solo impostazioni con un effetto noto su latenza o stabilità,
/// non quelle in cui il valore migliore dipende dall'uso. Non modifica nulla.
/// </summary>
public static class AdapterAdvisor
{
    /// <summary>Valore NDIS standard di *SpeedDuplex per "1 Gbps full duplex": la scheda è gigabit.</summary>
    private const string GigabitFullDuplex = "6";

    private const long HundredMegabits = 100_000_000;
    private const long OneGigabit = 1_000_000_000;

    /// <summary>Opzioni di risparmio energetico (standard e Realtek): spente, evitano ritardi e brevi cadute.</summary>
    private static readonly (string Keyword, AdviceReason Reason)[] PowerSaving =
    [
        ("*EEE", AdviceReason.EnergyEfficientEthernet),
        ("AdvancedEEE", AdviceReason.EnergyEfficientEthernet),
        ("EnableGreenEthernet", AdviceReason.VendorPowerSaving),
        ("PowerSavingMode", AdviceReason.VendorPowerSaving),
    ];

    public static IReadOnlyList<AdapterAdvice> Advise(IEnumerable<NetworkAdapter> adapters)
    {
        var advice = new List<AdapterAdvice>();
        foreach (var adapter in adapters.Where(a => a.IsConnected))
        {
            var settings = adapter.Settings.ToDictionary(s => s.Keyword, StringComparer.OrdinalIgnoreCase);

            void Recommend(AdapterSetting setting, string value, AdviceReason reason) =>
                advice.Add(new AdapterAdvice(
                    adapter.Name, reason, setting.DisplayName, setting.DisplayValue, setting.DisplayFor(value)));

            if (adapter.IsWireless)
            {
                AdviseWireless(settings, Recommend);
                continue;
            }

            if (settings.TryGetValue("*SpeedDuplex", out var speedDuplex) && speedDuplex.Value != "0"
                && speedDuplex.ValidValues.Contains("0"))
            {
                Recommend(speedDuplex, "0", AdviceReason.ForcedSpeedDuplex);
            }

            foreach (var (keyword, reason) in PowerSaving)
            {
                if (settings.TryGetValue(keyword, out var setting) && setting.Value == "1" && setting.ValidValues.Contains("0"))
                {
                    Recommend(setting, "0", reason);
                }
            }

            if (settings.TryGetValue("*JumboPacket", out var jumbo) && int.TryParse(jumbo.Value, out var size) && size > 1514
                && jumbo.ValidValues.Contains("1514"))
            {
                Recommend(jumbo, "1514", AdviceReason.JumboFrames);
            }

            var gigabitCapable = speedDuplex?.ValidValues.Contains(GigabitFullDuplex) == true;
            if (gigabitCapable && adapter.LinkSpeedBitsPerSecond is > 0 and <= HundredMegabits)
            {
                advice.Add(new AdapterAdvice(adapter.Name, AdviceReason.SlowLink, null, FormatSpeed(adapter.LinkSpeedBitsPerSecond), "1 Gbps"));
            }

            if (adapter.LinkSpeedBitsPerSecond is > 0 and < OneGigabit
                && settings.TryGetValue("GigaLite", out var gigaLite) && gigaLite.Value == "1" && gigaLite.ValidValues.Contains("0"))
            {
                Recommend(gigaLite, "0", AdviceReason.GigaLite);
            }
        }

        return advice;
    }

    /// <summary>
    /// Wi-Fi: con "nessuna preferenza" il driver può restare sui 2,4 GHz, più affollati e lenti. Il valore da
    /// consigliare si riconosce dal testo mostrato da Windows (i numeri cambiano da produttore a produttore).
    /// </summary>
    private static void AdviseWireless(
        Dictionary<string, AdapterSetting> settings, Action<AdapterSetting, string, AdviceReason> recommend)
    {
        if (!settings.TryGetValue("RoamingPreferredBandType", out var band))
        {
            return;
        }

        var preferFive = band.ValidDisplayValues
            .Select((text, index) => (Text: text, Index: index))
            .FirstOrDefault(v => v.Text.Contains("5", StringComparison.Ordinal) && v.Text.Contains("GHz", StringComparison.OrdinalIgnoreCase)
                                 && !v.Text.Contains("2.4", StringComparison.Ordinal) && !v.Text.Contains("2,4", StringComparison.Ordinal));
        var isNoPreference = band.DisplayValue.Contains("GHz", StringComparison.OrdinalIgnoreCase) == false;
        if (preferFive.Text is not null && isNoPreference && preferFive.Index < band.ValidValues.Count)
        {
            recommend(band, band.ValidValues[preferFive.Index], AdviceReason.PreferFiveGhz);
        }
    }

    private static string FormatSpeed(long bitsPerSecond) => bitsPerSecond >= OneGigabit
        ? $"{bitsPerSecond / OneGigabit} Gbps"
        : $"{bitsPerSecond / 1_000_000} Mbps";
}
