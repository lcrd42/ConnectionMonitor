using System.Net;

namespace ConnectionMonitor.Core.Probing;

/// <summary>
/// Il percorso dal PC a Internet: router di casa e primo nodo del provider (null se non trovati).
/// <see cref="IspHop"/> è la posizione del nodo del provider nel traceroute (1 = il router).
/// </summary>
public sealed record NetworkPath(IPAddress? Gateway, IPAddress? Isp, int? IspHop)
{
    public static readonly NetworkPath Empty = new(null, null, null);

    /// <summary>Nomi fissi dei target scoperti, così lo storico resta continuo anche se l'IP cambia.</summary>
    public const string GatewayTargetName = "Router";

    public const string IspTargetName = "Provider";

    /// <summary>Target da controllare a ogni ciclo, in ordine lungo il percorso.</summary>
    public IReadOnlyList<ProbeTarget> ToTargets()
    {
        var targets = new List<ProbeTarget>(2);
        if (Gateway is not null)
        {
            targets.Add(new ProbeTarget(GatewayTargetName, ProbeKind.Icmp, Gateway.ToString(), Role: TargetRole.Gateway));
        }

        if (Isp is not null)
        {
            targets.Add(new ProbeTarget(IspTargetName, ProbeKind.Icmp, Isp.ToString(), Role: TargetRole.Isp));
        }

        return targets;
    }

    /// <summary>
    /// Sceglie il primo nodo del provider tra le risposte di un traceroute (<paramref name="hops"/>[0] = TTL 1;
    /// null = nessuna risposta; la destinazione finale non va inclusa). Scarta il router di casa e gli indirizzi
    /// tipici delle reti domestiche (192.168.x, 172.16-31.x, link-local), così con un doppio router (modem del
    /// provider + router proprio) si arriva comunque al provider. 10.x e 100.64.x sono tenuti: molti provider
    /// li usano internamente (es. CGNAT).
    /// </summary>
    public static (IPAddress Address, int Hop)? SelectIspHop(IReadOnlyList<IPAddress?> hops, IPAddress? gateway)
    {
        for (var i = 0; i < hops.Count; i++)
        {
            if (hops[i] is { } address && !address.Equals(gateway) && !IsHomeNetwork(address))
            {
                return (address, i + 1);
            }
        }

        return null;
    }

    public static bool IsHomeNetwork(IPAddress address)
    {
        if (address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
        {
            return address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6UniqueLocal;
        }

        var b = address.GetAddressBytes();
        return (b[0] == 192 && b[1] == 168)
            || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
            || (b[0] == 169 && b[1] == 254);
    }
}
