namespace ConnectionMonitor.Core.Probing;

/// <summary>
/// Una sonda esegue una misura verso un target. Le implementazioni non devono lanciare eccezioni
/// per errori di rete: li riportano come <see cref="ProbeResult.Failed"/>.
/// </summary>
public interface IProbe
{
    ProbeKind Kind { get; }

    Task<ProbeResult> ExecuteAsync(ProbeTarget target, CancellationToken cancellationToken);
}
