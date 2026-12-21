using ConnectionMonitor.Service.Ipc;

namespace ConnectionMonitor.Service;

/// <summary>
/// Il servizio lavora solo per l'app: se per un minuto nessuna app è collegata, si ferma da solo. Normalmente lo
/// ferma l'app quando si esce; questo copre i casi in cui non ci riesce (app chiusa a forza o andata in crash).
/// </summary>
public sealed partial class ClientWatchdog(
    StatusHub hub, IHostApplicationLifetime lifetime, TimeProvider time, ILogger<ClientWatchdog> logger) : BackgroundService
{
    private static readonly TimeSpan IdleLimit = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(10);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Anche all'avvio c'è un minuto di tempo perché l'app si colleghi.
        var lastClientSeen = time.GetUtcNow();
        using var timer = new PeriodicTimer(CheckInterval, time);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            var now = time.GetUtcNow();
            if (hub.SubscriberCount > 0)
            {
                lastClientSeen = now;
            }
            else if (now - lastClientSeen >= IdleLimit)
            {
                LogStoppingWithoutClients(IdleLimit);
                lifetime.StopApplication();
                return;
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Nessuna app collegata da {Idle}: il servizio si ferma")]
    private partial void LogStoppingWithoutClients(TimeSpan idle);
}
