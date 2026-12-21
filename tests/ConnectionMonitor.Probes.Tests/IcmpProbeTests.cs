using ConnectionMonitor.Core.Probing;

namespace ConnectionMonitor.Probes.Tests;

public class IcmpProbeTests
{
    private readonly IcmpProbe _probe = new(TimeProvider.System, TimeSpan.FromSeconds(1));

    [Fact]
    public async Task Ping_al_loopback_riesce()
    {
        var result = await _probe.ExecuteAsync(
            new ProbeTarget("loopback", ProbeKind.Icmp, "127.0.0.1"),
            TestContext.Current.CancellationToken);

        result.Success.Should().BeTrue(result.Error);
        result.LatencyMs.Should().BeGreaterThanOrEqualTo(0);
    }

    [Fact]
    public async Task Host_inesistente_restituisce_un_fallimento_senza_eccezioni()
    {
        var result = await _probe.ExecuteAsync(
            new ProbeTarget("inesistente", ProbeKind.Icmp, "host-che-non-esiste.invalid"),
            TestContext.Current.CancellationToken);

        result.Success.Should().BeFalse();
        result.Error.Should().NotBeNullOrEmpty();
    }
}
