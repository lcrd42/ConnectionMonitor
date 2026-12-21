using System.Diagnostics;
using System.Net;
using ConnectionMonitor.Core.Probing;
using DnsClient;

namespace ConnectionMonitor.Probes;

/// <summary>
/// Interroga direttamente un resolver (<see cref="ProbeTarget.Address"/>) per un record A, senza cache
/// locale, e misura il tempo di risposta. Un NXDOMAIN conta come successo: il resolver ha risposto.
/// </summary>
public sealed class DnsProbe(TimeProvider time, TimeSpan timeout) : IProbe
{
    public const string DefaultQuery = "www.google.com";

    public ProbeKind Kind => ProbeKind.Dns;

    public async Task<ProbeResult> ExecuteAsync(ProbeTarget target, CancellationToken cancellationToken)
    {
        var timestamp = time.GetUtcNow();

        // Accetta "1.1.1.1" oppure "1.1.1.1:5353".
        if (!IPEndPoint.TryParse(target.Address, out var resolver))
        {
            return ProbeResult.Failed(target, timestamp, $"Indirizzo del resolver non valido: {target.Address}");
        }

        if (resolver.Port == 0)
        {
            resolver.Port = NameServer.DefaultPort;
        }

        var client = new LookupClient(new LookupClientOptions(new NameServer(resolver))
        {
            UseCache = false,
            Retries = 0,
            Timeout = timeout,
            ThrowDnsErrors = false,
            ContinueOnDnsError = false,
            ContinueOnEmptyResponse = false,
        });

        var stopwatch = Stopwatch.StartNew();
        try
        {
            var response = await client
                .QueryAsync(target.Query ?? DefaultQuery, QueryType.A, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            stopwatch.Stop();

            return response.HasError && response.Header.ResponseCode != DnsHeaderResponseCode.NotExistentDomain
                ? ProbeResult.Failed(target, timestamp, response.ErrorMessage)
                : ProbeResult.Ok(target, timestamp, stopwatch.Elapsed.TotalMilliseconds);
        }
        catch (DnsResponseException ex)
        {
            // Timeout o resolver irraggiungibile.
            return ProbeResult.Failed(target, timestamp, ex.Code == DnsResponseCode.ConnectionTimeout ? "Timeout" : ex.Message);
        }
    }
}
