using ConnectionMonitor.Core.Traffic;

namespace ConnectionMonitor.Core.Storage;

/// <summary>Storico del traffico per programma, a minuti.</summary>
public interface ITrafficStore
{
    /// <summary>Somma i minuti a quelli già salvati (lo stesso minuto può arrivare in più volte).</summary>
    Task SaveTrafficAsync(IReadOnlyCollection<ProcessMinute> minutes, CancellationToken cancellationToken);

    /// <summary>Totale per programma dei minuti da <paramref name="from"/> in poi.</summary>
    Task<IReadOnlyList<ProcessBytes>> GetTrafficAsync(DateTimeOffset from, CancellationToken cancellationToken);
}
