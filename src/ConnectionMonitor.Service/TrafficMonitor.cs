using System.Diagnostics;
using System.Net;
using ConnectionMonitor.Core.Configuration;
using ConnectionMonitor.Core.Storage;
using ConnectionMonitor.Core.Traffic;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Session;
using Microsoft.Extensions.Options;

namespace ConnectionMonitor.Service;

public enum TrafficAvailability
{
    Starting,
    Running,

    /// <summary>Leggere gli eventi di rete di Windows richiede i permessi di sistema (servizio installato).</summary>
    NotElevated,
    Failed,

    /// <summary>Spento da configurazione (Monitor:TrafficPerProcess = false).</summary>
    Disabled,
}

/// <summary>
/// Traffico per programma, dagli eventi del provider ETW "Microsoft-Windows-Kernel-Network": per ogni pacchetto
/// TCP/UDP inviato o ricevuto Windows indica il processo e la dimensione. Il traffico verso il PC stesso
/// (loopback) è escluso. I minuti finiti vengono salvati nello storico.
/// </summary>
public sealed partial class TrafficMonitor(
    ITrafficStore store, IOptions<MonitorOptions> options, TimeProvider time, ILogger<TrafficMonitor> logger)
    : BackgroundService
{
    private const string SessionName = "ConnectionMonitor-Network";
    private const string ProviderName = "Microsoft-Windows-Kernel-Network";

    private static readonly TimeSpan FlushInterval = TimeSpan.FromSeconds(10);

    /// <summary>Id degli eventi: dati inviati/ricevuti, TCP e UDP, IPv4 e IPv6.</summary>
    private static readonly HashSet<int> SendEvents = [10, 26, 42, 58];
    private static readonly HashSet<int> ReceiveEvents = [11, 27, 43, 59];

    private readonly Dictionary<int, string> _processNames = [];
    private volatile TrafficAvailability _availability = TrafficAvailability.Starting;
    private Guid _provider;
    private long _decodedEvents;

    public TrafficMeter Meter { get; } = new();

    public TrafficAvailability Availability => _availability;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.TrafficPerProcess)
        {
            _availability = TrafficAvailability.Disabled;
            LogDisabled();
            return;
        }

        TraceEventSession session;
        try
        {
            if (TraceEventSession.IsElevated() != true)
            {
                _availability = TrafficAvailability.NotElevated;
                LogNotElevated();
                return;
            }

            // Se una sessione con questo nome è rimasta aperta (servizio chiuso male), viene sostituita.
            _provider = TraceEventProviders.GetProviderGuidByName(ProviderName);
            session = new TraceEventSession(SessionName) { StopOnDispose = true };
            session.EnableProvider(_provider);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            _availability = TrafficAvailability.Failed;
            LogStartFailed(ex);
            return;
        }

        using (session)
        {
            // Provider di Windows con manifest registrato: il parser "Registered" ne decodifica i campi.
            new RegisteredTraceEventParser(session.Source).All += OnEvent;

            // Process() blocca finché la sessione non viene chiusa: gira su un thread suo.
            var reader = Task.Factory.StartNew(() => session.Source.Process(), TaskCreationOptions.LongRunning);
            _availability = TrafficAvailability.Running;
            try
            {
                using var timer = new PeriodicTimer(FlushInterval, time);
                var checkedEvents = false;
                while (await timer.WaitForNextTickAsync(stoppingToken))
                {
                    if (!checkedEvents)
                    {
                        // Con la rete attiva qualche pacchetto passa sempre: se non ne arriva nessuno, la lettura
                        // degli eventi non funziona (lo si scrive nel log per poterlo capire).
                        checkedEvents = true;
                        LogFirstCheck(Interlocked.Read(ref _decodedEvents));
                    }

                    await SaveAsync(Meter.TakeCompletedMinutes(time.GetUtcNow()), stoppingToken);
                    lock (_processNames)
                    {
                        // Gli id dei processi vengono riusati: ogni tanto i nomi si rileggono.
                        _processNames.Clear();
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                // Chiusura del servizio.
            }
            finally
            {
                session.Stop();
                await reader.ConfigureAwait(false);
                await SaveAsync(Meter.TakeAll(), CancellationToken.None);
            }
        }
    }

    private void OnEvent(TraceEvent e)
    {
        var id = (int)e.ID;
        var isSend = SendEvents.Contains(id);
        if ((!isSend && !ReceiveEvents.Contains(id)) || e.ProviderGuid != _provider)
        {
            return;
        }

        if (IsLoopback(e.PayloadByName("daddr")) || IsLoopback(e.PayloadByName("saddr")))
        {
            return;
        }

        if (e.PayloadByName("size") is not { } sizeValue || e.PayloadByName("PID") is not { } pidValue)
        {
            return;
        }

        var size = Convert.ToInt64(sizeValue, System.Globalization.CultureInfo.InvariantCulture);
        var pid = Convert.ToInt32(pidValue, System.Globalization.CultureInfo.InvariantCulture);
        Meter.Record(time.GetUtcNow(), NameOf(pid), isSend ? 0 : size, isSend ? size : 0);
        Interlocked.Increment(ref _decodedEvents);
    }

    private string NameOf(int pid)
    {
        lock (_processNames)
        {
            if (_processNames.TryGetValue(pid, out var name))
            {
                return name;
            }

            // Elenco di tutti i processi in una volta sola, come fa Gestione attività: GetProcessById aprirebbe un
            // handle al processo, e gli anti-cheat dei giochi (es. Easy Anti-Cheat di Fortnite) controllano chi
            // apre handle al gioco.
            foreach (var process in Process.GetProcesses())
            {
                using (process)
                {
                    _processNames.TryAdd(process.Id, process.Id is 0 or 4 ? "System" : process.ProcessName);
                }
            }

            _processNames.TryAdd(pid, $"PID {pid}"); // processo già terminato
            return _processNames[pid];
        }
    }

    private static bool IsLoopback(object? address) => address switch
    {
        IPAddress ip => IPAddress.IsLoopback(ip),
        string text => IPAddress.TryParse(text, out var ip) && IPAddress.IsLoopback(ip),
        _ => false,
    };

    private async Task SaveAsync(IReadOnlyList<ProcessMinute> minutes, CancellationToken cancellationToken)
    {
        try
        {
            await store.SaveTrafficAsync(minutes, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogSaveFailed(ex);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Traffico per programma non disponibile: servono i permessi di sistema (servizio installato)")]
    private partial void LogNotElevated();

    [LoggerMessage(Level = LogLevel.Information, Message = "Traffico per programma disattivato (Monitor:TrafficPerProcess)")]
    private partial void LogDisabled();

    [LoggerMessage(Level = LogLevel.Information, Message = "Traffico per programma: {Count} pacchetti letti nei primi secondi")]
    private partial void LogFirstCheck(long count);

    [LoggerMessage(Level = LogLevel.Error, Message = "Impossibile leggere il traffico per programma")]
    private partial void LogStartFailed(Exception ex);

    [LoggerMessage(Level = LogLevel.Error, Message = "Errore nel salvataggio del traffico per programma")]
    private partial void LogSaveFailed(Exception ex);
}
