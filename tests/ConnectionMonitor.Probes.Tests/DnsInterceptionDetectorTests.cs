using System.Net;
using System.Net.Sockets;

namespace ConnectionMonitor.Probes.Tests;

public class DnsInterceptionDetectorTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void La_query_ha_id_domanda_e_nome_codificati()
    {
        var query = DnsInterceptionDetector.BuildQuery(0xBEEF, "a.bc");

        query[..2].Should().Equal(0xBE, 0xEF);
        query[5].Should().Be(1); // una domanda
        query[12..].Should().Equal(1, (byte)'a', 2, (byte)'b', (byte)'c', 0, 0, 1, 0, 1);
    }

    [Fact]
    public void Riconosce_solo_le_risposte_alla_propria_query()
    {
        var query = DnsInterceptionDetector.BuildQuery(42, "example.com");
        var response = query.ToArray();
        response[2] |= 0x80; // bit QR: è una risposta

        DnsInterceptionDetector.IsResponseTo(response, 42).Should().BeTrue();
        DnsInterceptionDetector.IsResponseTo(response, 43).Should().BeFalse();
        DnsInterceptionDetector.IsResponseTo(query, 42).Should().BeFalse(); // la query stessa non è una risposta
        DnsInterceptionDetector.IsResponseTo(response.AsSpan(0, 5), 42).Should().BeFalse();
    }

    [Fact]
    public async Task Un_server_locale_risponde_gia_al_primo_salto()
    {
        // Finto server DNS su loopback: rimanda indietro la query marcata come risposta.
        using var server = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var endpoint = (IPEndPoint)server.Client.LocalEndPoint!;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var serverLoop = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    var request = await server.ReceiveAsync(stop.Token);
                    var reply = request.Buffer.ToArray();
                    reply[2] |= 0x80;
                    await server.SendAsync(reply, request.RemoteEndPoint, stop.Token);
                }
            }
            catch (OperationCanceledException)
            {
            }
        }, Ct);

        var detector = new DnsInterceptionDetector(TimeSpan.FromSeconds(1), maxHops: 3);
        var hop = await detector.FirstAnsweringHopAsync(endpoint, Ct);

        hop.Should().Be(1);
        await stop.CancelAsync();
        await serverLoop;
    }

    [Fact]
    public async Task Senza_server_nessun_salto_risponde()
    {
        using var probe = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var closed = (IPEndPoint)probe.Client.LocalEndPoint!;
        probe.Dispose(); // porta di nuovo libera: nessuno in ascolto

        var detector = new DnsInterceptionDetector(TimeSpan.FromMilliseconds(500), maxHops: 2);

        (await detector.FirstAnsweringHopAsync(closed, Ct)).Should().BeNull();
    }
}
