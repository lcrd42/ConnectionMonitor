using Avalonia.Media;
using ConnectionMonitor.Contracts;

namespace ConnectionMonitor.App.ViewModels;

/// <summary>
/// Colori di stato e delle serie del grafico: toni smorzati, uguali in tema chiaro e scuro (contrasto almeno 3:1
/// sulle schede di entrambi).
/// </summary>
public static class Palette
{
    public static readonly IBrush Online = Brush("#3E9B67");
    public static readonly IBrush Degraded = Brush("#A88426");
    public static readonly IBrush Offline = Brush("#D0533F");
    public static readonly IBrush Unknown = Brush("#8A867E");

    /// <summary>
    /// Stessa luminosità e saturazione bassa per tutte (OKLCH L 0.60, C 0.115). Niente rosso (resta ai fallimenti), e il
    /// blu più acceso resta all'accento. L'ordine tiene distinguibili due curve vicine anche per chi non
    /// distingue rosso e verde (verificato con lo strumento di controllo delle palette).
    /// </summary>
    private static readonly IBrush[] Series =
    [
        Brush("#3C86C0"), Brush("#B3628A"), Brush("#718C39"), Brush("#7377C3"),
        Brush("#25956F"), Brush("#9A6AAF"), Brush("#A07A1A"), Brush("#00949B"),
    ];

    /// <summary>Fasi di una richiesta HTTP, nell'ordine in cui avvengono (scure: il testo chiaro resta leggibile).</summary>
    public static readonly IBrush PhaseDns = Brush("#6B5A8E");
    public static readonly IBrush PhaseConnect = Brush("#3F6A93");
    public static readonly IBrush PhaseTls = Brush("#2F7A72");
    public static readonly IBrush PhaseResponse = Brush("#9A6328");

    public static IBrush ForSeries(int index) => Series[index % Series.Length];

    public static IBrush ForState(ConnectionState state) => state switch
    {
        ConnectionState.Online => Online,
        ConnectionState.Degraded => Degraded,
        ConnectionState.Offline => Offline,
        _ => Unknown,
    };

    private static SolidColorBrush Brush(string hex) => new(Color.Parse(hex));
}
