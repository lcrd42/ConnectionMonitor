using ConnectionMonitor.Core.Diagnostics;

namespace ConnectionMonitor.Core.Tests;

public class AdapterAdvisorTests
{
    private static AdapterSetting OnOff(string keyword, string name, bool on) =>
        new(keyword, name, on ? "1" : "0", on ? "Abilitato" : "Disabilitato", ["0", "1"], ["Disabilitato", "Abilitato"]);

    private static AdapterSetting SpeedDuplex(string value) => new(
        "*SpeedDuplex", "Velocità e duplex", value, value == "0" ? "Auto Negotiation" : "100 Mbps Full Duplex",
        ["0", "1", "2", "3", "4", "6"],
        ["Auto Negotiation", "10 Mbps Half Duplex", "10 Mbps Full Duplex", "100 Mbps Half Duplex", "100 Mbps Full Duplex", "1.0 Gbps Full Duplex"]);

    private static NetworkAdapter Ethernet(long speed = 1_000_000_000, bool connected = true, params AdapterSetting[] settings) =>
        new("Ethernet", "Realtek PCIe GbE Family Controller", IsWireless: false, connected, speed, settings);

    [Fact]
    public void Una_scheda_gia_a_posto_non_riceve_consigli()
    {
        var adapter = Ethernet(settings:
        [
            SpeedDuplex("0"),
            OnOff("*EEE", "Ethernet a risparmio energetico", on: false),
            OnOff("EnableGreenEthernet", "Green Ethernet", on: false),
            OnOff("GigaLite", "Gigabit Lite", on: true), // attivo ma il collegamento è a 1 Gbps: nessun effetto
        ]);

        AdapterAdvisor.Advise([adapter]).Should().BeEmpty();
    }

    [Fact]
    public void Consiglia_negoziazione_automatica_e_risparmio_energetico_spento()
    {
        var adapter = Ethernet(settings:
        [
            SpeedDuplex("4"),
            OnOff("*EEE", "Ethernet a risparmio energetico", on: true),
            OnOff("PowerSavingMode", "Power Saving Mode", on: true),
        ]);

        AdapterAdvisor.Advise([adapter]).Should().Equal(
            new AdapterAdvice("Ethernet", AdviceReason.ForcedSpeedDuplex, "Velocità e duplex", "100 Mbps Full Duplex", "Auto Negotiation"),
            new AdapterAdvice("Ethernet", AdviceReason.EnergyEfficientEthernet, "Ethernet a risparmio energetico", "Abilitato", "Disabilitato"),
            new AdapterAdvice("Ethernet", AdviceReason.VendorPowerSaving, "Power Saving Mode", "Abilitato", "Disabilitato"));
    }

    [Fact]
    public void Collegamento_a_100_mbps_su_scheda_gigabit_fa_controllare_il_cavo()
    {
        var advice = AdapterAdvisor.Advise([Ethernet(speed: 100_000_000, settings: [SpeedDuplex("0")])]);

        advice.Should().ContainSingle().Which.Should().Be(
            new AdapterAdvice("Ethernet", AdviceReason.SlowLink, null, "100 Mbps", "1 Gbps"));
    }

    [Fact]
    public void Gigabit_lite_si_segnala_solo_se_il_collegamento_e_sotto_il_gigabit()
    {
        var advice = AdapterAdvisor.Advise(
            [Ethernet(speed: 500_000_000, settings: [SpeedDuplex("0"), OnOff("GigaLite", "Gigabit Lite", on: true)])]);

        advice.Should().ContainSingle().Which.Reason.Should().Be(AdviceReason.GigaLite);
    }

    [Fact]
    public void Jumbo_frame_attivi_vanno_riportati_a_1514()
    {
        var jumbo = new AdapterSetting("*JumboPacket", "Jumbo Frame", "9014", "9KB MTU", ["1514", "4088", "9014"], ["Disabilitato", "4KB MTU", "9KB MTU"]);

        AdapterAdvisor.Advise([Ethernet(settings: [jumbo])]).Should().ContainSingle().Which.Should().Be(
            new AdapterAdvice("Ethernet", AdviceReason.JumboFrames, "Jumbo Frame", "9KB MTU", "Disabilitato"));
    }

    [Fact]
    public void Le_schede_scollegate_sono_ignorate()
    {
        AdapterAdvisor.Advise([Ethernet(connected: false, settings: [OnOff("*EEE", "EEE", on: true)])]).Should().BeEmpty();
    }

    [Theory]
    [InlineData("1. No Preference", true)]
    [InlineData("2. Prefer 2.4GHz band", false)] // scelta esplicita dell'utente: si rispetta
    [InlineData("3. Prefer 5GHz band", false)]
    public void Wifi_senza_preferenza_di_banda_consiglia_i_5_ghz(string current, bool expectAdvice)
    {
        string[] displays = ["1. No Preference", "2. Prefer 2.4GHz band", "3. Prefer 5GHz band"];
        var value = Array.IndexOf(displays, current).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var band = new AdapterSetting("RoamingPreferredBandType", "Preferred Band", value, current, ["0", "1", "2"], displays);
        var wifi = new NetworkAdapter("Wi-Fi", "Intel(R) Wi-Fi 6E AX210", IsWireless: true, IsConnected: true, 866_000_000, [band]);

        var advice = AdapterAdvisor.Advise([wifi]);

        if (expectAdvice)
        {
            advice.Should().ContainSingle().Which.Should().Be(
                new AdapterAdvice("Wi-Fi", AdviceReason.PreferFiveGhz, "Preferred Band", "1. No Preference", "3. Prefer 5GHz band"));
        }
        else
        {
            advice.Should().BeEmpty();
        }
    }
}
