using System.Net.NetworkInformation;
using ConnectionMonitor.Core.Probing;

namespace ConnectionMonitor.Probes;

/// <summary>
/// Ping ICMP tramite <see cref="Ping"/>, che su Windows usa IcmpSendEcho2 e non richiede privilegi di admin.
/// Nota: <see cref="PingReply.RoundtripTime"/> ha risoluzione di 1 ms; per misure sub-millisecondo
/// (es. verso il gateway) servirà in futuro una misura lato client.
/// </summary>
public sealed class IcmpProbe(TimeProvider time, TimeSpan timeout) : IProbe
{
    private static readonly byte[] Payload = new byte[32];

    public ProbeKind Kind => ProbeKind.Icmp;

    public async Task<ProbeResult> ExecuteAsync(ProbeTarget target, CancellationToken cancellationToken)
    {
        var timestamp = time.GetUtcNow();
        try
        {
            using var ping = new Ping();
            var reply = await ping
                .SendPingAsync(target.Address, timeout, Payload, options: null, cancellationToken)
                .ConfigureAwait(false);

            return reply.Status == IPStatus.Success
                ? ProbeResult.Ok(target, timestamp, reply.RoundtripTime)
                : ProbeResult.Failed(target, timestamp, reply.Status.ToString());
        }
        catch (PingException ex)
        {
            // Tipicamente: host non risolvibile o nessuna interfaccia di rete attiva.
            return ProbeResult.Failed(target, timestamp, ex.InnerException?.Message ?? ex.Message);
        }
    }
}
