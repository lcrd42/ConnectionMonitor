using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using ConnectionMonitor.App.Localization;
using ConnectionMonitor.Contracts;

namespace ConnectionMonitor.App.ViewModels;

/// <summary>Un tratto della barra delle fasi HTTP: larghezza in pixel e millisecondi da scriverci dentro.</summary>
public sealed record PhaseSegment(IBrush Brush, double Width, string Label);

/// <summary>
/// Una card della dashboard: stato attuale e statistiche recenti di un singolo target.
/// Conserva gli ultimi dati ricevuti, così al cambio di lingua i testi si ricalcolano subito.
/// </summary>
public sealed partial class TargetViewModel(string name, string kind, IBrush seriesBrush) : ObservableObject
{
    /// <summary>Oltre questa perdita la riga delle statistiche diventa rossa (sotto, ma sopra zero, è gialla).</summary>
    private const double HighLossPercent = 5;

    /// <summary>Larghezza della barra delle fasi: lo spazio per il testo nella card.</summary>
    private const double PhaseBarWidth = 148;

    private Sample? _sample;
    private TargetStats? _stats;
    private TimeSpan _statsWindow;
    private DnsResolverCheck? _dnsCheck;

    public string Name { get; } = name;

    public string Kind { get; } = kind;

    /// <summary>Colore della serie nel grafico, usato come legenda.</summary>
    public IBrush SeriesBrush { get; } = seriesBrush;

    /// <summary>La serie è disegnata nel grafico (si attiva e disattiva cliccando sulla legenda).</summary>
    [ObservableProperty]
    public partial bool IsShownInChart { get; set; } = true;

    [ObservableProperty]
    public partial string LatencyText { get; set; } = "—";

    /// <summary>Unità della latenza, mostrata più piccola accanto al numero; vuota se non c'è un numero.</summary>
    [ObservableProperty]
    public partial string LatencyUnit { get; set; } = "";

    [ObservableProperty]
    public partial string StatsText { get; set; } = "";

    /// <summary>Qualche sonda fallita nella finestra: statistiche in giallo.</summary>
    [ObservableProperty]
    public partial bool HasLoss { get; set; }

    /// <summary>Perdita oltre <see cref="HighLossPercent"/>: statistiche in rosso.</summary>
    [ObservableProperty]
    public partial bool HasHighLoss { get; set; }

    /// <summary>Solo target HTTP: barra DNS / TCP / TLS / risposta, media degli ultimi minuti.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<PhaseSegment> PhaseSegments { get; set; } = [];

    [ObservableProperty]
    public partial string PhasesText { get; set; } = "";

    /// <summary>Solo per i target DNS: esito del controllo di intercettazione ("verificato" / "intercettato da …").</summary>
    [ObservableProperty]
    public partial string Note { get; set; } = "";

    [ObservableProperty]
    public partial bool IsIntercepted { get; set; }

    [ObservableProperty]
    public partial string Detail { get; set; } = "";

    [ObservableProperty]
    public partial IBrush StatusBrush { get; set; } = Palette.Unknown;

    public void Update(Sample sample)
    {
        _sample = sample;
        StatusBrush = sample.Success ? Palette.Online : Palette.Offline;
        RefreshTexts();
    }

    public void UpdateStats(TargetStats stats, TimeSpan window)
    {
        _stats = stats;
        _statsWindow = window;
        RefreshTexts();
    }

    public void UpdateDnsCheck(DnsResolverCheck check)
    {
        _dnsCheck = check;
        IsIntercepted = check.Intercepted;
        RefreshTexts();
    }

    /// <summary>Ricalcola tutti i testi della card nella lingua corrente.</summary>
    public void RefreshTexts()
    {
        var lastError = "";
        if (_sample is { } sample)
        {
            LatencyText = sample.Success
                ? sample.LatencyMs is { } ms ? $"{ms:0}" : "ok"
                : Loc.T("Target_Error");
            LatencyUnit = sample.Success && sample.LatencyMs is not null ? "ms" : "";
            lastError = sample.Success ? "" : Loc.F("Target_LastError", sample.Error);
        }

        var statsSummary = "";
        if (_stats is { } stats)
        {
            var loss = stats.Samples == 0 ? 0 : 100.0 * stats.Failures / stats.Samples;
            var jitter = stats.JitterMs is { } j ? string.Format(Loc.Culture, "{0:0.0} ms", j) : "—";
            StatsText = Loc.F("Target_Stats", jitter, FormatPercent(loss));
            HasHighLoss = loss >= HighLossPercent;
            HasLoss = loss > 0 && !HasHighLoss;

            var average = stats.AvgLatencyMs is { } avg ? Loc.F("Target_Average", avg) : "";
            statsSummary = Loc.F("Target_StatsSummary", FormatWindow(_statsWindow), stats.Samples, stats.Failures) + average;
            UpdatePhases(stats.AvgPhases);
        }

        var dnsSummary = "";
        if (_dnsCheck is { } check)
        {
            if (check.Intercepted)
            {
                var who = check.Interceptor.Length > 0 ? check.Interceptor : Loc.F("Dns_NodeAtHop", check.AnswerHop);
                Note = Loc.F("Dns_NoteIntercepted", who);
                dnsSummary = Loc.F("Dns_SummaryIntercepted", check.AnswerHop, check.Resolver, check.PathHops);
            }
            else if (check.AnswerHop > 0 && check.PathHops > 0)
            {
                Note = Loc.T("Dns_NoteVerified");
                dnsSummary = Loc.F("Dns_SummaryVerified", check.AnswerHop, check.Resolver, check.PathHops);
            }
            else
            {
                Note = "";
            }
        }

        Detail = string.Join(
            Environment.NewLine, new[] { statsSummary, PhasesText, dnsSummary, lastError }.Where(s => s.Length > 0));
    }

    private void UpdatePhases(HttpPhases? phases)
    {
        if (phases is null || phases.DnsMs + phases.ConnectMs + phases.TlsMs + phases.ResponseMs <= 0)
        {
            PhaseSegments = [];
            PhasesText = "";
            return;
        }

        (IBrush Brush, string Name, double Ms)[] parts =
        [
            (Palette.PhaseDns, "DNS", phases.DnsMs),
            (Palette.PhaseConnect, "TCP", phases.ConnectMs),
            (Palette.PhaseTls, "TLS", phases.TlsMs),
            (Palette.PhaseResponse, Loc.T("Phase_Response"), phases.ResponseMs),
        ];
        var total = parts.Sum(p => p.Ms);

        // Il numero sta dentro il tratto solo se c'è spazio; i valori completi sono nel tooltip.
        PhaseSegments = parts
            .Where(p => p.Ms > 0)
            .Select(p =>
            {
                var width = p.Ms / total * PhaseBarWidth;
                return new PhaseSegment(p.Brush, width, width >= 18 ? $"{p.Ms:0}" : "");
            })
            .ToList();
        PhasesText = Loc.F("Phases_Summary", FormatWindow(_statsWindow)) +
            string.Join(" · ", parts.Where(p => p.Ms > 0).Select(p => $"{p.Name} {p.Ms:0} ms"));
    }

    // 0% e 100% senza decimali; valori piccoli con un decimale, così 0,3% non viene mostrato come 0%.
    private static string FormatPercent(double value) => value switch
    {
        0 => "0%",
        < 10 => string.Format(Loc.Culture, "{0:0.0}%", value),
        _ => $"{value:0}%",
    };

    private static string FormatWindow(TimeSpan window) => window.TotalMinutes >= 1
        ? $"{window.TotalMinutes:0} min"
        : $"{window.TotalSeconds:0} s";
}
