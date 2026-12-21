using ConnectionMonitor.Core.Analysis;
using ConnectionMonitor.Core.Configuration;
using ConnectionMonitor.Core.Probing;
using ConnectionMonitor.Core.Storage;
using ConnectionMonitor.Service.Ipc;
using Microsoft.Extensions.Options;

namespace ConnectionMonitor.Service;

/// <summary>
/// A ogni intervallo: esegue le sonde, valuta lo stato della connessione, registra risultati e outage,
/// e pubblica lo stato ai client collegati.
/// </summary>
public sealed partial class MonitorWorker(
    ProbeRunner runner,
    ConnectivityEvaluator evaluator,
    IProbeResultStore store,
    StatusHub hub,
    NetworkPathMonitor pathMonitor,
    IOptions<MonitorOptions> options,
    TimeProvider time,
    ILogger<MonitorWorker> logger) : BackgroundService
{
    /// <summary>
    /// Ogni quanto salvare i campioni. Ogni salvataggio riscrive pagine intere del database, quindi
    /// salvare un ciclo alla volta (ogni 2 s) costava circa 14 volte le scritture su disco. L'app riceve i
    /// campioni live in diretta e tiene gli ultimi 2 minuti per coprire quelli non ancora salvati.
    /// </summary>
    private static readonly TimeSpan SaveInterval = TimeSpan.FromSeconds(30);

    private readonly RollingStatistics _statistics = new(options.Value.StatsWindow);
    private readonly List<ProbeResult> _unsaved = [];
    private DateTimeOffset _lastSave;
    private Outage? _activeOutage;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        await store.InitializeAsync(stoppingToken);
        await store.CloseDanglingOutagesAsync(stoppingToken);

        // Riparte dagli ultimi minuti salvati, così dopo un riavvio le statistiche non ricominciano da zero.
        var now = time.GetUtcNow();
        _statistics.Add(await store.GetResultsAsync(now - _statistics.Window, stoppingToken), now);

        LogStarted(settings.Targets.Count, settings.Interval);
        _lastSave = now;

        try
        {
            using var timer = new PeriodicTimer(settings.Interval, time);
            do
            {
                try
                {
                    // Router e provider prima dei target configurati: l'ordine segue il percorso verso Internet.
                    var path = pathMonitor.Path;
                    await RunCycleAsync([.. path.ToTargets(), .. settings.Targets], path, stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // Un errore (es. DB bloccato) non deve fermare il monitoraggio.
                    LogCycleError(ex);
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        finally
        {
            // Alla chiusura del servizio salva i campioni rimasti in memoria.
            await SaveUnsavedAsync(CancellationToken.None);
        }
    }

    private async Task SaveUnsavedAsync(CancellationToken cancellationToken)
    {
        _lastSave = time.GetUtcNow();
        if (_unsaved.Count == 0)
        {
            return;
        }

        // Se il salvataggio fallisce i campioni restano in memoria e si riprova al giro successivo.
        await store.SaveAsync(_unsaved, cancellationToken);
        _unsaved.Clear();
    }

    private async Task RunCycleAsync(IReadOnlyList<ProbeTarget> targets, NetworkPath path, CancellationToken stoppingToken)
    {
        var cycleTime = time.GetUtcNow();
        var results = await runner.RunCycleAsync(targets, stoppingToken);
        var roles = targets.ToDictionary(t => t.Name, t => t.Role);
        var evaluation = evaluator.Evaluate(results, cycleTime, roles);

        _unsaved.AddRange(results);
        if (cycleTime - _lastSave >= SaveInterval)
        {
            await SaveUnsavedAsync(stoppingToken);
        }

        _statistics.Add(results, cycleTime);

        switch (evaluation.Transition)
        {
            case OutageTransition.Started started:
                var id = await store.StartOutageAsync(started.Start, started.Cause, stoppingToken);
                _activeOutage = new Outage(id, started.Start, null, started.Cause);
                LogOutageStarted(started.Start.ToLocalTime(), started.Cause);
                break;

            case OutageTransition.Ended ended when _activeOutage is not null:
                await store.EndOutageAsync(_activeOutage.Id, ended.End, stoppingToken);
                LogOutageEnded(ended.End - _activeOutage.Start);
                _activeOutage = null;
                break;
        }

        hub.Publish(ProtoMapper.ToSnapshot(cycleTime, evaluation, results, _activeOutage, _statistics, path, pathMonitor.DnsReport));

        foreach (var r in results)
        {
            if (r.Success)
            {
                LogProbeOk(r.TargetName, r.LatencyMs);
            }
            else
            {
                LogProbeFailed(r.TargetName, r.Error);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Monitoraggio avviato: {TargetCount} target ogni {Interval}")]
    private partial void LogStarted(int targetCount, TimeSpan interval);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Target}: {LatencyMs:F1} ms")]
    private partial void LogProbeOk(string target, double? latencyMs);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Target}: fallito ({Error})")]
    private partial void LogProbeFailed(string target, string? error);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Connessione persa dalle {Start} (guasto: {Cause})")]
    private partial void LogOutageStarted(DateTimeOffset start, FaultLocation cause);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Connessione ripristinata dopo {Duration}")]
    private partial void LogOutageEnded(TimeSpan duration);

    [LoggerMessage(Level = LogLevel.Error, Message = "Errore nel ciclo di monitoraggio")]
    private partial void LogCycleError(Exception ex);
}
