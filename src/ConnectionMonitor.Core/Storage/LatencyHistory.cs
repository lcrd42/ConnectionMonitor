using ConnectionMonitor.Core.Probing;

namespace ConnectionMonitor.Core.Storage;

/// <summary>
/// Campioni di un target aggregati in un intervallo di tempo che parte da <see cref="Start"/>.
/// <see cref="AvgLatencyMs"/> è la media delle sole sonde riuscite (null se sono fallite tutte).
/// <see cref="JitterMs"/> è la media delle |differenze| tra sonde consecutive riuscite, calcolata su
/// <see cref="JitterCount"/> coppie (null se nessuna): il conteggio serve per unire bucket parziali.
/// </summary>
public sealed record LatencyBucket(
    string TargetName,
    ProbeKind Kind,
    DateTimeOffset Start,
    int Samples,
    int Successes,
    double? AvgLatencyMs,
    double? JitterMs = null,
    int JitterCount = 0)
{
    public int Failures => Samples - Successes;
}

/// <summary>Statistiche di un target su un periodo (vedi <see cref="IProbeResultStore.GetPeriodStatsAsync"/>).</summary>
/// <param name="AvgPhases">Solo HTTP, e solo dai dati grezzi: per periodi più vecchi della loro retention manca.</param>
public sealed record TargetPeriodStats(
    string TargetName,
    ProbeKind Kind,
    int Samples,
    int Successes,
    double? AvgLatencyMs,
    double? MinLatencyMs,
    double? MaxLatencyMs,
    double? JitterMs,
    HttpPhases? AvgPhases)
{
    public int Failures => Samples - Successes;
}

/// <param name="MonitoredTime">Tempo in cui il servizio ha raccolto dati (minuti con almeno un campione).</param>
public sealed record PeriodStats(IReadOnlyList<TargetPeriodStats> Targets, TimeSpan MonitoredTime);

/// <summary>
/// Storico aggregato. <see cref="LastSampleTime"/> è il campione più recente incluso: i campioni live
/// successivi vanno aggiunti, quelli precedenti o uguali sono già contati.
/// </summary>
public sealed record LatencyHistory(IReadOnlyList<LatencyBucket> Buckets, DateTimeOffset? LastSampleTime);
