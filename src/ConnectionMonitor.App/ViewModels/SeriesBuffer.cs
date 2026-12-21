using CommunityToolkit.Mvvm.ComponentModel;
using ConnectionMonitor.App.Controls;
using ConnectionMonitor.App.Localization;

namespace ConnectionMonitor.App.ViewModels;

/// <summary>Un'opzione dei menu del grafico, con l'etichetta nella lingua corrente.</summary>
public abstract class ChartOption(string labelKey) : ObservableObject
{
    public string Label => Loc.T(labelKey);

    /// <summary>Da chiamare quando cambia la lingua, per aggiornare il testo nel menu.</summary>
    public void RefreshLabel() => OnPropertyChanged(nameof(Label));

    public override string ToString() => Label;
}

/// <summary>Intervallo di tempo selezionabile per il grafico.</summary>
/// <param name="bucket">Durata di un punto di latenza; zero = un punto per campione.</param>
/// <param name="statsBucket">
/// Durata di un punto di jitter e perdita: più larga, perché su pochi campioni la perdita vale solo 0% o 100%.
/// </param>
public sealed class ChartRange(string labelKey, TimeSpan window, TimeSpan bucket, TimeSpan statsBucket)
    : ChartOption(labelKey)
{
    public TimeSpan Window { get; } = window;

    public TimeSpan Bucket { get; } = bucket;

    public TimeSpan StatsBucket { get; } = statsBucket;
}

public enum ChartMetricKind
{
    Latency,
    Jitter,
    Loss,
}

/// <summary>Grandezza mostrata nel grafico.</summary>
/// <param name="minimumScale">Valore minimo del massimo dell'asse, così piccole variazioni non sembrano enormi.</param>
/// <param name="maximumScale">Valore massimo dell'asse (100 per le percentuali).</param>
public sealed class ChartMetric(
    string labelKey, ChartMetricKind kind, string unit, double minimumScale, double maximumScale = double.PositiveInfinity)
    : ChartOption(labelKey)
{
    public ChartMetricKind Kind { get; } = kind;

    public string Unit { get; } = unit;

    public double MinimumScale { get; } = minimumScale;

    public double MaximumScale { get; } = maximumScale;
}

/// <summary>
/// Punti di una serie del grafico aggregati in bucket allineati all'epoca Unix (come fa il servizio),
/// così lo storico scaricato e i campioni live si sommano negli stessi intervalli.
/// </summary>
public sealed class SeriesBuffer(TimeSpan bucket)
{
    /// <summary>Come nel servizio: oltre questa distanza due sonde non formano una coppia per il jitter.</summary>
    private static readonly TimeSpan MaxJitterGap = TimeSpan.FromMinutes(1);

    private readonly List<Accumulator> _buckets = [];
    private (DateTimeOffset Time, double LatencyMs)? _lastSuccess;

    public TimeSpan Bucket { get; } = bucket;

    /// <summary>Aggiunge un bucket già aggregato dal servizio.</summary>
    public void AddBucket(
        DateTimeOffset start, int samples, int successes, double? avgLatencyMs, double? jitterMs, int jitterCount) =>
        _buckets.Add(new Accumulator(start)
        {
            Samples = samples,
            Successes = successes,
            LatencySum = (avgLatencyMs ?? 0) * successes,
            JitterSum = (jitterMs ?? 0) * jitterCount,
            JitterCount = jitterCount,
        });

    /// <summary>Aggiunge un campione live; <paramref name="latencyMs"/> null = sonda fallita.</summary>
    public void AddSample(DateTimeOffset time, double? latencyMs)
    {
        var start = Bucket > TimeSpan.Zero ? AlignDown(time, Bucket) : time;
        var accumulator = _buckets.Count > 0 && _buckets[^1].Start == start ? _buckets[^1] : null;
        if (accumulator is null)
        {
            accumulator = new Accumulator(start);
            _buckets.Add(accumulator);
        }

        accumulator.Samples++;
        if (latencyMs is not { } ms)
        {
            _lastSuccess = null; // un fallimento interrompe la sequenza, come nel servizio
            return;
        }

        accumulator.Successes++;
        accumulator.LatencySum += ms;
        if (_lastSuccess is { } last && time - last.Time <= MaxJitterGap)
        {
            accumulator.JitterSum += Math.Abs(ms - last.LatencyMs);
            accumulator.JitterCount++;
        }

        _lastSuccess = (time, ms);
    }

    /// <summary>Elimina i bucket finiti prima di <paramref name="cutoff"/>.</summary>
    public void Trim(DateTimeOffset cutoff)
    {
        var firstToKeep = _buckets.FindIndex(b => b.Start + Bucket >= cutoff);
        _buckets.RemoveRange(0, firstToKeep < 0 ? _buckets.Count : firstToKeep);
    }

    /// <summary>
    /// Punti della grandezza richiesta. Se <paramref name="displayBucket"/> è più largo del bucket dei dati,
    /// i bucket vengono prima raggruppati.
    /// </summary>
    public ChartPoint[] ToPoints(ChartMetricKind metric, TimeSpan displayBucket)
    {
        var source = displayBucket > Bucket ? Regroup(displayBucket) : _buckets;
        return source.Select(b =>
        {
            var hasFailures = b.Successes < b.Samples;
            return metric switch
            {
                ChartMetricKind.Jitter => new ChartPoint(
                    b.Start, b.JitterCount > 0 ? b.JitterSum / b.JitterCount : null, hasFailures),
                // Le tacche dei fallimenti sarebbero ridondanti: la perdita è già il valore della linea.
                ChartMetricKind.Loss => new ChartPoint(
                    b.Start, b.Samples > 0 ? 100.0 * (b.Samples - b.Successes) / b.Samples : null, HasFailures: false),
                _ => new ChartPoint(b.Start, b.Successes > 0 ? b.LatencySum / b.Successes : null, hasFailures),
            };
        }).ToArray();
    }

    internal static DateTimeOffset AlignDown(DateTimeOffset time, TimeSpan bucket)
    {
        var sinceEpoch = time.UtcTicks - DateTimeOffset.UnixEpoch.UtcTicks;
        return new DateTimeOffset(time.UtcTicks - (sinceEpoch % bucket.Ticks), TimeSpan.Zero);
    }

    private List<Accumulator> Regroup(TimeSpan displayBucket)
    {
        var groups = new List<Accumulator>();
        foreach (var b in _buckets)
        {
            var start = AlignDown(b.Start, displayBucket);
            if (groups.Count == 0 || groups[^1].Start != start)
            {
                groups.Add(new Accumulator(start));
            }

            var group = groups[^1];
            group.Samples += b.Samples;
            group.Successes += b.Successes;
            group.LatencySum += b.LatencySum;
            group.JitterSum += b.JitterSum;
            group.JitterCount += b.JitterCount;
        }

        return groups;
    }

    private sealed class Accumulator(DateTimeOffset start)
    {
        public DateTimeOffset Start { get; } = start;

        public int Samples { get; set; }

        public int Successes { get; set; }

        public double LatencySum { get; set; }

        public double JitterSum { get; set; }

        public int JitterCount { get; set; }
    }
}
