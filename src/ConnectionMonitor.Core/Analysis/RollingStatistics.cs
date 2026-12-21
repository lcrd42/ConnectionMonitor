using ConnectionMonitor.Core.Probing;

namespace ConnectionMonitor.Core.Analysis;

/// <summary>Statistiche di un target sulla finestra recente.</summary>
/// <param name="JitterMs">
/// Variazione media della latenza tra due sonde consecutive riuscite (|Δ| medio, come RFC 3550 ma senza
/// smorzamento). Null se non ci sono almeno due sonde riuscite consecutive.
/// </param>
/// <param name="AvgPhases">Solo target HTTP: media di ogni fase sulle sonde riuscite.</param>
public sealed record TargetStats(
    string TargetName, int Samples, int Failures, double? AvgLatencyMs, double? JitterMs, HttpPhases? AvgPhases = null)
{
    public double LossPercent => Samples == 0 ? 0 : 100.0 * Failures / Samples;
}

/// <summary>
/// Tiene gli ultimi risultati di ogni target entro una finestra di tempo e ne calcola perdita, media e jitter.
/// Non è thread-safe: va usata da un solo chiamante (il ciclo di monitoraggio).
/// </summary>
public sealed class RollingStatistics(TimeSpan window)
{
    private readonly Dictionary<string, Queue<ProbeResult>> _byTarget = [];

    public TimeSpan Window { get; } = window;

    /// <summary>Aggiunge risultati (in ordine cronologico) e scarta quelli più vecchi di <c>now - Window</c>.</summary>
    public void Add(IEnumerable<ProbeResult> results, DateTimeOffset now)
    {
        foreach (var r in results)
        {
            if (!_byTarget.TryGetValue(r.TargetName, out var queue))
            {
                queue = new Queue<ProbeResult>();
                _byTarget[r.TargetName] = queue;
            }

            queue.Enqueue(r);
        }

        var cutoff = now - Window;
        foreach (var (name, queue) in _byTarget)
        {
            while (queue.TryPeek(out var oldest) && oldest.Timestamp < cutoff)
            {
                queue.Dequeue();
            }

            if (queue.Count == 0)
            {
                _byTarget.Remove(name); // target rimosso dalla configurazione
            }
        }
    }

    public TargetStats? Get(string targetName) =>
        _byTarget.TryGetValue(targetName, out var queue) ? Compute(targetName, queue) : null;

    public IReadOnlyList<TargetStats> GetAll() => _byTarget.Select(kv => Compute(kv.Key, kv.Value)).ToList();

    private static TargetStats Compute(string targetName, IEnumerable<ProbeResult> results)
    {
        var samples = 0;
        var failures = 0;
        var latencySum = 0.0;
        var latencyCount = 0;
        var deltaSum = 0.0;
        var deltaCount = 0;
        double? previous = null;
        double dnsSum = 0, connectSum = 0, tlsSum = 0, responseSum = 0;
        var phaseCount = 0;

        foreach (var r in results)
        {
            samples++;
            if (r.Phases is { } p)
            {
                dnsSum += p.DnsMs;
                connectSum += p.ConnectMs;
                tlsSum += p.TlsMs;
                responseSum += p.ResponseMs;
                phaseCount++;
            }

            if (!r.Success)
            {
                failures++;
                previous = null; // un fallimento interrompe la sequenza: niente jitter "attraverso" un buco
                continue;
            }

            if (r.LatencyMs is not { } ms)
            {
                continue;
            }

            latencySum += ms;
            latencyCount++;
            if (previous is { } prev)
            {
                deltaSum += Math.Abs(ms - prev);
                deltaCount++;
            }

            previous = ms;
        }

        return new TargetStats(
            targetName,
            samples,
            failures,
            latencyCount > 0 ? latencySum / latencyCount : null,
            deltaCount > 0 ? deltaSum / deltaCount : null,
            phaseCount > 0
                ? new HttpPhases(dnsSum / phaseCount, connectSum / phaseCount, tlsSum / phaseCount, responseSum / phaseCount)
                : null);
    }
}
