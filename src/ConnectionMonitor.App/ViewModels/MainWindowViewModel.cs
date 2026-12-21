using System.Collections.ObjectModel;
using System.Net;
using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ConnectionMonitor.App.Controls;
using ConnectionMonitor.App.Localization;
using ConnectionMonitor.App.Services;
using ConnectionMonitor.Contracts;
using ConnectionMonitor.Core.Diagnostics;
using Grpc.Core;
using static ConnectionMonitor.App.ViewModels.StatusTexts;

namespace ConnectionMonitor.App.ViewModels;

public sealed record OutageItem(string StartText, string DurationText, bool Ongoing, string CauseText)
{
    public bool HasCause => CauseText.Length > 0;
}

/// <summary>
/// Stato della dashboard. Tutti i metodi girano sul thread UI: il loop di connessione viene avviato dal
/// thread UI e gli await riprendono lì, quindi non servono Dispatcher.Post sparsi.
/// </summary>
public sealed partial class MainWindowViewModel : ObservableObject
{
    /// <summary>Nomi dei target scoperti dal servizio (NetworkPath.GatewayTargetName / IspTargetName).</summary>
    private const string PathTargetGateway = "Router", PathTargetIsp = "Provider";

    private static readonly TimeSpan ReconnectDelay = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan SummaryRefresh = TimeSpan.FromSeconds(30);

    /// <summary>Quanto a lungo tenere i campioni live, per ri-applicarli dopo un ricaricamento dello storico.</summary>
    private static readonly TimeSpan RecentSamplesWindow = TimeSpan.FromMinutes(2);

    // I bucket tengono i punti intorno ai 1000 per serie: abbastanza per la larghezza del grafico,
    // pochi per essere trasferiti e disegnati al volo.
    private static readonly ChartRange[] Ranges =
    [
        new("Range_30m", TimeSpan.FromMinutes(30), TimeSpan.Zero, TimeSpan.FromSeconds(30)),
        new("Range_3h", TimeSpan.FromHours(3), TimeSpan.FromSeconds(10), TimeSpan.FromMinutes(2)),
        new("Range_24h", TimeSpan.FromHours(24), TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(10)),
        new("Range_3d", TimeSpan.FromDays(3), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(30)),
    ];

    private static readonly ChartMetric[] Metrics =
    [
        new("Metric_Latency", ChartMetricKind.Latency, "ms", minimumScale: 10),
        new("Metric_Jitter", ChartMetricKind.Jitter, "ms", minimumScale: 5),
        new("Metric_Loss", ChartMetricKind.Loss, "%", minimumScale: 5, maximumScale: 100),
    ];

    private readonly MonitorClient _client;
    private readonly Dictionary<string, TargetViewModel> _targetsByName = [];
    private readonly List<Sample> _recentSamples = [];
    private readonly DispatcherTimer _summaryTimer;
    private AppSettings _settings;

    private Dictionary<string, SeriesBuffer> _series = [];
    private TimeSpan _seriesBucket;

    /// <summary>Ultimo campione già incluso nello storico: i campioni live fino a qui vanno ignorati.</summary>
    private DateTimeOffset? _historyWatermark;

    /// <summary>Incrementato a ogni richiesta di storico: le risposte arrivate tardi vengono scartate.</summary>
    private int _historyRequest;

    /// <summary>null finché non si è ricevuto il primo stato: evita una notifica all'avvio dell'app.</summary>
    private long? _activeOutageId;
    private bool _hasBaseline;

    /// <summary>Ultimi dati ricevuti, per riscrivere i testi quando cambia la lingua.</summary>
    private StatusSnapshot? _lastSnapshot;
    private DailySummary? _lastSummary;

    public MainWindowViewModel(MonitorClient client, AppSettings settings)
    {
        _client = client;
        _settings = settings;
        _summaryTimer = new DispatcherTimer { Interval = SummaryRefresh };
        _summaryTimer.Tick += async (_, _) => await RefreshSummarySafeAsync();

        if (Application.Current is { } app)
        {
            IsDarkTheme = app.ActualThemeVariant == ThemeVariant.Dark;
            app.ActualThemeVariantChanged += (_, _) => IsDarkTheme = app.ActualThemeVariant == ThemeVariant.Dark;
        }

        HourlyMap = new HourlyMapViewModel(client, Metrics);
        Traffic = new TrafficViewModel(client);
        Loc.LanguageChanged += RefreshTexts;
    }

    public HourlyMapViewModel HourlyMap { get; }

    public TrafficViewModel Traffic { get; }

    /// <summary>Scheda aperta: 0 panoramica, 1 mappa oraria, 2 traffico.</summary>
    [ObservableProperty]
    public partial int SelectedTab { get; set; }

    // I dati delle altre schede si scaricano quando si aprono, così sono sempre aggiornati; il traffico si
    // aggiorna di continuo solo mentre la sua scheda è aperta.
    partial void OnSelectedTabChanged(int value)
    {
        if (value == 1)
        {
            _ = HourlyMap.LoadAsync();
        }

        if (value == 2)
        {
            Traffic.Start();
        }
        else
        {
            Traffic.Stop();
        }
    }

    /// <summary>Il servizio non risponde: App prova ad avviarlo (es. si stava ancora fermando quando l'app è partita).</summary>
    public Action? ServiceUnreachable { get; set; }

    /// <summary>Notifica App per aggiornare icona e tooltip del tray.</summary>
    public event Action<ConnectionState, bool>? TrayStateChanged;

    public ObservableCollection<TargetViewModel> Targets { get; } = [];

    public ObservableCollection<OutageItem> Outages { get; } = [];

    /// <summary>Le serie del tipo mostrato nel grafico, ognuna attivabile e disattivabile con un clic.</summary>
    public ObservableCollection<TargetViewModel> ChartLegend { get; } = [];

    public IReadOnlyList<string> ChartKinds { get; } = ["Icmp", "Dns", "Http"];

    public IReadOnlyList<ChartRange> ChartRanges => Ranges;

    public IReadOnlyList<ChartMetric> ChartMetrics => Metrics;

    public IReadOnlyList<LanguageOption> Languages => Loc.Languages;

    [ObservableProperty]
    public partial LanguageOption SelectedLanguage { get; set; } = Loc.Current;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ThemeToggleTip))]
    public partial bool IsDarkTheme { get; set; }

    public string ThemeToggleTip => Loc.T(IsDarkTheme ? "Theme_ToLight" : "Theme_ToDark");

    [ObservableProperty]
    public partial ChartMetric SelectedChartMetric { get; set; } = Metrics[0];

    [ObservableProperty]
    public partial string SelectedChartKind { get; set; } = "Icmp";

    [ObservableProperty]
    public partial ChartRange SelectedChartRange { get; set; } = Ranges[0];

    [ObservableProperty]
    public partial TimeSpan ChartGapThreshold { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<ChartSeries> ChartSeries { get; set; } = [];

    [ObservableProperty]
    public partial int ChartRevision { get; set; }

    [ObservableProperty]
    public partial bool IsServiceConnected { get; set; }

    [ObservableProperty]
    public partial ConnectionState State { get; set; }

    [ObservableProperty]
    public partial string StateText { get; set; } = Loc.T("State_Connecting");

    [ObservableProperty]
    public partial IBrush StateBrush { get; set; } = Palette.Unknown;

    [ObservableProperty]
    public partial string StateDetail { get; set; } = "";

    /// <summary>Router e provider trovati dal servizio, es. "PC → router 192.168.1.1 → provider … → Internet".</summary>
    [ObservableProperty]
    public partial string PathText { get; set; } = "";

    /// <summary>Esito del controllo di intercettazione DNS, vuoto finché il servizio non ne ha fatto uno.</summary>
    [ObservableProperty]
    public partial string DnsText { get; set; } = "";

    [ObservableProperty]
    public partial bool IsDnsIntercepted { get; set; }

    [ObservableProperty]
    public partial string UptimeText { get; set; } = "—";

    [ObservableProperty]
    public partial string DowntimeText { get; set; } = "";

    [ObservableProperty]
    public partial bool HasNoOutages { get; set; } = true;

    partial void OnSelectedLanguageChanged(LanguageOption value)
    {
        if (value == Loc.Current)
        {
            return;
        }

        Loc.SetLanguage(value);
        _settings = _settings with { Language = value.Code };
        _settings.Save();
    }

    /// <summary>Consigli sulle impostazioni delle schede di rete, letti all'avvio (vuoto = tutto a posto).</summary>
    public ObservableCollection<string> AdapterAdvice { get; } = [];

    [ObservableProperty]
    public partial bool HasAdapterAdvice { get; set; }

    private IReadOnlyList<Core.Diagnostics.AdapterAdvice> _adapterAdvice = [];

    /// <summary>
    /// Legge le impostazioni delle schede di rete (in background: WMI può richiedere qualche centinaio di ms) e mostra
    /// gli eventuali consigli. Se Windows non le fornisce, semplicemente non mostra nulla.
    /// </summary>
    public async Task CheckAdapterSettingsAsync()
    {
        try
        {
            _adapterAdvice = await Task.Run(() => Core.Diagnostics.AdapterAdvisor.Advise(AdapterSettingsReader.Read()));
        }
        catch (Exception ex) when (ex is System.Management.ManagementException or System.Runtime.InteropServices.COMException
                                   or UnauthorizedAccessException)
        {
            _adapterAdvice = [];
        }

        RenderAdapterAdvice();
    }

    [RelayCommand]
    private void DismissAdapterAdvice() => HasAdapterAdvice = false;

    private void RenderAdapterAdvice()
    {
        AdapterAdvice.Clear();
        foreach (var advice in _adapterAdvice)
        {
            var what = advice.SettingName is { } setting
                ? Loc.F("Advice_Setting", advice.AdapterName, setting, advice.CurrentValue, advice.RecommendedValue)
                : Loc.F("Advice_Link", advice.AdapterName, advice.CurrentValue, advice.RecommendedValue);
            AdapterAdvice.Add($"{what} {Loc.T($"Advice_{advice.Reason}")}");
        }

        HasAdapterAdvice = AdapterAdvice.Count > 0;
    }

    [ObservableProperty]
    public partial bool IsLoadTestVisible { get; set; }

    /// <summary>Fase in corso, o l'esito una volta finito il test.</summary>
    [ObservableProperty]
    public partial string LoadTestStatus { get; set; } = "";

    /// <summary>Velocità e latenze misurate (vuoto mentre il test è in corso).</summary>
    public ObservableCollection<string> LoadTestDetails { get; } = [];

    private LoadPhase? _loadTestPhase;
    private LoadTestReport? _loadTestReport;

    /// <summary>
    /// Test sotto carico: pinga router, provider e Internet mentre riempie la linea. Il comando non si può
    /// rilanciare finché è in corso (il pulsante resta disattivato).
    /// </summary>
    [RelayCommand]
    private async Task RunLoadTestAsync()
    {
        var targets = new Dictionary<LoadTestTarget, IPAddress>();
        if (IPAddress.TryParse(_lastSnapshot?.Path?.Gateway, out var gateway))
        {
            targets[LoadTestTarget.Router] = gateway;
        }

        if (IPAddress.TryParse(_lastSnapshot?.Path?.Isp, out var isp))
        {
            targets[LoadTestTarget.Provider] = isp;
        }

        targets[LoadTestTarget.Internet] = LoadTester.InternetTarget;

        _loadTestReport = null;
        IsLoadTestVisible = true;
        var progress = new Progress<LoadPhase>(phase =>
        {
            _loadTestPhase = phase;
            RenderLoadTest();
        });
        _loadTestReport = await LoadTester.RunAsync(targets, progress, CancellationToken.None);
        _loadTestPhase = null;
        RenderLoadTest();
    }

    [RelayCommand]
    private void DismissLoadTest() => IsLoadTestVisible = false;

    private void RenderLoadTest()
    {
        LoadTestDetails.Clear();
        if (_loadTestReport is not { } report)
        {
            LoadTestStatus = _loadTestPhase is { } phase ? Loc.T($"LoadTest_{phase}") : "";
            return;
        }

        var phaseName = report.WorstPhase?.ToString().ToLowerInvariant() ?? "";
        var verdict = report.Verdict == LoadVerdict.SevereBufferbloat && report.WorstIncreaseMs is null
            ? Loc.F("LoadTest_SevereBufferbloatLoss", phaseName)
            : Loc.F($"LoadTest_{report.Verdict}", phaseName, report.WorstIncreaseMs ?? 0);
        LoadTestStatus = report.Verdict is LoadVerdict.MildBufferbloat or LoadVerdict.SevereBufferbloat
            ? JoinSentences(verdict, Loc.T("LoadTest_BufferbloatFix"))
            : verdict;

        static string Speed(double? mbps) => mbps is { } v ? string.Format(Loc.Culture, "{0:0} Mbit/s", v) : "—";
        LoadTestDetails.Add(Loc.F("LoadTest_Speed", Speed(report.DownloadMbps), Speed(report.UploadMbps)));

        foreach (var target in report.Targets)
        {
            var name = target.Target == LoadTestTarget.Internet ? $"Internet ({LoadTester.InternetTarget})" : target.Target.ToString();
            LoadTestDetails.Add(Loc.F(
                "LoadTest_Target", name, FormatLoadLatency(target, LoadPhase.Idle), FormatLoadLatency(target, LoadPhase.Download),
                FormatLoadLatency(target, LoadPhase.Upload)));
        }
    }

    /// <summary>Es. "180 ms (+168)", con i ping persi se sono almeno il 5%.</summary>
    private static string FormatLoadLatency(TargetUnderLoad target, LoadPhase phase)
    {
        var latency = target.For(phase);
        var text = latency.MedianMs is not { } median ? Loc.T("LoadTest_NoReply")
            : phase != LoadPhase.Idle && target.IncreaseMs(phase) is { } increase
                ? string.Format(Loc.Culture, "{0:0} ms (+{1:0})", median, increase)
                : string.Format(Loc.Culture, "{0:0} ms", median);
        return latency.LossPercent >= 5 && latency.MedianMs is not null
            ? $"{text}, {Loc.F("LoadTest_Lost", latency.LossPercent)}"
            : text;
    }

    /// <summary>
    /// Fa scegliere all'utente dove salvare un file di testo (nome suggerito, contenuto) e lo scrive.
    /// Restituisce il percorso, o null se l'utente annulla. Lo imposta la finestra, che ha accesso ai dialoghi.
    /// </summary>
    public Func<string, string, Task<string?>>? SaveTextFile { get; set; }

    /// <summary>Crea il report degli ultimi <paramref name="days"/> giorni (0 = oggi) e lo fa salvare.</summary>
    [RelayCommand]
    private async Task ExportReportAsync(string days)
    {
        if (SaveTextFile is null)
        {
            return;
        }

        // "Ultimi 7 giorni" = oggi e i 6 giorni prima, da mezzanotte locale.
        var count = int.Parse(days, System.Globalization.CultureInfo.InvariantCulture);
        var date = DateTime.Today.AddDays(count == 0 ? 0 : -(count - 1));
        var from = new DateTimeOffset(date, TimeZoneInfo.Local.GetUtcOffset(date));
        try
        {
            var report = await _client.GetReportAsync(from, CancellationToken.None);
            var name = $"{Loc.T("Report_FileName")}-{DateTime.Now:yyyy-MM-dd}.txt";
            if (await SaveTextFile(name, ReportFormatter.Format(report)) is { } path)
            {
                NotificationService.Show(Loc.T("Report_Saved"), path);
            }
        }
        catch (Exception ex) when (ex is RpcException or IOException or TimeoutException or HttpRequestException)
        {
            NotificationService.Show(Loc.T("Report_Failed"), Loc.T("State_ServiceDown"));
        }
    }

    /// <summary>Passa dal tema chiaro allo scuro e viceversa, e ricorda la scelta.</summary>
    [RelayCommand]
    private void ToggleTheme()
    {
        if (Application.Current is not { } app)
        {
            return;
        }

        var dark = app.ActualThemeVariant != ThemeVariant.Dark;
        app.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        _settings = _settings with { Theme = dark ? "Dark" : "Light" };
        _settings.Save();
    }

    partial void OnSelectedChartKindChanged(string value)
    {
        RebuildChartLegend();
        RebuildChartSeries();
    }

    partial void OnSelectedChartMetricChanged(ChartMetric value) => RebuildChartSeries();

    partial void OnSelectedChartRangeChanged(ChartRange value) => _ = ReloadHistorySafeAsync();

    /// <summary>Loop principale: si collega, scarica lo storico e segue gli aggiornamenti; se cade, riprova.</summary>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        _summaryTimer.Start();
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await LoadHistoryAsync(cancellationToken);
                await RefreshSummaryAsync(cancellationToken);

                using var call = _client.WatchStatus(cancellationToken);
                await foreach (var snapshot in call.ResponseStream.ReadAllAsync(cancellationToken))
                {
                    await ApplyAsync(snapshot, cancellationToken);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex) when (ex is RpcException or IOException or TimeoutException or HttpRequestException)
            {
                SetDisconnected();
                ServiceUnreachable?.Invoke();
            }

            try
            {
                await Task.Delay(ReconnectDelay, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        _summaryTimer.Stop();
    }

    /// <summary>Riscrive nella lingua corrente tutti i testi costruiti nel codice.</summary>
    private void RefreshTexts()
    {
        foreach (var option in Ranges.Cast<ChartOption>().Concat(Metrics))
        {
            option.RefreshLabel();
        }

        foreach (var target in Targets)
        {
            target.RefreshTexts();
        }

        OnPropertyChanged(nameof(ThemeToggleTip));
        if (!IsServiceConnected)
        {
            SetDisconnected();
        }
        else if (_lastSnapshot is { } snapshot)
        {
            UpdateStatusTexts(snapshot);
        }

        if (_lastSummary is { } summary)
        {
            RenderSummary(summary);
        }

        if (HasAdapterAdvice)
        {
            RenderAdapterAdvice();
        }

        if (IsLoadTestVisible)
        {
            RenderLoadTest();
        }

        HourlyMap.RefreshTexts();
        Traffic.RefreshTexts();

        ChartRevision++; // etichette e date del grafico
        TrayStateChanged?.Invoke(State, IsServiceConnected);
    }

    private void RebuildChartLegend()
    {
        ChartLegend.Clear();
        foreach (var target in Targets.Where(t => t.Kind == SelectedChartKind))
        {
            ChartLegend.Add(target);
        }
    }

    private async Task LoadHistoryAsync(CancellationToken cancellationToken)
    {
        var request = ++_historyRequest;
        var range = SelectedChartRange;
        var response = await _client.GetHistoryAsync(DateTimeOffset.UtcNow - range.Window, range.Bucket, cancellationToken);
        if (request != _historyRequest)
        {
            return; // nel frattempo è stato scelto un altro intervallo
        }

        // Il servizio può aver allargato il bucket: i dati live vanno aggregati nello stesso modo.
        var bucket = response.Bucket?.ToTimeSpan() ?? range.Bucket;
        var series = new Dictionary<string, SeriesBuffer>();
        foreach (var b in response.Buckets)
        {
            GetOrAdd(series, b.Target, bucket).AddBucket(
                b.Start.ToDateTimeOffset(), b.Samples, b.Successes, b.AvgLatencyMs, b.JitterMs, b.JitterCount);
        }

        _series = series;
        _seriesBucket = bucket;
        _historyWatermark = response.LastSample?.ToDateTimeOffset();

        // Campioni live arrivati mentre la richiesta era in corso e non inclusi nello storico.
        foreach (var s in _recentSamples)
        {
            AddLiveSample(s);
        }

        RebuildChartSeries();
    }

    private async Task ReloadHistorySafeAsync()
    {
        if (!IsServiceConnected)
        {
            return; // il loop principale caricherà lo storico appena si ricollega
        }

        try
        {
            await LoadHistoryAsync(CancellationToken.None);
        }
        catch (Exception ex) when (ex is RpcException or IOException or TimeoutException or HttpRequestException)
        {
            // Il loop principale si accorgerà della disconnessione e riproverà.
        }
    }

    private async Task ApplyAsync(StatusSnapshot snapshot, CancellationToken cancellationToken)
    {
        _lastSnapshot = snapshot;
        IsServiceConnected = true;
        State = snapshot.State;
        StateBrush = Palette.ForState(snapshot.State);

        var now = DateTimeOffset.UtcNow;
        _recentSamples.RemoveAll(s => s.Timestamp.ToDateTimeOffset() < now - RecentSamplesWindow);
        foreach (var s in snapshot.Targets)
        {
            EnsureTarget(s).Update(s);
            _recentSamples.Add(s);
            AddLiveSample(s);
        }

        var statsWindow = snapshot.StatsWindow?.ToTimeSpan() ?? TimeSpan.Zero;
        foreach (var stats in snapshot.Stats)
        {
            if (_targetsByName.TryGetValue(stats.Target, out var target))
            {
                target.UpdateStats(stats, statsWindow);
            }
        }

        if (snapshot.Dns is { } dns)
        {
            foreach (var check in dns.Resolvers)
            {
                if (_targetsByName.TryGetValue(check.Target, out var target))
                {
                    target.UpdateDnsCheck(check);
                }
            }
        }

        foreach (var buffer in _series.Values)
        {
            buffer.Trim(now - SelectedChartRange.Window);
        }

        RebuildChartSeries();
        UpdateStatusTexts(snapshot);

        await HandleOutageTransitionAsync(snapshot, cancellationToken);
        TrayStateChanged?.Invoke(snapshot.State, true);
    }

    /// <summary>Testi della card dello stato: stato, dettaglio, percorso e DNS.</summary>
    private void UpdateStatusTexts(StatusSnapshot snapshot)
    {
        // Lo stato dipende solo dai target su Internet: router e provider servono a localizzare i guasti.
        var internet = snapshot.Targets.Where(t => t.Target is not (PathTargetGateway or PathTargetIsp)).ToList();
        var failing = internet.Count(t => !t.Success);
        (StateText, StateDetail) = snapshot.State switch
        {
            ConnectionState.Online => (Loc.T("State_Online"), Loc.F("State_OnlineDetail", internet.Count)),
            ConnectionState.Degraded => (Loc.T("State_Degraded"), failing > 0
                ? Loc.F("State_DegradedFailing", failing, internet.Count)
                : Loc.T("State_HighLatency")),
            ConnectionState.Offline => (Loc.T("State_Offline"), JoinSentences(
                snapshot.ActiveOutage is { } o
                    ? Loc.F("State_NoResponseSince", FormatTime(o.Start.ToDateTimeOffset()))
                    : Loc.T("State_NoCheckSucceeded"),
                DescribeFault(snapshot.Fault))),
            _ => (Loc.T("State_Waiting"), ""),
        };

        PathText = DescribePath(snapshot.Path);
        (DnsText, IsDnsIntercepted) = DescribeDns(snapshot.Dns);
    }

    private async Task HandleOutageTransitionAsync(StatusSnapshot snapshot, CancellationToken cancellationToken)
    {
        var currentId = snapshot.ActiveOutage?.Id;
        var previousId = _activeOutageId;
        var hadBaseline = _hasBaseline;
        _activeOutageId = currentId;
        _hasBaseline = true;

        if (currentId == previousId)
        {
            return;
        }

        // Al primo snapshot (app appena aperta) aggiorna solo lo stato, senza notificare.
        if (hadBaseline && currentId is not null)
        {
            var outage = snapshot.ActiveOutage!;
            NotificationService.Show(
                Loc.T("Notify_Lost"),
                JoinSentences(
                    Loc.F("State_NoResponseSince", FormatTime(outage.Start.ToDateTimeOffset())),
                    DescribeFault(outage.Cause)));
        }

        var summary = await RefreshSummaryAsync(cancellationToken);

        if (hadBaseline && previousId is not null && currentId is null)
        {
            var ended = summary.Outages.FirstOrDefault(o => o.Id == previousId);
            var duration = ended?.End is { } end ? end.ToDateTimeOffset() - ended.Start.ToDateTimeOffset() : (TimeSpan?)null;
            NotificationService.Show(
                Loc.T("Notify_Restored"),
                duration is { } d ? Loc.F("Notify_RestoredAfter", FormatDuration(d)) : Loc.T("Notify_Back"));
        }
    }

    private async Task RefreshSummarySafeAsync()
    {
        if (!IsServiceConnected)
        {
            return;
        }

        try
        {
            await RefreshSummaryAsync(CancellationToken.None);
        }
        catch (Exception ex) when (ex is RpcException or IOException or TimeoutException or HttpRequestException)
        {
            // Il loop principale si accorgerà della disconnessione e riproverà.
        }
    }

    private async Task<DailySummary> RefreshSummaryAsync(CancellationToken cancellationToken)
    {
        var summary = await _client.GetDailySummaryAsync(cancellationToken);
        _lastSummary = summary;
        RenderSummary(summary);
        return summary;
    }

    private void RenderSummary(DailySummary summary)
    {
        UptimeText = string.Format(Loc.Culture, "{0:0.00}%", summary.UptimePercent);
        DowntimeText = summary.Outages.Count == 0
            ? Loc.T("Summary_NoOutages")
            : Loc.F("Summary_Outages", summary.Outages.Count, FormatDuration(summary.Downtime.ToTimeSpan()));

        var now = DateTimeOffset.UtcNow;
        Outages.Clear();
        foreach (var o in summary.Outages.Reverse())
        {
            var start = o.Start.ToDateTimeOffset();
            var end = o.End?.ToDateTimeOffset();
            Outages.Add(new OutageItem(
                FormatTime(start),
                end is null ? Loc.F("Outage_Ongoing", FormatDuration(now - start)) : FormatDuration(end.Value - start),
                end is null,
                ShortFault(o.Cause)));
        }

        HasNoOutages = Outages.Count == 0;
    }

    private void SetDisconnected()
    {
        IsServiceConnected = false;
        State = ConnectionState.Unknown;
        StateBrush = Palette.Unknown;
        StateText = Loc.T("State_ServiceDown");
        StateDetail = Loc.T("State_ServiceDownDetail");
        _hasBaseline = false;
        TrayStateChanged?.Invoke(ConnectionState.Unknown, false);
    }

    private TargetViewModel EnsureTarget(Sample s)
    {
        if (!_targetsByName.TryGetValue(s.Target, out var target))
        {
            target = new TargetViewModel(s.Target, s.Kind, Palette.ForSeries(_targetsByName.Count));
            target.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(TargetViewModel.IsShownInChart))
                {
                    RebuildChartSeries();
                }
            };
            _targetsByName[s.Target] = target;
            Targets.Add(target);
            RebuildChartLegend();
        }

        return target;
    }

    private void AddLiveSample(Sample s)
    {
        var time = s.Timestamp.ToDateTimeOffset();
        if (time <= _historyWatermark)
        {
            return; // già contato nello storico
        }

        GetOrAdd(_series, s.Target, _seriesBucket).AddSample(time, s.Success ? s.LatencyMs : null);
    }

    private static SeriesBuffer GetOrAdd(Dictionary<string, SeriesBuffer> series, string target, TimeSpan bucket)
    {
        if (!series.TryGetValue(target, out var buffer))
        {
            buffer = new SeriesBuffer(bucket);
            series[target] = buffer;
        }

        return buffer;
    }

    private void RebuildChartSeries()
    {
        var metric = SelectedChartMetric.Kind;
        var displayBucket = metric == ChartMetricKind.Latency
            ? _seriesBucket
            : TimeSpan.FromTicks(Math.Max(_seriesBucket.Ticks, SelectedChartRange.StatsBucket.Ticks));

        // Oltre questa distanza due punti non vengono uniti (dati mancanti): 2,5 punti, ma almeno 15 s.
        ChartGapThreshold = TimeSpan.FromTicks(Math.Max(displayBucket.Ticks * 5 / 2, TimeSpan.FromSeconds(15).Ticks));
        ChartSeries = Targets
            .Where(t => t.Kind == SelectedChartKind && t.IsShownInChart && _series.ContainsKey(t.Name))
            .Select(t => new ChartSeries(t.Name, t.SeriesBrush, _series[t.Name].ToPoints(metric, displayBucket)))
            .ToArray();
        ChartRevision++;
    }
}
