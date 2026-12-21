using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using ConnectionMonitor.Core.Probing;
using DnsClient;

namespace ConnectionMonitor.Probes;

/// <summary>
/// Esegue una GET verso <see cref="ProbeTarget.Address"/> su una connessione nuova e cronometra ogni fase:
/// DNS, apertura TCP, negoziazione TLS e attesa della risposta (fino al primo byte, il resto non viene letto).
/// La richiesta HTTP/1.1 è scritta a mano proprio per poter misurare le fasi separatamente.
/// Il DNS interroga i server configurati in Windows senza cache: la cache renderebbe la fase quasi sempre 0 ms.
/// Successo = il server risponde con uno status &lt; 500; i redirect non vengono seguiti.
/// </summary>
public sealed class HttpProbe(TimeProvider time, TimeSpan timeout) : IProbe
{
    private static readonly SslApplicationProtocol[] Http11 = [SslApplicationProtocol.Http11];

    /// <summary>Resolver con i server DNS di Windows, senza cache.</summary>
    private readonly LookupClient _dns = new(new LookupClientOptions
    {
        UseCache = false,
        Retries = 0,
        Timeout = timeout,
        ThrowDnsErrors = false,
    });

    public ProbeKind Kind => ProbeKind.Http;

    public async Task<ProbeResult> ExecuteAsync(ProbeTarget target, CancellationToken cancellationToken)
    {
        var timestamp = time.GetUtcNow();
        if (!Uri.TryCreate(target.Address, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            return ProbeResult.Failed(target, timestamp, $"URL non valido: {target.Address}");
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(timeout);
        var phase = "DNS";
        try
        {
            var stopwatch = Stopwatch.StartNew();
            var addresses = await ResolveAsync(uri.IdnHost, cts.Token).ConfigureAwait(false);
            var dns = stopwatch.Elapsed;
            if (addresses.Length == 0)
            {
                return ProbeResult.Failed(target, timestamp, $"DNS: nessun indirizzo per {uri.IdnHost}");
            }

            phase = "TCP";
            stopwatch.Restart();
            using var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            await socket.ConnectAsync(addresses, uri.Port, cts.Token).ConfigureAwait(false);
            var connect = stopwatch.Elapsed;
            await using var network = new NetworkStream(socket, ownsSocket: false);

            Stream stream = network;
            var tls = TimeSpan.Zero;
            SslStream? ssl = null;
            if (uri.Scheme == "https")
            {
                phase = "TLS";
                stopwatch.Restart();
                ssl = new SslStream(network, leaveInnerStreamOpen: true);
                await ssl.AuthenticateAsClientAsync(
                    new SslClientAuthenticationOptions { TargetHost = uri.IdnHost, ApplicationProtocols = [.. Http11] },
                    cts.Token).ConfigureAwait(false);
                tls = stopwatch.Elapsed;
                stream = ssl;
            }

            await using (ssl)
            {
                phase = "risposta";
                var request = Encoding.ASCII.GetBytes(
                    $"GET {uri.PathAndQuery} HTTP/1.1\r\nHost: {uri.Authority}\r\n" +
                    "User-Agent: ConnectionMonitor/0.2\r\nAccept: */*\r\nConnection: close\r\n\r\n");
                stopwatch.Restart();
                await stream.WriteAsync(request, cts.Token).ConfigureAwait(false);
                await stream.FlushAsync(cts.Token).ConfigureAwait(false);

                var buffer = new byte[512];
                var read = await stream.ReadAsync(buffer, cts.Token).ConfigureAwait(false);
                var response = stopwatch.Elapsed;
                if (read == 0)
                {
                    return ProbeResult.Failed(target, timestamp, "Connessione chiusa senza risposta");
                }

                // Il resto della riga di stato arriva quasi sempre nello stesso pacchetto; se no lo si attende.
                var length = read;
                while (Array.IndexOf(buffer, (byte)'\n', 0, length) < 0 && length < buffer.Length)
                {
                    var more = await stream.ReadAsync(buffer.AsMemory(length), cts.Token).ConfigureAwait(false);
                    if (more == 0)
                    {
                        break;
                    }

                    length += more;
                }

                if (ParseStatusCode(buffer.AsSpan(0, length)) is not { } status)
                {
                    return ProbeResult.Failed(target, timestamp, "Risposta HTTP non valida");
                }

                var phases = new HttpPhases(
                    dns.TotalMilliseconds, connect.TotalMilliseconds, tls.TotalMilliseconds, response.TotalMilliseconds);
                return status < 500
                    ? ProbeResult.Ok(target, timestamp, phases)
                    : ProbeResult.Failed(target, timestamp, $"HTTP {status}");
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return ProbeResult.Failed(target, timestamp, $"Timeout ({phase})");
        }
        catch (SocketException ex)
        {
            return ProbeResult.Failed(target, timestamp, $"{phase}: {ex.SocketErrorCode}");
        }
        catch (AuthenticationException ex)
        {
            return ProbeResult.Failed(target, timestamp, $"TLS: {ex.Message}");
        }
        catch (IOException ex)
        {
            return ProbeResult.Failed(target, timestamp, $"{phase}: {ex.InnerException?.Message ?? ex.Message}");
        }
        catch (DnsResponseException ex)
        {
            return ProbeResult.Failed(target, timestamp, $"DNS: {ex.Code}");
        }
    }

    /// <summary>Status della riga "HTTP/1.x NNN …", o null se la risposta non è HTTP.</summary>
    public static int? ParseStatusCode(ReadOnlySpan<byte> response)
    {
        if (!response.StartsWith("HTTP/"u8))
        {
            return null;
        }

        var space = response.IndexOf((byte)' ');
        return space > 0
               && response.Length >= space + 4
               && int.TryParse(response.Slice(space + 1, 3), out var status)
            ? status
            : null;
    }

    private async Task<IPAddress[]> ResolveAsync(string host, CancellationToken cancellationToken)
    {
        if (IPAddress.TryParse(host, out var literal))
        {
            return [literal];
        }

        // "localhost" non va chiesto ai server DNS (RFC 6761).
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
        {
            return [IPAddress.Loopback];
        }

        var result = await _dns.QueryAsync(host, QueryType.A, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (result.HasError)
        {
            throw new DnsResponseException((DnsResponseCode)result.Header.ResponseCode, result.ErrorMessage);
        }

        return [.. result.Answers.ARecords().Select(a => a.Address)];
    }
}
