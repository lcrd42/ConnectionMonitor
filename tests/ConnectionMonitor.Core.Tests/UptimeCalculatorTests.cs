using ConnectionMonitor.Core.Analysis;

namespace ConnectionMonitor.Core.Tests;

public class UptimeCalculatorTests
{
    private static readonly DateTimeOffset Midnight = new(2026, 11, 9, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Senza_campioni_l_uptime_e_100()
    {
        UptimeCalculator.Compute(Midnight, Midnight.AddHours(10), null, []).UptimePercent.Should().Be(100);
    }

    [Fact]
    public void Il_periodo_osservato_parte_dal_primo_campione()
    {
        // Servizio avviato alle 08:00, ora sono le 10:00, 12 minuti di outage → 90%.
        var outage = new Outage(1, Midnight.AddHours(9), Midnight.AddHours(9).AddMinutes(12));

        var summary = UptimeCalculator.Compute(Midnight, Midnight.AddHours(10), Midnight.AddHours(8), [outage]);

        summary.Downtime.Should().Be(TimeSpan.FromMinutes(12));
        summary.UptimePercent.Should().BeApproximately(90, 0.0001);
    }

    [Fact]
    public void Outage_in_corso_e_outage_a_cavallo_della_mezzanotte_vengono_tagliati()
    {
        var acrossMidnight = new Outage(1, Midnight.AddMinutes(-30), Midnight.AddMinutes(30));
        var ongoing = new Outage(2, Midnight.AddMinutes(90), End: null);

        var summary = UptimeCalculator.Compute(
            Midnight, Midnight.AddHours(2), Midnight.AddHours(-5), [acrossMidnight, ongoing]);

        summary.Downtime.Should().Be(TimeSpan.FromMinutes(60));
        summary.UptimePercent.Should().BeApproximately(50, 0.0001);
    }

    [Fact]
    public void Sul_periodo_l_uptime_si_calcola_sul_tempo_monitorato()
    {
        // Una settimana, ma il servizio ha girato solo 10 ore: 30 minuti di outage → 95%, non 99,7%.
        var outage = new Outage(1, Midnight.AddDays(2), Midnight.AddDays(2).AddMinutes(30));

        var period = UptimeCalculator.ForPeriod(Midnight, Midnight.AddDays(7), TimeSpan.FromHours(10), [outage]);

        period.Downtime.Should().Be(TimeSpan.FromMinutes(30));
        period.UptimePercent.Should().BeApproximately(95, 0.0001);
    }

    [Fact]
    public void Sul_periodo_gli_outage_sono_tagliati_e_quelli_fuori_esclusi()
    {
        var before = new Outage(1, Midnight.AddHours(-3), Midnight.AddHours(-2));
        var acrossStart = new Outage(2, Midnight.AddMinutes(-10), Midnight.AddMinutes(20));
        var ongoing = new Outage(3, Midnight.AddMinutes(50), End: null);

        var period = UptimeCalculator.ForPeriod(
            Midnight, Midnight.AddHours(1), TimeSpan.FromHours(1), [before, acrossStart, ongoing]);

        period.Outages.Should().Equal(acrossStart, ongoing);
        period.Downtime.Should().Be(TimeSpan.FromMinutes(30)); // 20 + 10
    }

    [Fact]
    public void Sul_periodo_senza_dati_l_uptime_e_sconosciuto()
    {
        UptimeCalculator.ForPeriod(Midnight, Midnight.AddDays(1), TimeSpan.Zero, []).UptimePercent.Should().BeNull();
    }
}
