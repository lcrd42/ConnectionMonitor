using ConnectionMonitor.Core.Analysis;
using ConnectionMonitor.Core.Probing;

namespace ConnectionMonitor.Core.Tests;

public class RollingStatisticsTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 9, 12, 0, 0, TimeSpan.Zero);
    private static readonly ProbeTarget A = new("A", ProbeKind.Icmp, "1.1.1.1");
    private static readonly ProbeTarget B = new("B", ProbeKind.Icmp, "8.8.8.8");

    private readonly RollingStatistics _stats = new(TimeSpan.FromMinutes(5));

    private static ProbeResult Ok(ProbeTarget t, int second, double ms) => ProbeResult.Ok(t, T0.AddSeconds(second), ms);

    private static ProbeResult Fail(ProbeTarget t, int second) => ProbeResult.Failed(t, T0.AddSeconds(second), "TimedOut");

    [Fact]
    public void Calcola_media_jitter_e_perdita()
    {
        _stats.Add([Ok(A, 0, 10), Ok(A, 2, 14), Ok(A, 4, 12), Fail(A, 6)], T0.AddSeconds(6));

        var s = _stats.Get("A")!;

        s.Samples.Should().Be(4);
        s.Failures.Should().Be(1);
        s.LossPercent.Should().Be(25);
        s.AvgLatencyMs.Should().Be(12);
        s.JitterMs.Should().Be(3); // |14-10| e |12-14| → media 3
    }

    [Fact]
    public void Il_jitter_non_unisce_sonde_separate_da_un_fallimento()
    {
        _stats.Add([Ok(A, 0, 10), Fail(A, 2), Ok(A, 4, 100), Ok(A, 6, 102)], T0.AddSeconds(6));

        _stats.Get("A")!.JitterMs.Should().Be(2); // solo |102-100|, non |100-10|
    }

    [Fact]
    public void Senza_due_sonde_riuscite_consecutive_il_jitter_e_assente()
    {
        _stats.Add([Ok(A, 0, 10), Fail(A, 2)], T0.AddSeconds(2));

        var s = _stats.Get("A")!;
        s.JitterMs.Should().BeNull();
        s.AvgLatencyMs.Should().Be(10);
    }

    [Fact]
    public void Media_delle_fasi_http_sulle_sole_sonde_riuscite()
    {
        var web = new ProbeTarget("Web", ProbeKind.Http, "https://example.com/");
        _stats.Add(
            [
                ProbeResult.Ok(web, T0, new HttpPhases(10, 20, 30, 40)),
                ProbeResult.Ok(web, T0.AddSeconds(2), new HttpPhases(30, 40, 50, 60)),
                ProbeResult.Failed(web, T0.AddSeconds(4), "Timeout (TLS)"),
            ],
            T0.AddSeconds(4));

        _stats.Get("Web")!.AvgPhases.Should().Be(new HttpPhases(20, 30, 40, 50));
        _stats.Add([Ok(A, 6, 10)], T0.AddSeconds(6));
        _stats.Get("A")!.AvgPhases.Should().BeNull();
    }

    [Fact]
    public void Scarta_i_risultati_fuori_dalla_finestra()
    {
        _stats.Add([Fail(A, 0), Ok(B, 0, 5)], T0);
        _stats.Add([Ok(A, 400, 20)], T0.AddSeconds(400));

        var s = _stats.Get("A")!;
        s.Samples.Should().Be(1);
        s.Failures.Should().Be(0);
        // B non ha più risultati nella finestra: sparisce (es. target tolto dalla configurazione).
        _stats.Get("B").Should().BeNull();
        _stats.GetAll().Select(x => x.TargetName).Should().Equal("A");
    }
}
