namespace ConnectionMonitor.Core.Traffic;

/// <summary>Byte scambiati da un programma: ricevuti (download) e inviati (upload).</summary>
public sealed record ProcessBytes(string Process, long BytesIn, long BytesOut);

/// <summary>Traffico di un programma in un minuto (per lo storico).</summary>
public sealed record ProcessMinute(DateTimeOffset Minute, string Process, long BytesIn, long BytesOut);

/// <summary>Velocità attuale di un programma, in byte al secondo.</summary>
public sealed record ProcessRate(string Process, double InPerSecond, double OutPerSecond);

/// <summary>
/// Conta il traffico per programma. Tiene i secondi recenti per la velocità attuale e i minuti non ancora salvati
/// per lo storico. Thread-safe: gli eventi arrivano dal thread di lettura di Windows, le letture dal servizio.
/// </summary>
public sealed class TrafficMeter
{
    /// <summary>Secondi tenuti in memoria per la velocità attuale.</summary>
    private const int KeptSeconds = 30;

    private readonly Lock _lock = new();
    private readonly Dictionary<long, Dictionary<string, (long In, long Out)>> _seconds = [];
    private readonly Dictionary<long, Dictionary<string, (long In, long Out)>> _minutes = [];

    public void Record(DateTimeOffset time, string process, long bytesIn, long bytesOut)
    {
        var second = time.ToUnixTimeSeconds();
        lock (_lock)
        {
            Add(_seconds, second, process, bytesIn, bytesOut);
            Add(_minutes, second / 60 * 60, process, bytesIn, bytesOut);

            // Pulizia dei secondi vecchi: al massimo una volta per secondo nuovo, quindi costa poco.
            if (_seconds.Count > KeptSeconds + 5)
            {
                foreach (var old in _seconds.Keys.Where(s => s <= second - KeptSeconds).ToList())
                {
                    _seconds.Remove(old);
                }
            }
        }
    }

    /// <summary>Velocità media negli ultimi <paramref name="window"/> secondi completi (il secondo in corso è parziale).</summary>
    public IReadOnlyList<ProcessRate> Rates(DateTimeOffset now, int window = 5)
    {
        var current = now.ToUnixTimeSeconds();
        lock (_lock)
        {
            return _seconds
                .Where(s => s.Key >= current - window && s.Key < current)
                .SelectMany(s => s.Value)
                .GroupBy(p => p.Key)
                .Select(g => new ProcessRate(g.Key, (double)g.Sum(p => p.Value.In) / window, (double)g.Sum(p => p.Value.Out) / window))
                .ToList();
        }
    }

    /// <summary>Toglie e restituisce i minuti finiti (prima di <paramref name="now"/>), da salvare nello storico.</summary>
    public IReadOnlyList<ProcessMinute> TakeCompletedMinutes(DateTimeOffset now) =>
        Take(minute => minute + 60 <= now.ToUnixTimeSeconds());

    /// <summary>Toglie e restituisce tutto, anche il minuto in corso (alla chiusura del servizio).</summary>
    public IReadOnlyList<ProcessMinute> TakeAll() => Take(_ => true);

    /// <summary>Totali dei minuti non ancora salvati a partire da <paramref name="from"/>, da sommare allo storico.</summary>
    public IReadOnlyList<ProcessBytes> PendingSince(DateTimeOffset from)
    {
        var fromMinute = from.ToUnixTimeSeconds() / 60 * 60;
        lock (_lock)
        {
            return _minutes
                .Where(m => m.Key >= fromMinute)
                .SelectMany(m => m.Value)
                .GroupBy(p => p.Key)
                .Select(g => new ProcessBytes(g.Key, g.Sum(p => p.Value.In), g.Sum(p => p.Value.Out)))
                .ToList();
        }
    }

    private List<ProcessMinute> Take(Func<long, bool> include)
    {
        lock (_lock)
        {
            var taken = _minutes.Keys.Where(include).OrderBy(m => m).ToList();
            var result = taken
                .SelectMany(m => _minutes[m].Select(p =>
                    new ProcessMinute(DateTimeOffset.FromUnixTimeSeconds(m), p.Key, p.Value.In, p.Value.Out)))
                .ToList();
            foreach (var minute in taken)
            {
                _minutes.Remove(minute);
            }

            return result;
        }
    }

    private static void Add(
        Dictionary<long, Dictionary<string, (long In, long Out)>> slots, long key, string process, long bytesIn, long bytesOut)
    {
        if (!slots.TryGetValue(key, out var byProcess))
        {
            byProcess = [];
            slots[key] = byProcess;
        }

        var (current, currentOut) = byProcess.GetValueOrDefault(process);
        byProcess[process] = (current + bytesIn, currentOut + bytesOut);
    }
}
