namespace ConnectionMonitor.Core.Diagnostics;

/// <summary>Fase del test sotto carico: a riposo, poi con la linea piena in download, poi in upload.</summary>
public enum LoadPhase
{
    Idle,
    Download,
    Upload,
}

/// <summary>Verso chi si misura la latenza durante il test.</summary>
public enum LoadTestTarget
{
    Router,
    Provider,
    Internet,
}

/// <summary>Un ping del test: <see cref="LatencyMs"/> è null se non è tornato.</summary>
public sealed record LoadSample(LoadPhase Phase, LoadTestTarget Target, double? LatencyMs);

/// <summary>Latenza mediana di una fase (null se meno di metà dei ping è tornata) e ping persi.</summary>
public sealed record PhaseLatency(double? MedianMs, double LossPercent, int Samples);

public sealed record TargetUnderLoad(LoadTestTarget Target, PhaseLatency Idle, PhaseLatency Download, PhaseLatency Upload)
{
    public PhaseLatency For(LoadPhase phase) => phase switch
    {
        LoadPhase.Download => Download,
        LoadPhase.Upload => Upload,
        _ => Idle,
    };

    /// <summary>Quanto sale la latenza mediana con la linea piena; null se una delle due non è misurabile.</summary>
    public double? IncreaseMs(LoadPhase phase) => Idle.MedianMs is { } idle && For(phase).MedianMs is { } loaded
        ? Math.Max(0, loaded - idle)
        : null;
}

public enum LoadVerdict
{
    /// <summary>Non si è riusciti a generare traffico o a misurare la latenza a riposo.</summary>
    Inconclusive,
    Stable,
    MildBufferbloat,
    SevereBufferbloat,

    /// <summary>La latenza sale già verso il router: il problema è nella rete di casa (Wi-Fi, router).</summary>
    LocalNetwork,
}

/// <summary>
/// Esito del test. <see cref="WorstPhase"/> e <see cref="WorstIncreaseMs"/> dicono dove la latenza sale di più
/// (l'aumento è null se, con la linea piena, la maggior parte dei ping non è tornata).
/// </summary>
public sealed record LoadTestReport(
    double? DownloadMbps,
    double? UploadMbps,
    IReadOnlyList<TargetUnderLoad> Targets,
    LoadVerdict Verdict,
    LoadPhase? WorstPhase,
    double? WorstIncreaseMs);

/// <summary>
/// Interpreta il test sotto carico. Il bufferbloat è la coda che si forma quando la linea è piena: i pacchetti
/// aspettano in un buffer troppo grande e la latenza di tutto il resto sale. Si giudica sulla latenza verso
/// Internet (attraversa tutte le code), o verso il provider se Internet non risponde a riposo; il router serve a
/// capire se la coda è già nella rete di casa.
/// </summary>
public static class LoadTestAnalyzer
{
    /// <summary>Aumenti sotto questa soglia non si notano nemmeno nei giochi e nelle videochiamate.</summary>
    public const double MildThresholdMs = 30;

    /// <summary>Oltre questa soglia il ritardo si sente in tutto (pagine, chiamate, giochi).</summary>
    public const double SevereThresholdMs = 100;

    /// <summary>Con la linea piena, perdere almeno questa quota di ping vuol dire code lunghe secondi.</summary>
    private const double SevereLossPercent = 50;

    public static LoadTestReport Analyze(IEnumerable<LoadSample> samples, double? downloadMbps, double? uploadMbps)
    {
        var all = samples.ToList();
        var targets = Enum.GetValues<LoadTestTarget>()
            .Where(t => all.Any(s => s.Target == t))
            .Select(t => new TargetUnderLoad(
                t, Measure(all, t, LoadPhase.Idle), Measure(all, t, LoadPhase.Download), Measure(all, t, LoadPhase.Upload)))
            .ToList();

        // Una fase conta solo se ha davvero riempito la linea: senza traffico la latenza "stabile" non dice nulla.
        var loaded = new List<LoadPhase>();
        if (downloadMbps > 0)
        {
            loaded.Add(LoadPhase.Download);
        }

        if (uploadMbps > 0)
        {
            loaded.Add(LoadPhase.Upload);
        }

        var reference = targets.FirstOrDefault(t => t.Target == LoadTestTarget.Internet && t.Idle.MedianMs is not null)
                        ?? targets.FirstOrDefault(t => t.Target == LoadTestTarget.Provider && t.Idle.MedianMs is not null);
        if (loaded.Count == 0 || reference is null)
        {
            return new LoadTestReport(downloadMbps, uploadMbps, targets, LoadVerdict.Inconclusive, null, null);
        }

        // Fase peggiore: quella in cui i ping si perdono in massa, altrimenti quella con l'aumento maggiore.
        var worst = loaded
            .OrderByDescending(p => IsFlooded(reference, p))
            .ThenByDescending(p => reference.IncreaseMs(p) ?? 0)
            .First();
        var increase = reference.IncreaseMs(worst);

        var router = targets.FirstOrDefault(t => t.Target == LoadTestTarget.Router);
        var localPhase = router is null ? null : loaded
            .Where(p => router.IncreaseMs(p) >= MildThresholdMs)
            .OrderByDescending(p => router.IncreaseMs(p))
            .Select(p => (LoadPhase?)p)
            .FirstOrDefault();
        if (localPhase is { } local)
        {
            return new LoadTestReport(
                downloadMbps, uploadMbps, targets, LoadVerdict.LocalNetwork, local, router!.IncreaseMs(local));
        }

        var verdict = IsFlooded(reference, worst) || increase >= SevereThresholdMs ? LoadVerdict.SevereBufferbloat
            : increase >= MildThresholdMs ? LoadVerdict.MildBufferbloat
            : LoadVerdict.Stable;
        return new LoadTestReport(downloadMbps, uploadMbps, targets, verdict, worst, increase);
    }

    /// <summary>Con la linea piena si perde gran parte dei ping, mentre a riposo no.</summary>
    private static bool IsFlooded(TargetUnderLoad target, LoadPhase phase) =>
        target.For(phase).LossPercent >= SevereLossPercent && target.Idle.LossPercent < SevereLossPercent;

    private static PhaseLatency Measure(List<LoadSample> samples, LoadTestTarget target, LoadPhase phase)
    {
        var mine = samples.Where(s => s.Target == target && s.Phase == phase).ToList();
        if (mine.Count == 0)
        {
            return new PhaseLatency(null, 0, 0);
        }

        var replies = mine.Where(s => s.LatencyMs is not null).Select(s => s.LatencyMs!.Value).Order().ToList();
        var loss = 100.0 * (mine.Count - replies.Count) / mine.Count;

        // Se torna meno di metà dei ping, la mediana delle sole risposte sarebbe ottimista: meglio non darla.
        double? median = replies.Count * 2 < mine.Count ? null
            : replies.Count % 2 == 1 ? replies[replies.Count / 2]
            : (replies[(replies.Count / 2) - 1] + replies[replies.Count / 2]) / 2;
        return new PhaseLatency(median, loss, mine.Count);
    }
}
