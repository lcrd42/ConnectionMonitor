using System.Net;
using ConnectionMonitor.Core.Probing;

namespace ConnectionMonitor.Core.Tests;

public class NetworkPathTests
{
    private static readonly IPAddress Gateway = IPAddress.Parse("192.168.1.1");

    private static IPAddress?[] Hops(params string?[] hops) =>
        hops.Select(h => h is null ? null : IPAddress.Parse(h)).ToArray();

    [Fact]
    public void Il_provider_e_il_primo_nodo_dopo_il_router()
    {
        NetworkPath.SelectIspHop(Hops("192.168.1.1", "10.20.0.1", "151.6.0.1"), Gateway)
            .Should().Be((IPAddress.Parse("10.20.0.1"), 2));
    }

    [Fact]
    public void Con_doppio_router_salta_anche_il_modem_di_casa()
    {
        NetworkPath.SelectIspHop(Hops("192.168.1.1", "192.168.0.1", "100.64.3.1"), Gateway)
            .Should().Be((IPAddress.Parse("100.64.3.1"), 3));
    }

    [Fact]
    public void Salta_i_nodi_che_non_rispondono()
    {
        NetworkPath.SelectIspHop(Hops("192.168.1.1", null, "79.1.2.3"), Gateway)
            .Should().Be((IPAddress.Parse("79.1.2.3"), 3));
    }

    [Fact]
    public void Senza_nodi_utili_non_sceglie_nulla()
    {
        NetworkPath.SelectIspHop(Hops("192.168.1.1", null, null), Gateway).Should().BeNull();
    }

    [Theory]
    [InlineData(1, 8, true)]    // risponde il router: intercettato
    [InlineData(2, 8, true)]    // risponde il provider
    [InlineData(6, 8, true)]
    [InlineData(7, 8, false)]   // un salto di differenza: percorsi UDP e ICMP possono differire
    [InlineData(8, 8, false)]   // risponde davvero il resolver
    [InlineData(null, 8, false)]
    [InlineData(2, null, false)] // resolver non raggiungibile col traceroute: non si può dire
    public void Il_dns_e_intercettato_se_risponde_parecchi_salti_prima(int? answerHop, int? pathHops, bool expected)
    {
        DnsResolverCheck.IsIntercepted(answerHop, pathHops).Should().Be(expected);
    }

    [Fact]
    public void I_target_seguono_il_percorso_con_nomi_fissi()
    {
        var path = new NetworkPath(Gateway, IPAddress.Parse("10.20.0.1"), 2);

        path.ToTargets().Should().Equal(
            new ProbeTarget("Router", ProbeKind.Icmp, "192.168.1.1", Role: TargetRole.Gateway),
            new ProbeTarget("Provider", ProbeKind.Icmp, "10.20.0.1", Role: TargetRole.Isp));
        NetworkPath.Empty.ToTargets().Should().BeEmpty();
    }
}
