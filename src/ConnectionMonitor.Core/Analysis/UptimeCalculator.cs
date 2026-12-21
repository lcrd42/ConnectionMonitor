namespace ConnectionMonitor.Core.Analysis;

public sealed record DailySummary(double UptimePercent, TimeSpan Downtime, IReadOnlyList<Outage> Outages);

/// <param name="UptimePercent">Null se nel periodo il servizio non ha raccolto dati.</param>
public sealed record PeriodUptime(double? UptimePercent, TimeSpan Downtime, IReadOnlyList<Outage> Outages);

public static class UptimeCalculator
{
    /// <summary>
    /// Uptime in [<paramref name="from"/>, <paramref name="to"/>) calcolato sul tempo <paramref name="monitored"/>,
    /// cioè quando il servizio girava davvero: su periodi lunghi le ore a servizio spento non contano né come
    /// uptime né come downtime. Gli outage sono tagliati al periodo; uno ancora in corso finisce a <paramref name="to"/>.
    /// </summary>
    public static PeriodUptime ForPeriod(
        DateTimeOffset from, DateTimeOffset to, TimeSpan monitored, IReadOnlyList<Outage> outages)
    {
        var inPeriod = outages.Where(o => o.Start < to && (o.End ?? to) > from).ToList();
        var downtime = TimeSpan.Zero;
        foreach (var outage in inPeriod)
        {
            var start = outage.Start > from ? outage.Start : from;
            var end = outage.End is { } e && e < to ? e : to;
            downtime += end - start;
        }

        double? uptime = monitored > TimeSpan.Zero
            ? Math.Clamp(100 * (1 - (downtime / monitored)), 0, 100)
            : null;
        return new PeriodUptime(uptime, downtime, inPeriod);
    }

    /// <summary>
    /// Uptime nell'intervallo [<paramref name="from"/>, <paramref name="now"/>]. Il periodo osservato parte
    /// dal primo campione (se successivo a <paramref name="from"/>), così le ore in cui il servizio era
    /// spento non contano come uptime.
    /// </summary>
    public static DailySummary Compute(
        DateTimeOffset from,
        DateTimeOffset now,
        DateTimeOffset? firstSample,
        IReadOnlyList<Outage> outages)
    {
        if (firstSample is null || firstSample >= now)
        {
            return new DailySummary(100, TimeSpan.Zero, outages);
        }

        var observedStart = firstSample.Value > from ? firstSample.Value : from;
        var observed = now - observedStart;

        var downtime = TimeSpan.Zero;
        foreach (var outage in outages)
        {
            var start = outage.Start > observedStart ? outage.Start : observedStart;
            var end = outage.End is { } e && e < now ? e : now;
            if (end > start)
            {
                downtime += end - start;
            }
        }

        var uptime = observed <= TimeSpan.Zero ? 100 : 100 * (1 - (downtime / observed));
        return new DailySummary(Math.Clamp(uptime, 0, 100), downtime, outages);
    }
}
