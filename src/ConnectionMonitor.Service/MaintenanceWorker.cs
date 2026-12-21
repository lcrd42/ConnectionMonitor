using ConnectionMonitor.Core.Storage;

namespace ConnectionMonitor.Service;

/// <summary>Ogni minuto aggrega i dati grezzi e applica la retention.</summary>
public sealed partial class MaintenanceWorker(
    IProbeResultStore store,
    TimeProvider time,
    ILogger<MaintenanceWorker> logger) : BackgroundService
{
    private static readonly TimeSpan Period = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // InitializeAsync è idempotente e thread-safe: lo chiamiamo anche qui per non dipendere
        // dall'ordine di avvio dei worker.
        await store.InitializeAsync(stoppingToken);

        using var timer = new PeriodicTimer(Period, time);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await store.RunMaintenanceAsync(time.GetUtcNow(), stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogMaintenanceError(ex);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Errore nella manutenzione del database")]
    private partial void LogMaintenanceError(Exception ex);
}
