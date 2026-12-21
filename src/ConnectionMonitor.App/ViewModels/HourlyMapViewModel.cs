using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using ConnectionMonitor.App.Localization;
using ConnectionMonitor.App.Services;
using ConnectionMonitor.Core.Analysis;
using ConnectionMonitor.Core.Probing;
using ConnectionMonitor.Core.Storage;
using Grpc.Core;

namespace ConnectionMonitor.App.ViewModels;

/// <summary>Quanti giorni mostrare nella mappa oraria.</summary>
public sealed class HourlyDays(string labelKey, int days) : ChartOption(labelKey)
{
    public int Days { get; } = days;
}

public sealed record HourCellView(IBrush Fill, string Tip);

/// <summary>Una riga della mappa: un giorno, o la media di tutti i giorni (<see cref="IsAverage"/>).</summary>
public sealed record HourRowView(string Label, IReadOnlyList<HourCellView> Cells, bool IsAverage)
{
    public FontWeight LabelWeight => IsAverage ? FontWeight.SemiBold : FontWeight.Normal;

    /// <summary>La riga della media è staccata dai giorni.</summary>
    public Thickness RowMargin => IsAverage ? new Thickness(0, 0, 0, 8) : default;
}

/// <summary>
/// Mappa oraria: per ogni giorno e ogni ora, quanto è andata bene la connessione verso Internet (ping), colorata
/// dal verde al rosso secondo la metrica scelta. Serve a vedere se i problemi tornano sempre alle stesse ore.
/// </summary>
public sealed partial class HourlyMapViewModel : ObservableObject
{
    /// <summary>Nomi dei target scoperti (router e provider): servono a localizzare i guasti, non a giudicare la linea.</summary>
    private const string PathTargetGateway = "Router", PathTargetIsp = "Provider";

    /// <summary>Una fascia oraria entra tra le peggiori/migliori solo con abbastanza dati (circa 10 minuti di un target).</summary>
    private const int MinSamplesForRanking = 300;

    private static readonly HourlyDays[] DayOptions =
    [
        new("Hourly_7d", 7),
        new("Hourly_14d", 14),
        new("Hourly_30d", 30),
    ];

    /// <summary>Sotto "buono" la casella è verde, sopra "cattivo" è rossa; in mezzo sfuma passando per l'ambra.</summary>
    private static readonly Dictionary<ChartMetricKind, (double Good, double Bad)> Thresholds = new()
    {
        [ChartMetricKind.Latency] = (30, 100),
        [ChartMetricKind.Jitter] = (3, 20),
        [ChartMetricKind.Loss] = (0.2, 3),
    };

    private static readonly IBrush NoData = new SolidColorBrush(Color.FromArgb(40, 128, 128, 128));

    private readonly MonitorClient _client;
    private HourlyMap? _map;
    private DateOnly _firstDay;
    private DateOnly _lastDay;
    private int _request;

    public HourlyMapViewModel(MonitorClient client, IReadOnlyList<ChartMetric> metrics)
    {
        _client = client;
        Metrics = metrics;
        SelectedMetric = metrics.First(m => m.Kind == ChartMetricKind.Jitter);
    }

    public IReadOnlyList<HourlyDays> DayRanges => DayOptions;

    public IReadOnlyList<ChartMetric> Metrics { get; }

    public IReadOnlyList<string> HourLabels { get; } = Enumerable.Range(0, 24).Select(h => h.ToString("00")).ToList();

    public ObservableCollection<HourRowView> Rows { get; } = [];

    [ObservableProperty]
    public partial HourlyDays SelectedDays { get; set; } = DayOptions[1];

    [ObservableProperty]
    public partial ChartMetric SelectedMetric { get; set; }

    /// <summary>Fasce orarie peggiori e migliore, o un messaggio se non ci sono dati.</summary>
    [ObservableProperty]
    public partial string Summary { get; set; } = "";

    partial void OnSelectedDaysChanged(HourlyDays value) => _ = LoadAsync();

    partial void OnSelectedMetricChanged(ChartMetric value) => Render();

    /// <summary>Scarica dal servizio lo storico a bucket di un'ora e ridisegna la mappa.</summary>
    public async Task LoadAsync()
    {
        var request = ++_request;
        _lastDay = DateOnly.FromDateTime(DateTime.Today);
        _firstDay = _lastDay.AddDays(-(SelectedDays.Days - 1));
        var firstMidnight = _firstDay.ToDateTime(TimeOnly.MinValue);
        var from = new DateTimeOffset(firstMidnight, TimeZoneInfo.Local.GetUtcOffset(firstMidnight));
        try
        {
            var response = await _client.GetHistoryAsync(from, TimeSpan.FromHours(1), CancellationToken.None);
            if (request != _request)
            {
                return; // nel frattempo è stato scelto un altro periodo
            }

            var buckets = response.Buckets
                .Where(b => b.Kind == nameof(ProbeKind.Icmp) && b.Target is not (PathTargetGateway or PathTargetIsp))
                .Select(b => new LatencyBucket(
                    b.Target, ProbeKind.Icmp, b.Start.ToDateTimeOffset(), b.Samples, b.Successes, b.AvgLatencyMs,
                    b.JitterMs, b.JitterCount));
            _map = HourlyQuality.Build(buckets, TimeZoneInfo.Local);
        }
        catch (Exception ex) when (ex is RpcException or IOException or TimeoutException or HttpRequestException)
        {
            _map = null;
            Rows.Clear();
            Summary = Loc.T("State_ServiceDown");
            return;
        }

        Render();
    }

    /// <summary>Cambio di lingua: etichette dei menu, date e testi.</summary>
    public void RefreshTexts()
    {
        foreach (var option in DayOptions)
        {
            option.RefreshLabel();
        }

        Render();
    }

    /// <summary>Riscrive testi e colori (cambio di lingua o di metrica).</summary>
    private void Render()
    {
        Rows.Clear();
        if (_map is not { } map)
        {
            return;
        }

        var metric = SelectedMetric.Kind;
        Rows.Add(new HourRowView(
            Loc.T("Hourly_Average"),
            map.ByHour.Select((q, hour) => Cell(q, metric, Loc.T("Hourly_Average"), hour)).ToList(),
            IsAverage: true));

        var byDay = map.Cells.ToLookup(c => c.Day);
        for (var day = _lastDay; day >= _firstDay; day = day.AddDays(-1))
        {
            var hours = new HourQuality?[24];
            foreach (var cell in byDay[day])
            {
                hours[cell.Hour] = cell.Quality;
            }

            var label = day.ToDateTime(TimeOnly.MinValue).ToString("ddd d MMM", Loc.Culture);
            Rows.Add(new HourRowView(label, hours.Select((q, hour) => Cell(q, metric, label, hour)).ToList(), IsAverage: false));
        }

        Summary = map.Cells.Count == 0 ? Loc.T("Hourly_NoData") : Rank(map, metric);
    }

    private static HourCellView Cell(HourQuality? quality, ChartMetricKind metric, string dayLabel, int hour)
    {
        var slot = $"{dayLabel}, {hour:00}–{(hour + 1) % 24:00}";
        if (quality is null)
        {
            return new HourCellView(NoData, Loc.F("Hourly_TipEmpty", slot));
        }

        return new HourCellView(
            ColorFor(ValueOf(quality, metric), metric),
            Loc.F("Hourly_Tip", slot, FormatMs(quality.AvgLatencyMs), FormatMs(quality.JitterMs), FormatPercent(quality.LossPercent)));
    }

    /// <summary>Es. "Fasce peggiori: 20–21 (9,1 ms), 21–22 (8,4 ms). Migliore: 03–04 (1,2 ms)."</summary>
    private static string Rank(HourlyMap map, ChartMetricKind metric)
    {
        var ranked = map.ByHour
            .Select((q, hour) => (Hour: hour, Value: q is { Samples: >= MinSamplesForRanking } ? ValueOf(q, metric) : null))
            .Where(r => r.Value is not null)
            .OrderByDescending(r => r.Value)
            .ToList();
        if (ranked.Count < 2)
        {
            return Loc.T("Hourly_NotEnough");
        }

        string Slot((int Hour, double? Value) r) => $"{r.Hour:00}–{(r.Hour + 1) % 24:00} ({Format(r.Value, metric)})";
        var worst = string.Join(", ", ranked.Take(Math.Min(3, ranked.Count - 1)).Select(Slot));
        return Loc.F("Hourly_Ranking", worst, Slot(ranked[^1]));
    }

    private static double? ValueOf(HourQuality quality, ChartMetricKind metric) => metric switch
    {
        ChartMetricKind.Jitter => quality.JitterMs,
        ChartMetricKind.Loss => quality.LossPercent,
        _ => quality.AvgLatencyMs,
    };

    private static string Format(double? value, ChartMetricKind metric) =>
        metric == ChartMetricKind.Loss ? FormatPercent(value) : FormatMs(value);

    private static string FormatMs(double? value) => value is { } v ? string.Format(Loc.Culture, "{0:0.0} ms", v) : "—";

    private static string FormatPercent(double? value) => value is { } v ? string.Format(Loc.Culture, "{0:0.0}%", v) : "—";

    private static IBrush ColorFor(double? value, ChartMetricKind metric)
    {
        if (value is not { } v)
        {
            return NoData;
        }

        var (good, bad) = Thresholds[metric];
        var t = Math.Clamp((v - good) / (bad - good), 0, 1);
        Color green = Color.FromRgb(0x3E, 0x9B, 0x67), amber = Color.FromRgb(0xA8, 0x84, 0x26), red = Color.FromRgb(0xD0, 0x53, 0x3F);
        return new SolidColorBrush(t < 0.5 ? Mix(green, amber, t * 2) : Mix(amber, red, (t - 0.5) * 2));
    }

    private static Color Mix(Color a, Color b, double t) => Color.FromRgb(
        (byte)(a.R + ((b.R - a.R) * t)), (byte)(a.G + ((b.G - a.G) * t)), (byte)(a.B + ((b.B - a.B) * t)));
}
