namespace ConnectionMonitor.Core.Probing;

/// <summary>Tipo di sonda. Ogni tipo ha un'implementazione <see cref="IProbe"/> dedicata.</summary>
public enum ProbeKind
{
    Icmp,
    Dns,
    Http,
    Tcp,
}

/// <summary>Dove si trova un target lungo il percorso verso Internet.</summary>
public enum TargetRole
{
    /// <summary>Un servizio su Internet: decide se la connessione funziona.</summary>
    Internet,

    /// <summary>Il router di casa (gateway predefinito), trovato automaticamente.</summary>
    Gateway,

    /// <summary>Il primo router del provider dopo quello di casa, trovato automaticamente.</summary>
    Isp,
}

/// <summary>Una destinazione da monitorare (es. il gateway, 1.1.1.1, un sito).</summary>
/// <param name="Name">Nome univoco e leggibile, usato come chiave nello storico.</param>
/// <param name="Kind">Quale sonda usare.</param>
/// <param name="Address">
/// Icmp: host o IP. Dns: IP del resolver da interrogare. Http: URL completo.
/// </param>
/// <param name="Query">Solo Dns: il nome da risolvere (default www.google.com).</param>
/// <param name="Role">Posizione lungo il percorso; i target configurati sono su Internet.</param>
public sealed record ProbeTarget(
    string Name, ProbeKind Kind, string Address, string? Query = null, TargetRole Role = TargetRole.Internet);

/// <summary>
/// Scomposizione del tempo di una richiesta HTTP: risoluzione DNS, apertura TCP, negoziazione TLS (0 per http)
/// e attesa della risposta (dalla richiesta inviata al primo byte ricevuto).
/// </summary>
public sealed record HttpPhases(double DnsMs, double ConnectMs, double TlsMs, double ResponseMs)
{
    public double TotalMs => DnsMs + ConnectMs + TlsMs + ResponseMs;
}

/// <summary>Esito di una singola esecuzione di una sonda.</summary>
/// <param name="Phases">Solo sonde HTTP riuscite: in quali fasi è passato il tempo.</param>
public sealed record ProbeResult(
    string TargetName,
    ProbeKind Kind,
    DateTimeOffset Timestamp,
    bool Success,
    double? LatencyMs,
    string? Error,
    HttpPhases? Phases = null)
{
    public static ProbeResult Ok(ProbeTarget target, DateTimeOffset timestamp, double latencyMs) =>
        new(target.Name, target.Kind, timestamp, true, latencyMs, null);

    public static ProbeResult Ok(ProbeTarget target, DateTimeOffset timestamp, HttpPhases phases) =>
        new(target.Name, target.Kind, timestamp, true, phases.TotalMs, null, phases);

    public static ProbeResult Failed(ProbeTarget target, DateTimeOffset timestamp, string error) =>
        new(target.Name, target.Kind, timestamp, false, null, error);
}
