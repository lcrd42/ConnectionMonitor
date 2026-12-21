using ConnectionMonitor.Core.Diagnostics;

namespace ConnectionMonitor.Core.Tests;

public class LoadTestAnalyzerTests
{
    private static IEnumerable<LoadSample> Pings(LoadTestTarget target, LoadPhase phase, params double?[] latencies) =>
        latencies.Select(l => new LoadSample(phase, target, l));

    private static IEnumerable<LoadSample> Line(LoadTestTarget target, double idle, double download, double upload) =>
        Pings(target, LoadPhase.Idle, idle, idle, idle)
            .Concat(Pings(target, LoadPhase.Download, download, download, download))
            .Concat(Pings(target, LoadPhase.Upload, upload, upload, upload));

    [Fact]
    public void Latenza_quasi_uguale_sotto_carico_e_stabile()
    {
        var samples = Line(LoadTestTarget.Router, 1, 1, 1).Concat(Line(LoadTestTarget.Internet, 12, 20, 15));

        var report = LoadTestAnalyzer.Analyze(samples, downloadMbps: 250, uploadMbps: 50);

        report.Verdict.Should().Be(LoadVerdict.Stable);
        report.WorstPhase.Should().Be(LoadPhase.Download);
        report.WorstIncreaseMs.Should().Be(8);
    }

    [Theory]
    [InlineData(60, LoadVerdict.MildBufferbloat)]
    [InlineData(400, LoadVerdict.SevereBufferbloat)]
    public void L_aumento_verso_Internet_decide_la_gravita(double upload, LoadVerdict expected)
    {
        var samples = Line(LoadTestTarget.Router, 1, 1, 2).Concat(Line(LoadTestTarget.Internet, 12, 15, upload));

        var report = LoadTestAnalyzer.Analyze(samples, 250, 50);

        report.Verdict.Should().Be(expected);
        report.WorstPhase.Should().Be(LoadPhase.Upload);
        report.WorstIncreaseMs.Should().Be(upload - 12);
    }

    [Fact]
    public void Ping_persi_in_massa_sotto_carico_sono_bufferbloat_forte()
    {
        var samples = Pings(LoadTestTarget.Internet, LoadPhase.Idle, 12, 12, 12)
            .Concat(Pings(LoadTestTarget.Internet, LoadPhase.Download, null, null, 900, null))
            .Concat(Pings(LoadTestTarget.Internet, LoadPhase.Upload, 14, 14, 14));

        var report = LoadTestAnalyzer.Analyze(samples, 250, 50);

        report.Verdict.Should().Be(LoadVerdict.SevereBufferbloat);
        report.WorstPhase.Should().Be(LoadPhase.Download);
        report.WorstIncreaseMs.Should().BeNull();
        report.Targets.Single().Download.LossPercent.Should().Be(75);
    }

    [Fact]
    public void Se_sale_gia_verso_il_router_il_problema_e_in_casa()
    {
        var samples = Line(LoadTestTarget.Router, 2, 80, 3).Concat(Line(LoadTestTarget.Internet, 12, 95, 15));

        var report = LoadTestAnalyzer.Analyze(samples, 250, 50);

        report.Verdict.Should().Be(LoadVerdict.LocalNetwork);
        report.WorstPhase.Should().Be(LoadPhase.Download);
        report.WorstIncreaseMs.Should().Be(78);
    }

    [Fact]
    public void Senza_traffico_generato_il_test_non_e_valido()
    {
        var samples = Line(LoadTestTarget.Internet, 12, 12, 12);

        LoadTestAnalyzer.Analyze(samples, downloadMbps: null, uploadMbps: 0).Verdict.Should().Be(LoadVerdict.Inconclusive);
    }

    [Fact]
    public void Una_fase_senza_traffico_non_conta()
    {
        // L'upload non è riuscito: la sua latenza alta non va attribuita al bufferbloat.
        var samples = Line(LoadTestTarget.Internet, 12, 14, 500);

        var report = LoadTestAnalyzer.Analyze(samples, downloadMbps: 250, uploadMbps: null);

        report.Verdict.Should().Be(LoadVerdict.Stable);
        report.WorstPhase.Should().Be(LoadPhase.Download);
    }

    [Fact]
    public void Se_Internet_non_risponde_a_riposo_usa_il_provider()
    {
        var samples = Line(LoadTestTarget.Provider, 20, 160, 22)
            .Concat(Pings(LoadTestTarget.Internet, LoadPhase.Idle, null, null, null));

        var report = LoadTestAnalyzer.Analyze(samples, 250, 50);

        report.Verdict.Should().Be(LoadVerdict.SevereBufferbloat);
        report.WorstIncreaseMs.Should().Be(140);
    }
}
