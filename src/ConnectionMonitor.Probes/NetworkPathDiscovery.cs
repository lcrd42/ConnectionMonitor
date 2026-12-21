using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using ConnectionMonitor.Core.Probing;

namespace ConnectionMonitor.Probes;

/// <summary>
/// Trova il percorso verso Internet: il router di casa dalla configurazione di rete di Windows e il primo
/// nodo del provider con un traceroute ICMP (ping con TTL crescente, non servono privilegi di admin).
/// </summary>
public sealed class NetworkPathDiscovery(TimeSpan hopTimeout, int maxHops = 10)
{
    /// <summary>Destinazione del traceroute: serve solo un IP stabile e lontano.</summary>
    private static readonly IPAddress TraceTarget = IPAddress.Parse("1.1.1.1");

    private static readonly byte[] Payload = new byte[32];

    /// <summary>
    /// Il gateway predefinito dell'interfaccia che Windows usa per uscire su Internet, o null se non c'è rete.
    /// Non invia pacchetti: "connettere" un socket UDP chiede solo a Windows quale interfaccia userebbe.
    /// </summary>
    public static IPAddress? FindGateway()
    {
        IPAddress localAddress;
        try
        {
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            socket.Connect(new IPEndPoint(TraceTarget, 53));
            localAddress = ((IPEndPoint)socket.LocalEndPoint!).Address;
        }
        catch (SocketException)
        {
            return null; // nessuna route verso Internet: rete scollegata
        }

        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up)
            {
                continue;
            }

            var properties = nic.GetIPProperties();
            if (properties.UnicastAddresses.Any(a => a.Address.Equals(localAddress)))
            {
                return properties.GatewayAddresses
                    .Select(g => g.Address)
                    .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(IPAddress.Any));
            }
        }

        return null;
    }

    /// <summary>Router e primo nodo del provider. Richiede fino a <c>maxHops × hopTimeout</c>.</summary>
    public async Task<NetworkPath> DiscoverAsync(CancellationToken cancellationToken)
    {
        var gateway = FindGateway();
        if (gateway is null)
        {
            return NetworkPath.Empty;
        }

        var trace = await TraceRouteAsync(TraceTarget, maxHops, hopTimeout, cancellationToken).ConfigureAwait(false);
        var isp = NetworkPath.SelectIspHop(trace.Hops, gateway);
        return new NetworkPath(gateway, isp?.Address, isp?.Hop);
    }

    /// <summary>
    /// Traceroute ICMP: i nodi intermedi (<see cref="TraceRoute.Hops"/>[0] = TTL 1, null = nessuna risposta) e il
    /// salto a cui risponde la destinazione (null se non raggiunta entro <paramref name="maxHops"/>).
    /// </summary>
    public static async Task<TraceRoute> TraceRouteAsync(
        IPAddress target, int maxHops, TimeSpan hopTimeout, CancellationToken cancellationToken)
    {
        var hops = new List<IPAddress?>();
        using var ping = new Ping();
        for (var ttl = 1; ttl <= maxHops; ttl++)
        {
            PingReply reply;
            try
            {
                reply = await ping
                    .SendPingAsync(target, hopTimeout, Payload, new PingOptions(ttl, dontFragment: true), cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (PingException)
            {
                break; // rete caduta durante il traceroute
            }

            if (reply.Status == IPStatus.Success)
            {
                return new TraceRoute(hops, ttl);
            }

            hops.Add(reply.Status == IPStatus.TtlExpired ? reply.Address : null);
        }

        return new TraceRoute(hops, null);
    }
}

/// <param name="Hops">Nodi intermedi: [0] = TTL 1; null se quel nodo non ha risposto.</param>
/// <param name="DestinationHop">Il TTL con cui risponde la destinazione, o null se non raggiunta.</param>
public sealed record TraceRoute(IReadOnlyList<IPAddress?> Hops, int? DestinationHop);
