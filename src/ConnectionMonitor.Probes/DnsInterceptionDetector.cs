using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using ConnectionMonitor.Core.Probing;
using DnsClient;
using DnsClient.Protocol;

namespace ConnectionMonitor.Probes;

/// <summary>
/// Controlla se il traffico DNS viene intercettato lungo la strada. Per ogni resolver configurato invia la
/// stessa query con TTL IP crescente: se la prima risposta arriva parecchi salti prima di dove si trova il
/// resolver (misurato con un traceroute), a rispondere è qualcuno a metà strada. Funziona con qualsiasi
/// resolver, senza conoscerne gli indirizzi. In più interroga 192.0.2.1, dove non esiste alcun server DNS:
/// se risponde qualcuno, il traffico DNS viene deviato.
/// </summary>
public sealed class DnsInterceptionDetector(TimeSpan timeout, int maxHops = 15)
{
    /// <summary>TEST-NET-1 (RFC 5737): riservato alla documentazione, nessun server DNS reale.</summary>
    public static readonly IPAddress BogonResolver = IPAddress.Parse("192.0.2.1");

    private const string QueryName = "www.example.com";

    public async Task<DnsInterceptionReport> CheckAsync(
        IEnumerable<ProbeTarget> dnsTargets, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var bogon = new IPEndPoint(BogonResolver, NameServer.DefaultPort);
        var bogonHopTask = FirstAnsweringHopAsync(bogon, cancellationToken);
        var resolverTasks = dnsTargets
            .Select(t => CheckResolverAsync(t, cancellationToken))
            .ToList();

        var bogonHop = await bogonHopTask.ConfigureAwait(false);
        var bogonResolver = bogonHop is null ? null : await WhoAnswersAsync(bogon, cancellationToken).ConfigureAwait(false);
        var resolvers = await Task.WhenAll(resolverTasks).ConfigureAwait(false);

        return new DnsInterceptionReport(now, bogonHop is not null, bogonHop, bogonResolver, resolvers.OfType<DnsResolverCheck>().ToList());
    }

    private async Task<DnsResolverCheck?> CheckResolverAsync(ProbeTarget target, CancellationToken cancellationToken)
    {
        if (!IPEndPoint.TryParse(target.Address, out var endpoint))
        {
            return null;
        }

        if (endpoint.Port == 0)
        {
            endpoint.Port = NameServer.DefaultPort;
        }

        var answerTask = FirstAnsweringHopAsync(endpoint, cancellationToken);
        var trace = await NetworkPathDiscovery
            .TraceRouteAsync(endpoint.Address, maxHops, timeout, cancellationToken)
            .ConfigureAwait(false);
        var answerHop = await answerTask.ConfigureAwait(false);

        var intercepted = DnsResolverCheck.IsIntercepted(answerHop, trace.DestinationHop);
        var interceptor = intercepted && answerHop is { } hop && hop - 1 < trace.Hops.Count
            ? trace.Hops[hop - 1]?.ToString()
            : null;
        return new DnsResolverCheck(target.Name, endpoint.ToString(), answerHop, trace.DestinationHop, intercepted, interceptor);
    }

    /// <summary>
    /// Invia in parallelo la stessa query con TTL da 1 a <c>maxHops</c> e restituisce il TTL più basso che
    /// ottiene una risposta valida (null se nessuno).
    /// </summary>
    public async Task<int?> FirstAnsweringHopAsync(IPEndPoint server, CancellationToken cancellationToken)
    {
        var attempts = Enumerable.Range(1, maxHops).Select(async ttl =>
        {
            using var udp = new UdpClient(server.AddressFamily);
            udp.Client.Ttl = (short)ttl;
            var id = (ushort)Random.Shared.Next(ushort.MaxValue + 1);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(timeout);
            try
            {
                await udp.SendAsync(BuildQuery(id, QueryName), server, cts.Token).ConfigureAwait(false);
                while (true)
                {
                    var reply = await udp.ReceiveAsync(cts.Token).ConfigureAwait(false);
                    if (IsResponseTo(reply.Buffer, id))
                    {
                        return (int?)ttl;
                    }
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return null; // nessuna risposta entro il timeout: il pacchetto è "morto" prima
            }
            catch (SocketException)
            {
                return null; // es. ICMP "TTL scaduto" riportato come errore sul socket
            }
        });

        var results = await Task.WhenAll(attempts).ConfigureAwait(false);
        return results.Where(r => r is not null).Min();
    }

    /// <summary>
    /// L'indirizzo con cui esce su Internet il resolver che risponde davvero (servizio "o-o.myaddr" di Google,
    /// che restituisce l'IP di chi lo interroga).
    /// </summary>
    private async Task<string?> WhoAnswersAsync(IPEndPoint server, CancellationToken cancellationToken)
    {
        var client = new LookupClient(new LookupClientOptions(new NameServer(server))
        {
            UseCache = false,
            Retries = 0,
            Timeout = timeout,
            ThrowDnsErrors = false,
        });
        try
        {
            var response = await client
                .QueryAsync("o-o.myaddr.l.google.com", QueryType.TXT, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            return response.Answers.TxtRecords()
                .SelectMany(t => t.Text)
                .FirstOrDefault(text => IPAddress.TryParse(text, out _));
        }
        catch (DnsResponseException)
        {
            return null;
        }
    }

    /// <summary>Query DNS minima: un record A per <paramref name="name"/>, con ricorsione richiesta.</summary>
    public static byte[] BuildQuery(ushort id, string name)
    {
        var packet = new List<byte>(32 + name.Length);
        Span<byte> header = stackalloc byte[12];
        BinaryPrimitives.WriteUInt16BigEndian(header, id);
        header[2] = 0x01; // RD: ricorsione richiesta
        header[5] = 1;    // QDCOUNT = 1
        packet.AddRange(header.ToArray());

        foreach (var label in name.Split('.'))
        {
            packet.Add((byte)label.Length);
            packet.AddRange(Encoding.ASCII.GetBytes(label));
        }

        packet.AddRange([0, 0, 1, 0, 1]); // fine nome, QTYPE = A, QCLASS = IN
        return [.. packet];
    }

    /// <summary>È una risposta DNS (bit QR) con lo stesso id della query?</summary>
    public static bool IsResponseTo(ReadOnlySpan<byte> packet, ushort id) =>
        packet.Length >= 12 && BinaryPrimitives.ReadUInt16BigEndian(packet) == id && (packet[2] & 0x80) != 0;
}
