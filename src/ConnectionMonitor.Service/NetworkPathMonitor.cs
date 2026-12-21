using System.Net.NetworkInformation;
using ConnectionMonitor.Core.Configuration;
using ConnectionMonitor.Core.Probing;
using ConnectionMonitor.Probes;
using Microsoft.Extensions.Options;

namespace ConnectionMonitor.Service;

/// <summary>
/// Tiene aggiornato il percorso verso Internet (router e primo nodo del provider): all'avvio, ogni
/// <see cref="MonitorOptions.PathRefreshInterval"/> e quando Windows segnala un cambio di rete.
/// Se una scoperta non trova qualcosa (es. rete caduta) conserva l'ultimo valore noto: così durante un
/// guasto si continua a controllare il router di prima, ed è proprio lì che si vede il problema.
/// </summary>
public sealed partial class NetworkPathMonitor : BackgroundService
{
    /// <summary>Attesa dopo un cambio di rete, perché indirizzi e route si assestino.</summary>
    private static readonly TimeSpan NetworkChangeDelay = TimeSpan.FromSeconds(5);

    private readonly MonitorOptions _options;
    private readonly TimeProvider _time;
    private readonly NetworkPathDiscovery _discovery = new(hopTimeout: TimeSpan.FromSeconds(1));
    private readonly DnsInterceptionDetector _dnsDetector = new(timeout: TimeSpan.FromSeconds(1.5));
    private readonly ILogger<NetworkPathMonitor> _logger;
    private readonly SemaphoreSlim _networkChanged = new(0, 1);
    private volatile NetworkPath _path = NetworkPath.Empty;
    private volatile DnsInterceptionReport? _dnsReport;

    public NetworkPathMonitor(IOptions<MonitorOptions> options, TimeProvider time, ILogger<NetworkPathMonitor> logger)
    {
        _options = options.Value;
        _time = time;
        _logger = logger;
        if (_options.DiscoverNetworkPath)
        {
            // Il router si trova subito e senza traffico: è disponibile già dal primo ciclo di sonde.
            _path = new NetworkPath(NetworkPathDiscovery.FindGateway(), null, null);
        }
    }

    public NetworkPath Path => _path;

    /// <summary>Ultimo controllo del DNS intercettato, null finché non ne è stato fatto uno.</summary>
    public DnsInterceptionReport? DnsReport => _dnsReport;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.DiscoverNetworkPath && !_options.CheckDnsInterception)
        {
            return;
        }

        NetworkChange.NetworkAddressChanged += OnNetworkAddressChanged;
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    if (_options.DiscoverNetworkPath)
                    {
                        await RefreshAsync(stoppingToken);
                    }

                    if (_options.CheckDnsInterception)
                    {
                        await CheckDnsAsync(stoppingToken);
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // Un errore di rete imprevisto non deve fermare i controlli successivi.
                    LogRefreshError(ex);
                }

                // Aspetta il prossimo giro o un cambio di rete, quello che arriva prima.
                if (await _networkChanged.WaitAsync(_options.PathRefreshInterval, stoppingToken))
                {
                    await Task.Delay(NetworkChangeDelay, stoppingToken);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // arresto del servizio
        }
        finally
        {
            NetworkChange.NetworkAddressChanged -= OnNetworkAddressChanged;
        }
    }

    private async Task RefreshAsync(CancellationToken cancellationToken)
    {
        var found = await _discovery.DiscoverAsync(cancellationToken);
        var previous = _path;

        // Su un'altra rete (router diverso) il vecchio nodo del provider non vale più.
        var otherNetwork = found.Gateway is not null && !found.Gateway.Equals(previous.Gateway);
        var keepIsp = found.Isp is null && !otherNetwork;
        var updated = new NetworkPath(
            found.Gateway ?? previous.Gateway,
            keepIsp ? previous.Isp : found.Isp,
            keepIsp ? previous.IspHop : found.IspHop);

        _path = updated;
        if (!Equals(updated.Gateway, previous.Gateway) || !Equals(updated.Isp, previous.Isp))
        {
            LogPathChanged(updated.Gateway?.ToString() ?? "?", updated.Isp?.ToString() ?? "?", updated.IspHop);
        }
    }

    private async Task CheckDnsAsync(CancellationToken cancellationToken)
    {
        var dnsTargets = _options.Targets.Where(t => t.Kind == ProbeKind.Dns);
        var report = await _dnsDetector.CheckAsync(dnsTargets, _time.GetUtcNow(), cancellationToken);

        // Senza nessuna risposta la rete è probabilmente giù: il controllo non dice nulla, si tiene il precedente.
        if (!report.BogonRedirected && report.Resolvers.All(r => r.AnswerHop is null) && _dnsReport is not null)
        {
            return;
        }

        var previous = _dnsReport;
        _dnsReport = report;
        if (previous is null
            || previous.BogonRedirected != report.BogonRedirected
            || previous.AnyResolverIntercepted != report.AnyResolverIntercepted)
        {
            var intercepted = report.Resolvers.Where(r => r.Intercepted).Select(r => $"{r.TargetName} da {r.InterceptorAddress ?? "?"}");
            LogDnsCheck(report.BogonRedirected, report.BogonResolver ?? "-", string.Join(", ", intercepted) is { Length: > 0 } s ? s : "nessuno");
        }
    }

    private void OnNetworkAddressChanged(object? sender, EventArgs e)
    {
        // Più eventi ravvicinati valgono come uno solo: il semaforo ha al massimo un permesso.
        try
        {
            _networkChanged.Release();
        }
        catch (SemaphoreFullException)
        {
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Percorso di rete: router {Gateway}, provider {Isp} (hop {Hop})")]
    private partial void LogPathChanged(string gateway, string isp, int? hop);

    [LoggerMessage(Level = LogLevel.Information,
        Message = "DNS: query verso server inesistenti deviate = {BogonRedirected} (risolte da {BogonResolver}); resolver intercettati: {Intercepted}")]
    private partial void LogDnsCheck(bool bogonRedirected, string bogonResolver, string intercepted);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Errore nell'aggiornamento di percorso di rete o controllo DNS")]
    private partial void LogRefreshError(Exception ex);
}
