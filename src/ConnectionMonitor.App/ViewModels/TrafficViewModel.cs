using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using ConnectionMonitor.App.Localization;
using ConnectionMonitor.App.Services;
using ConnectionMonitor.Contracts;
using Grpc.Core;

namespace ConnectionMonitor.App.ViewModels;

/// <summary>Da quando contare i totali del traffico.</summary>
public sealed class TrafficPeriod(string labelKey, Func<DateTimeOffset> from) : ChartOption(labelKey)
{
    public DateTimeOffset From => from();
}

public sealed record TrafficRow(string Process, string RateIn, string RateOut, string TotalIn, string TotalOut, bool IsActive);

/// <summary>
/// Scheda "Traffico": quanto scaricano e caricano i programmi di questo PC, adesso e nel periodo scelto. Si
/// aggiorna ogni 2 secondi solo mentre la scheda è aperta.
/// </summary>
public sealed partial class TrafficViewModel : ObservableObject
{
    /// <summary>Sotto questa velocità un programma non conta come "attivo adesso".</summary>
    private const double ActiveBytesPerSecond = 1024;

    private static readonly TrafficPeriod[] PeriodOptions =
    [
        new("Traffic_15m", () => DateTimeOffset.UtcNow.AddMinutes(-15)),
        new("Traffic_1h", () => DateTimeOffset.UtcNow.AddHours(-1)),
        new("Traffic_Today", () => new DateTimeOffset(DateTime.Today, TimeZoneInfo.Local.GetUtcOffset(DateTime.Today))),
        new("Traffic_7d", () => DateTimeOffset.UtcNow.AddDays(-7)),
    ];

    private readonly MonitorClient _client;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private TrafficReport? _last;
    private bool _loading;
    private bool _outdatedService;

    public TrafficViewModel(MonitorClient client)
    {
        _client = client;
        _timer.Tick += async (_, _) => await LoadAsync();
    }

    public IReadOnlyList<TrafficPeriod> Periods => PeriodOptions;

    public ObservableCollection<TrafficRow> Rows { get; } = [];

    [ObservableProperty]
    public partial TrafficPeriod SelectedPeriod { get; set; } = PeriodOptions[2];

    /// <summary>Velocità totale attuale, o perché il traffico non è disponibile.</summary>
    [ObservableProperty]
    public partial string Status { get; set; } = "";

    [ObservableProperty]
    public partial bool IsAvailable { get; set; }

    partial void OnSelectedPeriodChanged(TrafficPeriod value) => _ = LoadAsync();

    /// <summary>Scheda aperta: aggiorna subito e poi ogni 2 secondi.</summary>
    public void Start()
    {
        _ = LoadAsync();
        _timer.Start();
    }

    public void Stop() => _timer.Stop();

    public void RefreshTexts()
    {
        foreach (var option in PeriodOptions)
        {
            option.RefreshLabel();
        }

        Render();
    }

    private async Task LoadAsync()
    {
        if (_loading)
        {
            return; // la richiesta precedente non è ancora tornata
        }

        _loading = true;
        try
        {
            _last = await _client.GetTrafficAsync(SelectedPeriod.From, CancellationToken.None);
            _outdatedService = false;
        }
        catch (RpcException ex) when (ex.StatusCode == StatusCode.Unimplemented)
        {
            _last = null;
            _outdatedService = true; // servizio installato con una versione precedente
        }
        catch (Exception ex) when (ex is RpcException or IOException or TimeoutException or HttpRequestException)
        {
            _last = null;
            _outdatedService = false;
        }
        finally
        {
            _loading = false;
        }

        Render();
    }

    private void Render()
    {
        Rows.Clear();
        if (_last is not { } report)
        {
            IsAvailable = false;
            Status = Loc.T(_outdatedService ? "Traffic_Outdated" : "State_ServiceDown");
            return;
        }

        IsAvailable = report.Availability == TrafficAvailability.Running;
        if (!IsAvailable)
        {
            Status = Loc.T(report.Availability switch
            {
                TrafficAvailability.NotElevated => "Traffic_NotElevated",
                TrafficAvailability.Failed => "Traffic_Failed",
                TrafficAvailability.Disabled => "Traffic_Disabled",
                _ => "Traffic_Starting",
            });
            return;
        }

        Status = Loc.F("Traffic_Now", Rate(report.Processes.Sum(p => p.RateIn)), Rate(report.Processes.Sum(p => p.RateOut)));
        foreach (var p in report.Processes)
        {
            Rows.Add(new TrafficRow(
                p.Process, Rate(p.RateIn), Rate(p.RateOut), Size(p.BytesIn), Size(p.BytesOut),
                p.RateIn + p.RateOut >= ActiveBytesPerSecond));
        }
    }

    /// <summary>Velocità in bit al secondo, come quella della linea (es. "12,3 Mbit/s").</summary>
    private static string Rate(double bytesPerSecond)
    {
        var bits = bytesPerSecond * 8;
        return bits switch
        {
            >= 1_000_000 => string.Format(Loc.Culture, "{0:0.0} Mbit/s", bits / 1_000_000),
            >= 1_000 => string.Format(Loc.Culture, "{0:0} kbit/s", bits / 1_000),
            > 0 => string.Format(Loc.Culture, "{0:0} bit/s", bits),
            _ => "—",
        };
    }

    private static string Size(long bytes) => bytes switch
    {
        >= 1_000_000_000 => string.Format(Loc.Culture, "{0:0.00} GB", bytes / 1e9),
        >= 1_000_000 => string.Format(Loc.Culture, "{0:0.0} MB", bytes / 1e6),
        >= 1_000 => string.Format(Loc.Culture, "{0:0} kB", bytes / 1e3),
        > 0 => string.Format(Loc.Culture, "{0} B", bytes),
        _ => "—",
    };
}
