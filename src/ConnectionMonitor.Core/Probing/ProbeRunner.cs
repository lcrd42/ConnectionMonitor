namespace ConnectionMonitor.Core.Probing;

/// <summary>Esegue in parallelo un ciclo di sonde su tutti i target configurati.</summary>
public sealed class ProbeRunner
{
    private readonly Dictionary<ProbeKind, IProbe> _probes;
    private readonly TimeProvider _time;

    public ProbeRunner(IEnumerable<IProbe> probes, TimeProvider time)
    {
        _probes = probes.ToDictionary(p => p.Kind);
        _time = time;
    }

    public async Task<IReadOnlyList<ProbeResult>> RunCycleAsync(
        IEnumerable<ProbeTarget> targets,
        CancellationToken cancellationToken)
    {
        var tasks = targets.Select(t => RunOneAsync(t, cancellationToken));
        return await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    private async Task<ProbeResult> RunOneAsync(ProbeTarget target, CancellationToken cancellationToken)
    {
        if (!_probes.TryGetValue(target.Kind, out var probe))
        {
            return ProbeResult.Failed(target, _time.GetUtcNow(), $"Nessuna sonda registrata per {target.Kind}");
        }

        try
        {
            return await probe.ExecuteAsync(target, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Una sonda difettosa non deve fermare il ciclo degli altri target.
            return ProbeResult.Failed(target, _time.GetUtcNow(), $"{ex.GetType().Name}: {ex.Message}");
        }
    }
}
