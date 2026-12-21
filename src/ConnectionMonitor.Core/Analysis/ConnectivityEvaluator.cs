using ConnectionMonitor.Core.Configuration;
using ConnectionMonitor.Core.Probing;

namespace ConnectionMonitor.Core.Analysis;

/// <summary>Cambio di stato di un outage prodotto da un ciclo.</summary>
public abstract record OutageTransition
{
    /// <summary>L'outage è iniziato a <paramref name="Start"/> (il primo ciclo offline della serie).</summary>
    public sealed record Started(DateTimeOffset Start, FaultLocation Cause) : OutageTransition;

    /// <summary>La connessione è tornata a <paramref name="End"/> (il primo ciclo online della serie).</summary>
    public sealed record Ended(DateTimeOffset End) : OutageTransition;
}

/// <param name="Fault">Dove si trova probabilmente il guasto; <see cref="FaultLocation.Unknown"/> se non offline.</param>
public sealed record Evaluation(
    ConnectionState State, bool InOutage, OutageTransition? Transition, FaultLocation Fault = FaultLocation.Unknown);

/// <summary>
/// Trasforma i risultati di ogni ciclo in uno stato della connessione e rileva gli outage.
/// Lo stato dipende solo dai target su Internet: router e provider servono a capire <i>dove</i> si trova
/// un guasto, non se c'è (un router che ignora i ping non deve far sembrare degradata la connessione).
/// Un singolo ciclo fallito non basta: servono <see cref="MonitorOptions.OutageThreshold"/> cicli
/// consecutivi offline per aprire un outage e <see cref="MonitorOptions.RecoveryThreshold"/> cicli
/// consecutivi non offline per chiuderlo. Questo evita falsi allarmi su un pacchetto perso.
/// Non thread-safe: va chiamato da un solo ciclo alla volta.
/// </summary>
public sealed class ConnectivityEvaluator(MonitorOptions options)
{
    private bool _inOutage;
    private int _streak;
    private DateTimeOffset _streakStart;

    /// <param name="roles">Ruolo di ogni target per nome; i target assenti sono considerati su Internet.</param>
    public Evaluation Evaluate(
        IReadOnlyCollection<ProbeResult> results,
        DateTimeOffset cycleTime,
        IReadOnlyDictionary<string, TargetRole>? roles = null)
    {
        TargetRole RoleOf(ProbeResult r) => roles?.GetValueOrDefault(r.TargetName) ?? TargetRole.Internet;

        var internet = results.Where(r => RoleOf(r) == TargetRole.Internet).ToList();
        var state = Classify(internet);
        var isOffline = state == ConnectionState.Offline;
        var fault = isOffline && options.DiscoverNetworkPath
            ? Locate(
                results.FirstOrDefault(r => RoleOf(r) == TargetRole.Gateway),
                results.FirstOrDefault(r => RoleOf(r) == TargetRole.Isp))
            : FaultLocation.Unknown;

        // Conta i cicli consecutivi nella direzione opposta allo stato attuale dell'outage.
        var countsTowardChange = _inOutage ? !isOffline : isOffline;
        if (!countsTowardChange)
        {
            _streak = 0;
            return new Evaluation(state, _inOutage, null, fault);
        }

        if (_streak == 0)
        {
            _streakStart = cycleTime;
        }

        _streak++;

        var threshold = _inOutage ? options.RecoveryThreshold : options.OutageThreshold;
        if (_streak < threshold)
        {
            return new Evaluation(state, _inOutage, null, fault);
        }

        _inOutage = !_inOutage;
        _streak = 0;
        OutageTransition transition = _inOutage
            ? new OutageTransition.Started(_streakStart, fault)
            : new OutageTransition.Ended(_streakStart);
        return new Evaluation(state, _inOutage, transition, fault);
    }

    /// <summary>Con Internet irraggiungibile: il guasto è nel primo tratto del percorso che non risponde.</summary>
    public static FaultLocation Locate(ProbeResult? gateway, ProbeResult? isp) =>
        (gateway, isp) switch
        {
            // Router sconosciuto (nessuna rete, es. Wi-Fi scollegato) o che non risponde.
            (null, _) or ({ Success: false }, _) => FaultLocation.LocalNetwork,
            // Router ok: se il provider non risponde, o non lo conosciamo, il problema è da lì in poi.
            (_, null) or (_, { Success: false }) => FaultLocation.Isp,
            _ => FaultLocation.Internet,
        };

    private ConnectionState Classify(IReadOnlyCollection<ProbeResult> results)
    {
        if (results.Count == 0)
        {
            return ConnectionState.Unknown;
        }

        var failures = results.Count(r => !r.Success);
        if (failures == results.Count)
        {
            return ConnectionState.Offline;
        }

        var highLatency = results.Any(r =>
            r.Kind == ProbeKind.Icmp && r.Success && r.LatencyMs > options.HighLatencyMs);

        return failures > 0 || highLatency ? ConnectionState.Degraded : ConnectionState.Online;
    }
}
