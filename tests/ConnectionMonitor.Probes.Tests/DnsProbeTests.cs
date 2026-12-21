using ConnectionMonitor.Core.Probing;

namespace ConnectionMonitor.Probes.Tests;

public class DnsProbeTests
{
    private readonly DnsProbe _probe = new(TimeProvider.System, TimeSpan.FromSeconds(1));

    [Fact]
    public async Task Indirizzo_resolver_non_valido_e_un_fallimento()
    {
        var result = await _probe.ExecuteAsync(
            new ProbeTarget("dns", ProbeKind.Dns, "non-un-ip"),
            TestContext.Current.CancellationToken);

        result.Success.Should().BeFalse();
        result.Error.Should().Contain("non valido");
    }

    [Fact]
    public async Task Resolver_che_non_risponde_e_un_fallimento_senza_eccezioni()
    {
        // Una porta UDP chiusa su loopback. Non si usa un IP esterno non instradabile perché alcune reti
        // intercettano tutto il traffico DNS e rispondono comunque.
        var result = await _probe.ExecuteAsync(
            new ProbeTarget("dns", ProbeKind.Dns, $"127.0.0.1:{FreeUdpPort()}"),
            TestContext.Current.CancellationToken);

        result.Success.Should().BeFalse();
        result.Error.Should().NotBeNullOrEmpty();
    }

    private static int FreeUdpPort()
    {
        using var socket = new System.Net.Sockets.UdpClient(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0));
        return ((System.Net.IPEndPoint)socket.Client.LocalEndPoint!).Port;
    }
}
