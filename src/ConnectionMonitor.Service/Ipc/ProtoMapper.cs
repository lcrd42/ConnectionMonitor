using ConnectionMonitor.Core.Probing;
using ConnectionMonitor.Core.Storage;
using Google.Protobuf.WellKnownTypes;
using Domain = ConnectionMonitor.Core.Analysis;
using Proto = ConnectionMonitor.Contracts;

namespace ConnectionMonitor.Service.Ipc;

/// <summary>Conversioni dai modelli di dominio ai messaggi gRPC.</summary>
public static class ProtoMapper
{
    public static Proto.StatusSnapshot ToSnapshot(
        DateTimeOffset timestamp,
        Domain.Evaluation evaluation,
        IEnumerable<ProbeResult> results,
        Domain.Outage? activeOutage,
        Domain.RollingStatistics statistics,
        NetworkPath path,
        DnsInterceptionReport? dns)
    {
        var snapshot = new Proto.StatusSnapshot
        {
            Timestamp = Timestamp.FromDateTimeOffset(timestamp),
            State = ToProto(evaluation.State),
            ActiveOutage = activeOutage is null ? null : ToProto(activeOutage),
            StatsWindow = Duration.FromTimeSpan(statistics.Window),
            Fault = ToProto(evaluation.Fault),
            Path = ToProto(path),
            Dns = dns is null ? null : ToProto(dns),
        };
        snapshot.Targets.AddRange(results.Select(ToProto));
        snapshot.Stats.AddRange(statistics.GetAll().Select(ToProto));
        return snapshot;
    }

    public static Proto.TargetStats ToProto(Domain.TargetStats s) => new()
    {
        Target = s.TargetName,
        Samples = s.Samples,
        Failures = s.Failures,
        AvgLatencyMs = s.AvgLatencyMs,
        JitterMs = s.JitterMs,
        AvgPhases = ToProto(s.AvgPhases),
    };

    public static Proto.Sample ToProto(ProbeResult r) => new()
    {
        Target = r.TargetName,
        Kind = r.Kind.ToString(),
        Timestamp = Timestamp.FromDateTimeOffset(r.Timestamp),
        Success = r.Success,
        LatencyMs = r.LatencyMs,
        Error = r.Error ?? "",
        Phases = ToProto(r.Phases),
    };

    public static Proto.NetworkPath ToProto(NetworkPath path) => new()
    {
        Gateway = path.Gateway?.ToString() ?? "",
        Isp = path.Isp?.ToString() ?? "",
        IspHop = path.IspHop ?? 0,
    };

    public static Proto.TargetReport ToProto(TargetPeriodStats s, TargetRole role) => new()
    {
        Target = s.TargetName,
        Kind = s.Kind.ToString(),
        Samples = s.Samples,
        Failures = s.Failures,
        AvgLatencyMs = s.AvgLatencyMs,
        MinLatencyMs = s.MinLatencyMs,
        MaxLatencyMs = s.MaxLatencyMs,
        JitterMs = s.JitterMs,
        AvgPhases = ToProto(s.AvgPhases),
        Role = role.ToString(),
    };

    public static Proto.HttpPhases? ToProto(HttpPhases? p) => p is null
        ? null
        : new Proto.HttpPhases { DnsMs = p.DnsMs, ConnectMs = p.ConnectMs, TlsMs = p.TlsMs, ResponseMs = p.ResponseMs };

    public static Proto.HistoryBucket ToProto(LatencyBucket b) => new()
    {
        Target = b.TargetName,
        Kind = b.Kind.ToString(),
        Start = Timestamp.FromDateTimeOffset(b.Start),
        Samples = b.Samples,
        Successes = b.Successes,
        AvgLatencyMs = b.AvgLatencyMs,
        JitterMs = b.JitterMs,
        JitterCount = b.JitterCount,
    };

    public static Proto.Outage ToProto(Domain.Outage o) => new()
    {
        Id = o.Id,
        Start = Timestamp.FromDateTimeOffset(o.Start),
        End = o.End is { } end ? Timestamp.FromDateTimeOffset(end) : null,
        Cause = ToProto(o.Cause),
    };

    public static Proto.DnsCheck ToProto(DnsInterceptionReport report)
    {
        var check = new Proto.DnsCheck
        {
            CheckedAt = Timestamp.FromDateTimeOffset(report.CheckedAt),
            BogonRedirected = report.BogonRedirected,
            BogonResolver = report.BogonResolver ?? "",
        };
        check.Resolvers.AddRange(report.Resolvers.Select(r => new Proto.DnsResolverCheck
        {
            Target = r.TargetName,
            Resolver = r.Resolver,
            AnswerHop = r.AnswerHop ?? 0,
            PathHops = r.PathHops ?? 0,
            Intercepted = r.Intercepted,
            Interceptor = r.InterceptorAddress ?? "",
        }));
        return check;
    }

    public static Proto.FaultLocation ToProto(Domain.FaultLocation fault) => fault switch
    {
        Domain.FaultLocation.LocalNetwork => Proto.FaultLocation.LocalNetwork,
        Domain.FaultLocation.Isp => Proto.FaultLocation.Isp,
        Domain.FaultLocation.Internet => Proto.FaultLocation.Internet,
        _ => Proto.FaultLocation.Unknown,
    };

    public static Proto.DailySummary ToProto(Domain.DailySummary s)
    {
        var summary = new Proto.DailySummary
        {
            UptimePercent = s.UptimePercent,
            Downtime = Duration.FromTimeSpan(s.Downtime),
        };
        summary.Outages.AddRange(s.Outages.Select(ToProto));
        return summary;
    }

    public static Proto.ConnectionState ToProto(Domain.ConnectionState state) => state switch
    {
        Domain.ConnectionState.Online => Proto.ConnectionState.Online,
        Domain.ConnectionState.Degraded => Proto.ConnectionState.Degraded,
        Domain.ConnectionState.Offline => Proto.ConnectionState.Offline,
        _ => Proto.ConnectionState.Unknown,
    };
}
