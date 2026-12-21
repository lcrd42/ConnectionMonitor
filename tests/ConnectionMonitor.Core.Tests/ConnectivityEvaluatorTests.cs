using ConnectionMonitor.Core.Analysis;
using ConnectionMonitor.Core.Configuration;
using ConnectionMonitor.Core.Probing;

namespace ConnectionMonitor.Core.Tests;

public class ConnectivityEvaluatorTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 9, 12, 0, 0, TimeSpan.Zero);
    private static readonly ProbeTarget A = new("A", ProbeKind.Icmp, "1.1.1.1");
    private static readonly ProbeTarget B = new("B", ProbeKind.Icmp, "8.8.8.8");
    private static readonly ProbeTarget Web = new("Web", ProbeKind.Http, "https://example.com");

    private readonly ConnectivityEvaluator _evaluator = new(new MonitorOptions
    {
        OutageThreshold = 2,
        RecoveryThreshold = 2,
        HighLatencyMs = 150,
    });

    private static ProbeResult Ok(ProbeTarget t, double ms = 20) => ProbeResult.Ok(t, T0, ms);

    private static ProbeResult Fail(ProbeTarget t) => ProbeResult.Failed(t, T0, "TimedOut");

    private static DateTimeOffset Cycle(int n) => T0.AddSeconds(5 * n);

    [Fact]
    public void Tutti_ok_e_online()
    {
        _evaluator.Evaluate([Ok(A), Ok(B)], Cycle(0)).State.Should().Be(ConnectionState.Online);
    }

    [Fact]
    public void Un_target_fallito_e_degraded()
    {
        _evaluator.Evaluate([Ok(A), Fail(B)], Cycle(0)).State.Should().Be(ConnectionState.Degraded);
    }

    [Fact]
    public void Latenza_icmp_alta_e_degraded_ma_http_lento_no()
    {
        _evaluator.Evaluate([Ok(A, 300), Ok(B)], Cycle(0)).State.Should().Be(ConnectionState.Degraded);
        _evaluator.Evaluate([Ok(A), Ok(Web, 400)], Cycle(1)).State.Should().Be(ConnectionState.Online);
    }

    [Fact]
    public void Un_solo_ciclo_offline_non_apre_un_outage()
    {
        var e = _evaluator.Evaluate([Fail(A), Fail(B)], Cycle(0));

        e.State.Should().Be(ConnectionState.Offline);
        e.InOutage.Should().BeFalse();
        e.Transition.Should().BeNull();

        _evaluator.Evaluate([Ok(A), Ok(B)], Cycle(1)).Transition.Should().BeNull();
    }

    [Fact]
    public void Outage_inizia_al_primo_ciclo_offline_e_finisce_al_primo_online()
    {
        _evaluator.Evaluate([Fail(A), Fail(B)], Cycle(0)).Transition.Should().BeNull();
        var started = _evaluator.Evaluate([Fail(A), Fail(B)], Cycle(1));
        // Nessun router tra i risultati: come se non ci fosse proprio una rete locale.
        started.Transition.Should().Be(new OutageTransition.Started(Cycle(0), FaultLocation.LocalNetwork));
        started.InOutage.Should().BeTrue();

        _evaluator.Evaluate([Fail(A), Fail(B)], Cycle(2)).Transition.Should().BeNull();

        // Una ripresa di un solo ciclo non chiude l'outage.
        _evaluator.Evaluate([Ok(A), Fail(B)], Cycle(3)).InOutage.Should().BeTrue();
        _evaluator.Evaluate([Fail(A), Fail(B)], Cycle(4)).InOutage.Should().BeTrue();

        _evaluator.Evaluate([Ok(A), Ok(B)], Cycle(5)).Transition.Should().BeNull();
        var ended = _evaluator.Evaluate([Ok(A), Ok(B)], Cycle(6));
        ended.Transition.Should().Be(new OutageTransition.Ended(Cycle(5)));
        ended.InOutage.Should().BeFalse();
    }

    private static readonly ProbeTarget Router = new("Router", ProbeKind.Icmp, "192.168.1.1", Role: TargetRole.Gateway);
    private static readonly ProbeTarget Isp = new("Provider", ProbeKind.Icmp, "10.0.0.1", Role: TargetRole.Isp);

    private static readonly Dictionary<string, TargetRole> Roles = new()
    {
        [Router.Name] = TargetRole.Gateway,
        [Isp.Name] = TargetRole.Isp,
    };

    [Fact]
    public void Router_e_provider_non_decidono_lo_stato()
    {
        // Un router che ignora i ping non rende degradata una connessione che funziona.
        var e = _evaluator.Evaluate([Fail(Router), Fail(Isp), Ok(A), Ok(B)], Cycle(0), Roles);

        e.State.Should().Be(ConnectionState.Online);
        e.Fault.Should().Be(FaultLocation.Unknown);
    }

    [Theory]
    [InlineData(false, false, FaultLocation.LocalNetwork)]
    [InlineData(true, false, FaultLocation.Isp)]
    [InlineData(true, true, FaultLocation.Internet)]
    public void Internet_giu_localizza_il_guasto_sul_primo_tratto_muto(
        bool routerOk, bool ispOk, FaultLocation expected)
    {
        var e = _evaluator.Evaluate(
            [routerOk ? Ok(Router) : Fail(Router), ispOk ? Ok(Isp) : Fail(Isp), Fail(A), Fail(B)], Cycle(0), Roles);

        e.State.Should().Be(ConnectionState.Offline);
        e.Fault.Should().Be(expected);
    }

    [Fact]
    public void Router_ok_e_provider_sconosciuto_indica_il_provider()
    {
        _evaluator.Evaluate([Ok(Router), Fail(A), Fail(B)], Cycle(0), Roles).Fault.Should().Be(FaultLocation.Isp);
    }

    [Fact]
    public void L_outage_registra_la_causa_del_ciclo_che_lo_apre()
    {
        _evaluator.Evaluate([Ok(Router), Fail(Isp), Fail(A), Fail(B)], Cycle(0), Roles);
        var started = _evaluator.Evaluate([Ok(Router), Fail(Isp), Fail(A), Fail(B)], Cycle(1), Roles);

        started.Transition.Should().Be(new OutageTransition.Started(Cycle(0), FaultLocation.Isp));
    }

    [Fact]
    public void Senza_scoperta_del_percorso_la_causa_resta_sconosciuta()
    {
        var evaluator = new ConnectivityEvaluator(new MonitorOptions { DiscoverNetworkPath = false });

        evaluator.Evaluate([Fail(A), Fail(B)], Cycle(0)).Fault.Should().Be(FaultLocation.Unknown);
    }
}
