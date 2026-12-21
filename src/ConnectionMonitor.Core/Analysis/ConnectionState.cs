namespace ConnectionMonitor.Core.Analysis;

public enum ConnectionState
{
    /// <summary>Nessun ciclo ancora completato.</summary>
    Unknown,

    /// <summary>Tutti i target su Internet rispondono con latenza normale.</summary>
    Online,

    /// <summary>Alcuni target su Internet falliscono, o la loro latenza ICMP è sopra soglia.</summary>
    Degraded,

    /// <summary>Tutti i target su Internet falliscono.</summary>
    Offline,
}

/// <summary>Dove si trova probabilmente il guasto quando Internet non risponde.</summary>
public enum FaultLocation
{
    /// <summary>Nessun guasto, o non è possibile dirlo.</summary>
    Unknown,

    /// <summary>Il router di casa non risponde (o non c'è proprio una rete): Wi-Fi, cavo o router.</summary>
    LocalNetwork,

    /// <summary>Il router risponde ma il provider no (o non è noto): modem, linea o provider.</summary>
    Isp,

    /// <summary>Router e provider rispondono, Internet no: il problema è oltre il provider.</summary>
    Internet,
}

/// <summary>
/// Un periodo di disconnessione. <see cref="End"/> è null finché è in corso;
/// <see cref="Cause"/> è dove si trovava il guasto quando è iniziato.
/// </summary>
public sealed record Outage(long Id, DateTimeOffset Start, DateTimeOffset? End, FaultLocation Cause = FaultLocation.Unknown)
{
    public TimeSpan DurationUntil(DateTimeOffset now) => (End ?? now) - Start;
}
