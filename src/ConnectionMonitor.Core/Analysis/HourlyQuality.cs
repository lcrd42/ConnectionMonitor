using ConnectionMonitor.Core.Storage;

namespace ConnectionMonitor.Core.Analysis;

/// <summary>
/// Qualità di un'ora (o di una fascia oraria su più giorni). Latenza e jitter sono pesati come negli aggregati:
/// la latenza sulle sonde riuscite, il jitter sulle coppie di sonde consecutive.
/// </summary>
public sealed record HourQuality(int Samples, int Successes, double? AvgLatencyMs, double? JitterMs)
{
    public double? LossPercent => Samples > 0 ? 100.0 * (Samples - Successes) / Samples : null;
}

/// <summary>Una casella della mappa: giorno e ora locali.</summary>
public sealed record HourCell(DateOnly Day, int Hour, HourQuality Quality);

/// <param name="Cells">Solo le ore con dati, in ordine di giorno e ora.</param>
/// <param name="ByHour">Media di ogni fascia oraria su tutti i giorni (indice = ora, null se mai monitorata).</param>
public sealed record HourlyMap(IReadOnlyList<HourCell> Cells, IReadOnlyList<HourQuality?> ByHour);

/// <summary>
/// Raggruppa per giorno e ora locali i bucket orari dello storico, sommando i target scelti. Serve a vedere se i
/// problemi si ripetono sempre nelle stesse ore (es. congestione serale del provider).
/// </summary>
public static class HourlyQuality
{
    public static HourlyMap Build(IEnumerable<LatencyBucket> buckets, TimeZoneInfo zone)
    {
        var cells = buckets
            .GroupBy(b =>
            {
                var local = TimeZoneInfo.ConvertTime(b.Start, zone);
                return (Day: DateOnly.FromDateTime(local.DateTime), local.Hour);
            })
            .Select(g => new HourCell(g.Key.Day, g.Key.Hour, Combine(g.ToList())))
            .OrderBy(c => c.Day)
            .ThenBy(c => c.Hour)
            .ToList();

        // La media per fascia oraria riparte dai bucket, non dalle caselle, per pesare ogni ora per i suoi campioni.
        var all = buckets.ToList();
        var byHour = Enumerable.Range(0, 24)
            .Select(hour => all.Where(b => TimeZoneInfo.ConvertTime(b.Start, zone).Hour == hour).ToList())
            .Select(list => list.Count > 0 ? Combine(list) : null)
            .ToList();
        return new HourlyMap(cells, byHour);
    }

    private static HourQuality Combine(IReadOnlyList<LatencyBucket> buckets)
    {
        var successes = buckets.Sum(b => b.Successes);
        var withLatency = buckets.Where(b => b.AvgLatencyMs is not null && b.Successes > 0).ToList();
        var withJitter = buckets.Where(b => b.JitterMs is not null && b.JitterCount > 0).ToList();
        var latencyWeight = withLatency.Sum(b => b.Successes);
        var jitterWeight = withJitter.Sum(b => b.JitterCount);
        return new HourQuality(
            buckets.Sum(b => b.Samples),
            successes,
            latencyWeight > 0 ? withLatency.Sum(b => b.AvgLatencyMs!.Value * b.Successes) / latencyWeight : null,
            jitterWeight > 0 ? withJitter.Sum(b => b.JitterMs!.Value * b.JitterCount) / jitterWeight : null);
    }
}
