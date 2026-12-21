using ConnectionMonitor.Core.Probing;

namespace ConnectionMonitor.Core.Configuration;

/// <summary>Sezione "Monitor" di appsettings.json.</summary>
public sealed class MonitorOptions
{
    public const string SectionName = "Monitor";

    /// <summary>Ogni quanto eseguire un ciclo completo di sonde.</summary>
    public TimeSpan Interval { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>Timeout per singola sonda. Deve essere minore di <see cref="Interval"/>.</summary>
    public TimeSpan ProbeTimeout { get; set; } = TimeSpan.FromSeconds(1.5);

    /// <summary>Cicli consecutivi con tutti i target falliti prima di dichiarare un outage.</summary>
    public int OutageThreshold { get; set; } = 3;

    /// <summary>Cicli consecutivi con almeno un target raggiungibile prima di chiudere un outage.</summary>
    public int RecoveryThreshold { get; set; } = 2;

    /// <summary>Latenza ICMP oltre la quale lo stato diventa "Degraded".</summary>
    public double HighLatencyMs { get; set; } = 150;

    /// <summary>Finestra su cui calcolare jitter, perdita e media mostrati per ogni target.</summary>
    public TimeSpan StatsWindow { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Trova da solo router e primo nodo del provider e li controlla insieme ai target, per capire dove si
    /// trova un guasto. Disattivandolo le interruzioni restano rilevate, ma senza causa.
    /// </summary>
    public bool DiscoverNetworkPath { get; set; } = true;

    /// <summary>
    /// Controlla se il traffico DNS viene intercettato lungo la strada (stesso calendario del percorso di rete).
    /// </summary>
    public bool CheckDnsInterception { get; set; } = true;

    /// <summary>
    /// Legge il traffico per programma dagli eventi di rete di Windows. Disattivandolo il resto del monitoraggio
    /// continua uguale, ma la scheda del traffico resta vuota.
    /// </summary>
    public bool TrafficPerProcess { get; set; } = true;

    /// <summary>Ogni quanto ripetere il traceroute che trova il primo nodo del provider.</summary>
    public TimeSpan PathRefreshInterval { get; set; } = TimeSpan.FromMinutes(10);

    public List<ProbeTarget> Targets { get; set; } = [];
}
