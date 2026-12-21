using ConnectionMonitor.Core.Analysis;
using ConnectionMonitor.Core.Probing;
using ConnectionMonitor.Core.Storage;

namespace ConnectionMonitor.Core.Tests;

public class HourlyQualityTests
{
    private static readonly TimeZoneInfo Rome = TimeZoneInfo.FindSystemTimeZoneById("W. Europe Standard Time");

    private static LatencyBucket Bucket(string target, DateTimeOffset start, int samples, int successes, double? latency,
        double? jitter = null, int jitterCount = 0) =>
        new(target, ProbeKind.Icmp, start, samples, successes, latency, jitter, jitterCount);

    [Fact]
    public void Raggruppa_per_giorno_e_ora_locali_sommando_i_target()
    {
        // 19:00 UTC del 10 novembre = 20:00 a Roma (ora solare, +1).
        var start = new DateTimeOffset(2026, 11, 10, 19, 0, 0, TimeSpan.Zero);
        var buckets = new[]
        {
            Bucket("Cloudflare", start, samples: 100, successes: 100, latency: 20, jitter: 4, jitterCount: 90),
            Bucket("Google", start, samples: 100, successes: 98, latency: 30, jitter: 10, jitterCount: 10),
        };

        var map = HourlyQuality.Build(buckets, Rome);

        var cell = map.Cells.Should().ContainSingle().Subject;
        cell.Day.Should().Be(new DateOnly(2026, 11, 10));
        cell.Hour.Should().Be(20);
        cell.Quality.Samples.Should().Be(200);
        cell.Quality.LossPercent.Should().Be(1);
        cell.Quality.AvgLatencyMs.Should().BeApproximately((20 * 100 + 30 * 98) / 198.0, 1e-9);
        cell.Quality.JitterMs.Should().BeApproximately((4 * 90 + 10 * 10) / 100.0, 1e-9);
    }

    [Fact]
    public void La_media_per_fascia_oraria_unisce_i_giorni()
    {
        var monday = new DateTimeOffset(2026, 11, 9, 19, 0, 0, TimeSpan.Zero);
        var buckets = new[]
        {
            Bucket("Cloudflare", monday, 100, 100, 20, 2, 99),
            Bucket("Cloudflare", monday.AddDays(1), 100, 100, 40, 12, 99),
            Bucket("Cloudflare", monday.AddHours(-17), 100, 100, 15, 1, 99), // 03:00 di lunedì
        };

        var map = HourlyQuality.Build(buckets, Rome);

        map.Cells.Should().HaveCount(3);
        map.ByHour[20]!.AvgLatencyMs.Should().Be(30);
        map.ByHour[20]!.JitterMs.Should().Be(7);
        map.ByHour[3]!.Samples.Should().Be(100);
        map.ByHour[12].Should().BeNull();
    }

    [Fact]
    public void Un_ora_tutta_fallita_ha_perdita_ma_non_latenza()
    {
        var buckets = new[] { Bucket("Cloudflare", new DateTimeOffset(2026, 11, 10, 8, 0, 0, TimeSpan.Zero), 50, 0, null) };

        var quality = HourlyQuality.Build(buckets, Rome).Cells.Single().Quality;

        quality.LossPercent.Should().Be(100);
        quality.AvgLatencyMs.Should().BeNull();
        quality.JitterMs.Should().BeNull();
    }
}
