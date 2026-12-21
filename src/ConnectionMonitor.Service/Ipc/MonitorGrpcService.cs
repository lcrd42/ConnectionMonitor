using ConnectionMonitor.Contracts;
using ConnectionMonitor.Core.Analysis;
using ConnectionMonitor.Core.Probing;
using ConnectionMonitor.Core.Storage;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;

namespace ConnectionMonitor.Service.Ipc;

public sealed class MonitorGrpcService(
    StatusHub hub,
    IProbeResultStore store,
    ITrafficStore trafficStore,
    NetworkPathMonitor pathMonitor,
    TrafficMonitor trafficMonitor,
    TimeProvider time)
    : Contracts.Monitor.MonitorBase
{
    /// <summary>Oltre questo numero di programmi l'elenco non servirebbe a molto.</summary>
    private const int MaxTrafficProcesses = 100;

    public override async Task<TrafficReport> GetTraffic(GetTrafficRequest request, ServerCallContext context)
    {
        var now = time.GetUtcNow();
        var from = request.From?.ToDateTimeOffset() ?? now.AddHours(-1);
        if (now - from > MaxHistoryWindow)
        {
            from = now - MaxHistoryWindow;
        }

        // Totali: minuti già salvati + minuti ancora in memoria; velocità: ultimi secondi.
        var saved = await trafficStore.GetTrafficAsync(from, context.CancellationToken);
        var pending = trafficMonitor.Meter.PendingSince(from);
        var rates = trafficMonitor.Meter.Rates(now).ToDictionary(r => r.Process);
        var totals = saved.Concat(pending)
            .GroupBy(p => p.Process)
            .ToDictionary(g => g.Key, g => (In: g.Sum(p => p.BytesIn), Out: g.Sum(p => p.BytesOut)));

        var report = new TrafficReport
        {
            Availability = trafficMonitor.Availability switch
            {
                Service.TrafficAvailability.Running => Contracts.TrafficAvailability.Running,
                Service.TrafficAvailability.NotElevated => Contracts.TrafficAvailability.NotElevated,
                Service.TrafficAvailability.Failed => Contracts.TrafficAvailability.Failed,
                Service.TrafficAvailability.Disabled => Contracts.TrafficAvailability.Disabled,
                _ => Contracts.TrafficAvailability.Starting,
            },
        };
        report.Processes.AddRange(totals.Keys.Union(rates.Keys)
            .Select(name =>
            {
                var total = totals.GetValueOrDefault(name);
                var rate = rates.GetValueOrDefault(name);
                return new ProcessTraffic
                {
                    Process = name,
                    BytesIn = total.In,
                    BytesOut = total.Out,
                    RateIn = rate?.InPerSecond ?? 0,
                    RateOut = rate?.OutPerSecond ?? 0,
                };
            })
            .OrderByDescending(p => p.RateIn + p.RateOut)
            .ThenByDescending(p => p.BytesIn + p.BytesOut)
            .Take(MaxTrafficProcesses));
        return report;
    }

    /// <summary>Limite alla finestra di GetSamples, per non mandare all'app milioni di righe.</summary>
    private static readonly TimeSpan MaxSamplesWindow = TimeSpan.FromHours(24);

    /// <summary>Lo storico aggregato arriva fino alla retention degli aggregati a 1 minuto.</summary>
    private static readonly TimeSpan MaxHistoryWindow = TimeSpan.FromDays(90);

    /// <summary>Oltre questo numero di punti per target il grafico non ne mostrerebbe comunque di più.</summary>
    private const int MaxBucketsPerTarget = 5_000;

    public override async Task WatchStatus(
        Empty request,
        IServerStreamWriter<StatusSnapshot> responseStream,
        ServerCallContext context)
    {
        using var subscription = hub.Subscribe();
        try
        {
            await foreach (var snapshot in subscription.Reader.ReadAllAsync(context.CancellationToken))
            {
                await responseStream.WriteAsync(snapshot, context.CancellationToken);
            }
        }
        catch (OperationCanceledException) when (context.CancellationToken.IsCancellationRequested)
        {
            // Il client si è disconnesso (app chiusa): è la fine normale dello stream.
        }
    }

    public override async Task<GetSamplesResponse> GetSamples(GetSamplesRequest request, ServerCallContext context)
    {
        var now = time.GetUtcNow();
        var from = request.From?.ToDateTimeOffset() ?? now.AddMinutes(-30);
        if (now - from > MaxSamplesWindow)
        {
            from = now - MaxSamplesWindow;
        }

        var results = await store.GetResultsAsync(from, context.CancellationToken);
        var response = new GetSamplesResponse();
        response.Samples.AddRange(results.Select(ProtoMapper.ToProto));
        return response;
    }

    public override async Task<GetHistoryResponse> GetHistory(GetHistoryRequest request, ServerCallContext context)
    {
        var now = time.GetUtcNow();
        var from = request.From?.ToDateTimeOffset() ?? now.AddMinutes(-30);
        if (now - from > MaxHistoryWindow)
        {
            from = now - MaxHistoryWindow;
        }

        var bucket = request.Bucket?.ToTimeSpan() ?? TimeSpan.Zero;
        if (bucket < TimeSpan.Zero)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Il bucket non può essere negativo."));
        }

        // Allarga il bucket se la finestra ne produrrebbe troppi (risposta enorme e grafico illeggibile).
        var minimumBucket = TimeSpan.FromSeconds(Math.Ceiling((now - from).TotalSeconds / MaxBucketsPerTarget));
        if (bucket < minimumBucket)
        {
            bucket = minimumBucket;
        }

        var history = await store.GetHistoryAsync(from, bucket, context.CancellationToken);
        var response = new GetHistoryResponse
        {
            LastSample = history.LastSampleTime is { } last ? Timestamp.FromDateTimeOffset(last) : null,
            Bucket = Duration.FromTimeSpan(bucket),
        };
        response.Buckets.AddRange(history.Buckets.Select(ProtoMapper.ToProto));
        return response;
    }

    public override async Task<Report> GetReport(GetReportRequest request, ServerCallContext context)
    {
        var now = time.GetUtcNow();
        var to = request.To?.ToDateTimeOffset() is { } requestedTo && requestedTo < now ? requestedTo : now;
        var from = request.From?.ToDateTimeOffset() ?? to.AddDays(-1);
        if (from >= to)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "L'inizio del periodo deve precedere la fine."));
        }

        if (to - from > MaxHistoryWindow)
        {
            from = to - MaxHistoryWindow;
        }

        var ct = context.CancellationToken;
        var outages = await store.GetOutagesAsync(from, ct);
        var period = await store.GetPeriodStatsAsync(from, to, ct);
        var uptime = UptimeCalculator.ForPeriod(from, to, period.MonitoredTime, outages);

        var report = new Report
        {
            From = Timestamp.FromDateTimeOffset(from),
            To = Timestamp.FromDateTimeOffset(to),
            GeneratedAt = Timestamp.FromDateTimeOffset(now),
            Monitored = Duration.FromTimeSpan(period.MonitoredTime),
            Downtime = Duration.FromTimeSpan(uptime.Downtime),
            UptimePercent = uptime.UptimePercent,
            Path = ProtoMapper.ToProto(pathMonitor.Path),
            Dns = pathMonitor.DnsReport is { } dns ? ProtoMapper.ToProto(dns) : null,
        };
        report.Outages.AddRange(uptime.Outages.Select(ProtoMapper.ToProto));
        report.Targets.AddRange(period.Targets.Select(t => ProtoMapper.ToProto(t, RoleOf(t.TargetName))));

        // Un giorno alla volta, da mezzanotte locale (gestisce anche i cambi di ora legale).
        var zone = time.LocalTimeZone;
        for (var date = TimeZoneInfo.ConvertTime(from, zone).Date; ; date = date.AddDays(1))
        {
            var dayStart = new DateTimeOffset(date, zone.GetUtcOffset(date));
            if (dayStart >= to)
            {
                break;
            }

            var next = date.AddDays(1);
            var dayEnd = new DateTimeOffset(next, zone.GetUtcOffset(next));
            var dayFrom = dayStart > from ? dayStart : from;
            var dayTo = dayEnd < to ? dayEnd : to;
            report.Days.Add(await BuildDayAsync(dayStart, dayFrom, dayTo, outages, ct));
        }

        return report;
    }

    private async Task<DayReport> BuildDayAsync(
        DateTimeOffset day,
        DateTimeOffset from,
        DateTimeOffset to,
        IReadOnlyList<Core.Analysis.Outage> outages,
        CancellationToken cancellationToken)
    {
        var stats = await store.GetPeriodStatsAsync(from, to, cancellationToken);
        var uptime = UptimeCalculator.ForPeriod(from, to, stats.MonitoredTime, outages);

        // Qualità verso Internet: router e provider servono a localizzare i guasti, non a giudicare la connessione.
        var internet = stats.Targets.Where(t => RoleOf(t.TargetName) == TargetRole.Internet).ToList();
        var pings = internet.Where(t => t.Kind == ProbeKind.Icmp && t.AvgLatencyMs is not null && t.Successes > 0).ToList();
        var samples = internet.Sum(t => t.Samples);

        return new DayReport
        {
            Day = Timestamp.FromDateTimeOffset(day),
            Monitored = Duration.FromTimeSpan(stats.MonitoredTime),
            UptimePercent = uptime.UptimePercent,
            Outages = uptime.Outages.Count,
            AvgPingMs = pings.Count > 0
                ? pings.Sum(t => t.AvgLatencyMs!.Value * t.Successes) / pings.Sum(t => t.Successes)
                : null,
            LossPercent = samples > 0 ? 100.0 * internet.Sum(t => t.Failures) / samples : null,
        };
    }

    private static TargetRole RoleOf(string targetName) => targetName switch
    {
        Core.Probing.NetworkPath.GatewayTargetName => TargetRole.Gateway,
        Core.Probing.NetworkPath.IspTargetName => TargetRole.Isp,
        _ => TargetRole.Internet,
    };

    public override async Task<Contracts.DailySummary> GetDailySummary(Empty request, ServerCallContext context)
    {
        var now = time.GetUtcNow();
        var localNow = time.GetLocalNow();
        var dayStart = new DateTimeOffset(localNow.Date, localNow.Offset);

        var outages = await store.GetOutagesAsync(dayStart, context.CancellationToken);
        var firstSample = await store.GetFirstSampleTimeAsync(dayStart, context.CancellationToken);

        return ProtoMapper.ToProto(UptimeCalculator.Compute(dayStart, now, firstSample, outages));
    }
}
