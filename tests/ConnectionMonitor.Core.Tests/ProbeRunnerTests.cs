using ConnectionMonitor.Core.Probing;

namespace ConnectionMonitor.Core.Tests;

public class ProbeRunnerTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 9, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Esegue_tutti_i_target_con_la_sonda_del_tipo_giusto()
    {
        var runner = new ProbeRunner([new FakeProbe(ProbeKind.Icmp, latencyMs: 12)], new FixedTime(Now));
        var targets = new[]
        {
            new ProbeTarget("A", ProbeKind.Icmp, "1.1.1.1"),
            new ProbeTarget("B", ProbeKind.Icmp, "8.8.8.8"),
        };

        var results = await runner.RunCycleAsync(targets, TestContext.Current.CancellationToken);

        results.Should().HaveCount(2);
        results.Should().OnlyContain(r => r.Success && r.LatencyMs == 12);
        results.Select(r => r.TargetName).Should().BeEquivalentTo("A", "B");
    }

    [Fact]
    public async Task Target_senza_sonda_registrata_diventa_un_fallimento()
    {
        var runner = new ProbeRunner([], new FixedTime(Now));

        var results = await runner.RunCycleAsync(
            [new ProbeTarget("DNS", ProbeKind.Dns, "1.1.1.1")],
            TestContext.Current.CancellationToken);

        results.Should().ContainSingle()
            .Which.Should().Match<ProbeResult>(r => !r.Success && r.Error!.Contains("Dns"));
    }

    [Fact]
    public async Task Una_sonda_che_lancia_eccezione_non_blocca_gli_altri_target()
    {
        var runner = new ProbeRunner(
            [new FakeProbe(ProbeKind.Icmp, latencyMs: 5), new ThrowingProbe(ProbeKind.Http)],
            new FixedTime(Now));

        var results = await runner.RunCycleAsync(
            [
                new ProbeTarget("ok", ProbeKind.Icmp, "1.1.1.1"),
                new ProbeTarget("rotta", ProbeKind.Http, "https://example.com"),
            ],
            TestContext.Current.CancellationToken);

        results.Single(r => r.TargetName == "ok").Success.Should().BeTrue();
        results.Single(r => r.TargetName == "rotta").Should()
            .Match<ProbeResult>(r => !r.Success && r.Error!.Contains("InvalidOperationException"));
    }

    private sealed class FakeProbe(ProbeKind kind, double latencyMs) : IProbe
    {
        public ProbeKind Kind => kind;

        public Task<ProbeResult> ExecuteAsync(ProbeTarget target, CancellationToken cancellationToken) =>
            Task.FromResult(ProbeResult.Ok(target, Now, latencyMs));
    }

    private sealed class ThrowingProbe(ProbeKind kind) : IProbe
    {
        public ProbeKind Kind => kind;

        public Task<ProbeResult> ExecuteAsync(ProbeTarget target, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("boom");
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
