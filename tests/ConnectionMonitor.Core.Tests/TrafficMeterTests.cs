using ConnectionMonitor.Core.Traffic;

namespace ConnectionMonitor.Core.Tests;

public class TrafficMeterTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 12, 20, 41, 0, TimeSpan.Zero);

    [Fact]
    public void La_velocita_e_la_media_degli_ultimi_secondi_completi()
    {
        var meter = new TrafficMeter();
        for (var s = 0; s < 5; s++)
        {
            meter.Record(Start.AddSeconds(s), "chrome", bytesIn: 1000, bytesOut: 100);
        }

        meter.Record(Start.AddSeconds(5.5), "chrome", 999_999, 0); // secondo in corso: non conta ancora
        meter.Record(Start.AddSeconds(2), "onedrive", 0, 5000);

        var rates = meter.Rates(Start.AddSeconds(5.7), window: 5);

        rates.Should().BeEquivalentTo([
            new ProcessRate("chrome", 1000, 100),
            new ProcessRate("onedrive", 0, 1000),
        ]);
    }

    [Fact]
    public void I_minuti_finiti_si_tolgono_una_volta_sola()
    {
        var meter = new TrafficMeter();
        meter.Record(Start.AddSeconds(10), "chrome", 100, 10);
        meter.Record(Start.AddSeconds(50), "chrome", 200, 20);
        meter.Record(Start.AddSeconds(70), "chrome", 1, 1); // minuto successivo, ancora in corso

        var taken = meter.TakeCompletedMinutes(Start.AddSeconds(75));

        taken.Should().Equal(new ProcessMinute(Start, "chrome", 300, 30));
        meter.TakeCompletedMinutes(Start.AddSeconds(75)).Should().BeEmpty();
        meter.PendingSince(Start).Should().Equal(new ProcessBytes("chrome", 1, 1));
        meter.TakeAll().Should().Equal(new ProcessMinute(Start.AddMinutes(1), "chrome", 1, 1));
    }

    [Fact]
    public void I_minuti_in_sospeso_rispettano_l_inizio_del_periodo()
    {
        var meter = new TrafficMeter();
        meter.Record(Start, "chrome", 100, 0);
        meter.Record(Start.AddMinutes(2), "chrome", 50, 0);

        meter.PendingSince(Start.AddMinutes(1)).Should().Equal(new ProcessBytes("chrome", 50, 0));
    }
}
