using ConnectionMonitor.Core.Analysis;
using ConnectionMonitor.Core.Probing;

namespace ConnectionMonitor.Core.Storage;

/// <summary>Persistenza dei risultati delle sonde, degli outage e loro aggregazione nel tempo.</summary>
public interface IProbeResultStore
{
    /// <summary>Crea o aggiorna lo schema del database. Idempotente e thread-safe.</summary>
    Task InitializeAsync(CancellationToken cancellationToken);

    Task SaveAsync(IReadOnlyCollection<ProbeResult> results, CancellationToken cancellationToken);

    /// <summary>Campioni grezzi a partire da <paramref name="from"/>, in ordine cronologico.</summary>
    Task<IReadOnlyList<ProbeResult>> GetResultsAsync(DateTimeOffset from, CancellationToken cancellationToken);

    /// <summary>
    /// Campioni da <paramref name="from"/> aggregati in intervalli di durata <paramref name="bucket"/>
    /// (allineati all'epoca Unix), in ordine cronologico. Con bucket multipli del minuto usa gli aggregati
    /// a 1 minuto, che restano disponibili più a lungo dei dati grezzi.
    /// </summary>
    Task<LatencyHistory> GetHistoryAsync(DateTimeOffset from, TimeSpan bucket, CancellationToken cancellationToken);

    /// <summary>
    /// Statistiche per target nell'intervallo [<paramref name="from"/>, <paramref name="to"/>) e tempo monitorato,
    /// dagli aggregati a 1 minuto dove esistono e dai dati grezzi per il resto.
    /// </summary>
    Task<PeriodStats> GetPeriodStatsAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken);

    /// <summary>Timestamp del primo campione a partire da <paramref name="from"/>, se esiste.</summary>
    Task<DateTimeOffset?> GetFirstSampleTimeAsync(DateTimeOffset from, CancellationToken cancellationToken);

    /// <summary>Aggrega i dati grezzi in bucket da 1 minuto ed elimina i dati oltre la retention.</summary>
    Task RunMaintenanceAsync(DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>Registra l'inizio di un outage, con il punto del percorso dove si trova il guasto, e ne restituisce l'id.</summary>
    Task<long> StartOutageAsync(DateTimeOffset start, FaultLocation cause, CancellationToken cancellationToken);

    Task EndOutageAsync(long id, DateTimeOffset end, CancellationToken cancellationToken);

    /// <summary>Outage che si sovrappongono all'intervallo che parte da <paramref name="from"/>.</summary>
    Task<IReadOnlyList<Outage>> GetOutagesAsync(DateTimeOffset from, CancellationToken cancellationToken);

    /// <summary>
    /// Chiude gli outage rimasti aperti da un'esecuzione precedente (servizio fermato o crash durante
    /// un outage), usando come fine l'ultimo campione registrato dopo il loro inizio.
    /// </summary>
    Task CloseDanglingOutagesAsync(CancellationToken cancellationToken);
}
