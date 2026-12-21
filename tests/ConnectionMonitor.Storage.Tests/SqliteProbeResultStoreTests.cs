using ConnectionMonitor.Core.Analysis;
using ConnectionMonitor.Core.Probing;
using ConnectionMonitor.Core.Storage;
using Dapper;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;

namespace ConnectionMonitor.Storage.Tests;

public sealed class SqliteProbeResultStoreTests : IDisposable
{
    private static readonly DateTimeOffset Minute0 = new(2026, 11, 9, 12, 0, 0, TimeSpan.Zero);
    private static readonly ProbeTarget Target = new("Cloudflare", ProbeKind.Icmp, "1.1.1.1");

    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"cm-test-{Guid.NewGuid():N}.db");
    private readonly SqliteProbeResultStore _store;

    public SqliteProbeResultStoreTests()
    {
        _store = new SqliteProbeResultStore(Options.Create(new StorageOptions
        {
            DatabasePath = _dbPath,
            RawRetention = TimeSpan.FromDays(7),
            MinuteRollupRetention = TimeSpan.FromDays(90),
        }));
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Initialize_e_idempotente_anche_in_parallelo()
    {
        await Task.WhenAll(_store.InitializeAsync(Ct), _store.InitializeAsync(Ct));
        await _store.InitializeAsync(Ct);

        (await QueryAsync<long>("PRAGMA user_version;")).Single().Should().Be(8);
        // L'indice per target (v1) viene tolto dalla v8: moltiplicava le scritture su disco.
        (await QueryAsync<string>("SELECT name FROM sqlite_master WHERE type = 'index' AND tbl_name = 'probe_results';"))
            .Should().Equal("ix_probe_results_ts");
    }

    [Fact]
    public async Task Il_traffico_dello_stesso_minuto_si_somma_e_si_legge_per_programma()
    {
        await _store.InitializeAsync(Ct);
        await _store.SaveTrafficAsync(
            [new(Minute0, "chrome", 100, 10), new(Minute0.AddMinutes(1), "chrome", 50, 5), new(Minute0, "onedrive", 0, 900)], Ct);
        await _store.SaveTrafficAsync([new(Minute0, "chrome", 1, 1)], Ct); // stesso minuto, salvato più tardi

        var all = await _store.GetTrafficAsync(Minute0, Ct);
        var fromSecondMinute = await _store.GetTrafficAsync(Minute0.AddSeconds(90), Ct); // arrotonda al minuto

        all.Should().BeEquivalentTo([
            new Core.Traffic.ProcessBytes("chrome", 151, 16),
            new Core.Traffic.ProcessBytes("onedrive", 0, 900),
        ]);
        fromSecondMinute.Should().Equal(new Core.Traffic.ProcessBytes("chrome", 50, 5));
    }

    [Fact]
    public async Task Migrazione_v4_calcola_il_jitter_degli_aggregati_esistenti()
    {
        // Database alla v3: aggregati senza jitter, dati grezzi ancora presenti.
        var m0 = Minute0.ToUnixTimeMilliseconds();
        await ExecuteAsync(
            $"""
            CREATE TABLE probe_results (id INTEGER PRIMARY KEY, target TEXT NOT NULL, kind TEXT NOT NULL,
                ts_ms INTEGER NOT NULL, success INTEGER NOT NULL, latency_ms REAL, error TEXT);
            CREATE TABLE probe_rollup_1m (target TEXT NOT NULL, kind TEXT NOT NULL, bucket_ms INTEGER NOT NULL,
                samples INTEGER NOT NULL, successes INTEGER NOT NULL, latency_min REAL, latency_avg REAL,
                latency_max REAL, PRIMARY KEY (target, bucket_ms)) WITHOUT ROWID;
            CREATE TABLE outages (id INTEGER PRIMARY KEY, start_ms INTEGER NOT NULL, end_ms INTEGER);
            INSERT INTO probe_results (target, kind, ts_ms, success, latency_ms) VALUES
                ('X', 'Icmp', {m0 + 1000}, 1, 10), ('X', 'Icmp', {m0 + 3000}, 1, 16), ('X', 'Icmp', {m0 + 5000}, 1, 12);
            INSERT INTO probe_rollup_1m VALUES ('X', 'Icmp', {m0}, 3, 3, 10, 12.67, 16);
            PRAGMA user_version = 3;
            """);

        await _store.InitializeAsync(Ct);

        var row = (await QueryAsync<RollupRow>("SELECT * FROM probe_rollup_1m;")).Single();
        row.jitter_sum.Should().Be(10); // |16-10| + |12-16|
        row.jitter_count.Should().Be(2);
    }

    [Fact]
    public async Task Migrazione_da_v1_aggiunge_la_tabella_outage_senza_perdere_dati()
    {
        // Simula un database creato dalla Fase 0 (solo schema v1).
        await using (var connection = new SqliteConnection($"Data Source={_dbPath};Pooling=False"))
        {
            await connection.OpenAsync(Ct);
            await connection.ExecuteAsync(
                """
                CREATE TABLE probe_results (id INTEGER PRIMARY KEY, target TEXT NOT NULL, kind TEXT NOT NULL,
                    ts_ms INTEGER NOT NULL, success INTEGER NOT NULL, latency_ms REAL, error TEXT);
                CREATE TABLE probe_rollup_1m (target TEXT NOT NULL, kind TEXT NOT NULL, bucket_ms INTEGER NOT NULL,
                    samples INTEGER NOT NULL, successes INTEGER NOT NULL, latency_min REAL, latency_avg REAL,
                    latency_max REAL, PRIMARY KEY (target, bucket_ms)) WITHOUT ROWID;
                INSERT INTO probe_results (target, kind, ts_ms, success, latency_ms) VALUES ('X', 'Icmp', 1, 1, 5);
                PRAGMA user_version = 1;
                """);
        }

        await _store.InitializeAsync(Ct);

        (await QueryAsync<long>("PRAGMA user_version;")).Single().Should().Be(8);
        (await QueryAsync<long>("SELECT COUNT(*) FROM probe_results;")).Single().Should().Be(1);
        (await QueryAsync<long>("SELECT COUNT(*) FROM outages;")).Single().Should().Be(0);
    }

    [Fact]
    public async Task GetResults_restituisce_i_campioni_in_ordine_dal_limite_in_poi()
    {
        await _store.InitializeAsync(Ct);
        await _store.SaveAsync(
            [
                ProbeResult.Failed(Target, Minute0.AddSeconds(10), "TimedOut"),
                ProbeResult.Ok(Target, Minute0.AddSeconds(5), 12.5),
                ProbeResult.Ok(Target, Minute0.AddSeconds(-30), 99),
            ],
            Ct);

        var results = await _store.GetResultsAsync(Minute0, Ct);

        results.Should().Equal(
            ProbeResult.Ok(Target, Minute0.AddSeconds(5), 12.5),
            ProbeResult.Failed(Target, Minute0.AddSeconds(10), "TimedOut"));
        (await _store.GetFirstSampleTimeAsync(Minute0, Ct)).Should().Be(Minute0.AddSeconds(5));
    }

    [Fact]
    public async Task Le_fasi_http_vengono_salvate_e_rilette()
    {
        await _store.InitializeAsync(Ct);
        var web = new ProbeTarget("Web", ProbeKind.Http, "https://example.com/");
        var withPhases = ProbeResult.Ok(web, Minute0, new HttpPhases(40.5, 30, 55.25, 48));

        await _store.SaveAsync([withPhases, ProbeResult.Ok(Target, Minute0, 12)], Ct);

        (await _store.GetResultsAsync(Minute0, Ct)).Should().BeEquivalentTo(
            [withPhases, ProbeResult.Ok(Target, Minute0, 12)]);
    }

    [Fact]
    public async Task Outage_si_aprono_chiudono_e_filtrano_per_data()
    {
        await _store.InitializeAsync(Ct);
        var old = await _store.StartOutageAsync(Minute0.AddDays(-2), FaultLocation.Unknown, Ct);
        await _store.EndOutageAsync(old, Minute0.AddDays(-2).AddMinutes(1), Ct);
        var closed = await _store.StartOutageAsync(Minute0.AddMinutes(1), FaultLocation.LocalNetwork, Ct);
        await _store.EndOutageAsync(closed, Minute0.AddMinutes(3), Ct);
        var ongoing = await _store.StartOutageAsync(Minute0.AddMinutes(10), FaultLocation.Isp, Ct);

        var outages = await _store.GetOutagesAsync(Minute0, Ct);

        outages.Should().Equal(
            new Outage(closed, Minute0.AddMinutes(1), Minute0.AddMinutes(3), FaultLocation.LocalNetwork),
            new Outage(ongoing, Minute0.AddMinutes(10), null, FaultLocation.Isp));
    }

    [Fact]
    public async Task Outage_rimasto_aperto_viene_chiuso_all_ultimo_campione()
    {
        await _store.InitializeAsync(Ct);
        var id = await _store.StartOutageAsync(Minute0, FaultLocation.Unknown, Ct);
        await _store.SaveAsync(
            [
                ProbeResult.Failed(Target, Minute0.AddSeconds(5), "TimedOut"),
                ProbeResult.Failed(Target, Minute0.AddSeconds(40), "TimedOut"),
            ],
            Ct);

        await _store.CloseDanglingOutagesAsync(Ct);

        (await _store.GetOutagesAsync(Minute0, Ct)).Should().ContainSingle()
            .Which.Should().Be(new Outage(id, Minute0, Minute0.AddSeconds(40)));
    }

    [Fact]
    public async Task Rollup_aggrega_solo_i_minuti_conclusi()
    {
        await _store.InitializeAsync(Ct);
        await _store.SaveAsync(
            [
                ProbeResult.Ok(Target, Minute0.AddSeconds(5), 10),
                ProbeResult.Ok(Target, Minute0.AddSeconds(35), 30),
                ProbeResult.Failed(Target, Minute0.AddSeconds(50), "TimedOut"),
                // Minuto successivo, ancora "in corso" rispetto a now: non va aggregato.
                ProbeResult.Ok(Target, Minute0.AddMinutes(1).AddSeconds(5), 99),
            ],
            Ct);

        await _store.RunMaintenanceAsync(Minute0.AddMinutes(1).AddSeconds(30), Ct);

        var rows = (await QueryAsync<RollupRow>("SELECT * FROM probe_rollup_1m;")).ToList();
        rows.Should().ContainSingle();
        var row = rows[0];
        row.bucket_ms.Should().Be(Minute0.ToUnixTimeMilliseconds());
        row.samples.Should().Be(3);
        row.successes.Should().Be(2);
        row.latency_min.Should().Be(10);
        row.latency_max.Should().Be(30);
        row.latency_avg.Should().Be(20);
        row.jitter_sum.Should().Be(20); // |30-10|; il fallimento non forma coppie
        row.jitter_count.Should().Be(1);
    }

    [Fact]
    public async Task Rollup_ripetuto_non_duplica_e_completa_il_bucket()
    {
        await _store.InitializeAsync(Ct);
        await _store.SaveAsync([ProbeResult.Ok(Target, Minute0.AddSeconds(5), 10)], Ct);
        await _store.RunMaintenanceAsync(Minute0.AddMinutes(1), Ct);

        // Un campione arrivato in ritardo nello stesso minuto, poi una seconda manutenzione.
        await _store.SaveAsync([ProbeResult.Ok(Target, Minute0.AddSeconds(55), 20)], Ct);
        await _store.RunMaintenanceAsync(Minute0.AddMinutes(2), Ct);

        var rows = (await QueryAsync<RollupRow>("SELECT * FROM probe_rollup_1m;")).ToList();
        rows.Should().ContainSingle().Which.samples.Should().Be(2);
    }

    [Fact]
    public async Task Storico_con_bucket_sotto_il_minuto_aggrega_i_dati_grezzi()
    {
        await _store.InitializeAsync(Ct);
        await _store.SaveAsync(
            [
                ProbeResult.Ok(Target, Minute0.AddSeconds(1), 10),
                ProbeResult.Ok(Target, Minute0.AddSeconds(4), 30),
                ProbeResult.Failed(Target, Minute0.AddSeconds(8), "TimedOut"),
                ProbeResult.Failed(Target, Minute0.AddSeconds(12), "TimedOut"),
            ],
            Ct);

        var history = await _store.GetHistoryAsync(Minute0, TimeSpan.FromSeconds(10), Ct);

        history.Buckets.Should().Equal(
            new LatencyBucket(Target.Name, ProbeKind.Icmp, Minute0, 3, 2, 20, JitterMs: 20, JitterCount: 1),
            new LatencyBucket(Target.Name, ProbeKind.Icmp, Minute0.AddSeconds(10), 1, 0, null));
        history.LastSampleTime.Should().Be(Minute0.AddSeconds(12));
    }

    [Fact]
    public async Task Storico_a_bucket_di_minuti_unisce_aggregati_e_dati_grezzi_recenti()
    {
        await _store.InitializeAsync(Ct);
        await _store.SaveAsync(
            [
                ProbeResult.Ok(Target, Minute0.AddSeconds(5), 10),
                ProbeResult.Ok(Target, Minute0.AddMinutes(1).AddSeconds(5), 20),
                ProbeResult.Failed(Target, Minute0.AddMinutes(1).AddSeconds(30), "TimedOut"),
            ],
            Ct);
        // Aggrega i primi due minuti, poi elimina i grezzi già aggregati per dimostrare che lo storico
        // li legge dagli aggregati.
        await _store.RunMaintenanceAsync(Minute0.AddMinutes(2), Ct);
        await ExecuteAsync($"DELETE FROM probe_results WHERE ts_ms < {Minute0.AddMinutes(2).ToUnixTimeMilliseconds()};");
        // Minuto in corso, non ancora aggregato: deve arrivare dai dati grezzi.
        await _store.SaveAsync(
            [
                ProbeResult.Ok(Target, Minute0.AddMinutes(2).AddSeconds(5), 40),
                ProbeResult.Ok(Target, Minute0.AddMinutes(4).AddSeconds(5), 50),
            ],
            Ct);

        var history = await _store.GetHistoryAsync(Minute0, TimeSpan.FromMinutes(3), Ct);

        history.Buckets.Should().Equal(
            // 10 (minuto 0) + 20 e un fallimento (minuto 1) + 40 (minuto 2, grezzo)
            // Jitter: solo |20-10| (minuto 1, dagli aggregati). 40 non ha un precedente vicino: i grezzi
            // prima sono stati cancellati; 50 dista 2 minuti da 40, oltre il limite per formare una coppia.
            new LatencyBucket(
                Target.Name, ProbeKind.Icmp, Minute0, 4, 3, (10 + 20 + 40) / 3.0, JitterMs: 10, JitterCount: 1),
            new LatencyBucket(Target.Name, ProbeKind.Icmp, Minute0.AddMinutes(3), 1, 1, 50));
        history.LastSampleTime.Should().Be(Minute0.AddMinutes(4).AddSeconds(5));
    }

    [Fact]
    public async Task Statistiche_del_periodo_uniscono_aggregati_e_dati_grezzi()
    {
        await _store.InitializeAsync(Ct);
        var web = new ProbeTarget("Web", ProbeKind.Http, "https://example.com/");
        await _store.SaveAsync(
            [
                ProbeResult.Ok(Target, Minute0.AddSeconds(5), 10),
                ProbeResult.Ok(Target, Minute0.AddSeconds(35), 30),
                ProbeResult.Failed(Target, Minute0.AddMinutes(1).AddSeconds(5), "TimedOut"),
            ],
            Ct);
        // Aggrega i primi due minuti e cancella i grezzi: devono arrivare dagli aggregati.
        await _store.RunMaintenanceAsync(Minute0.AddMinutes(2), Ct);
        await ExecuteAsync($"DELETE FROM probe_results WHERE ts_ms < {Minute0.AddMinutes(2).ToUnixTimeMilliseconds()};");
        await _store.SaveAsync(
            [
                ProbeResult.Ok(Target, Minute0.AddMinutes(4).AddSeconds(5), 50),
                ProbeResult.Ok(web, Minute0.AddMinutes(4).AddSeconds(5), new HttpPhases(10, 20, 30, 40)),
                ProbeResult.Ok(web, Minute0.AddMinutes(4).AddSeconds(7), new HttpPhases(30, 40, 50, 60)),
                // Fuori dal periodo richiesto.
                ProbeResult.Ok(Target, Minute0.AddMinutes(9), 999),
            ],
            Ct);

        var period = await _store.GetPeriodStatsAsync(Minute0, Minute0.AddMinutes(5), Ct);

        period.MonitoredTime.Should().Be(TimeSpan.FromMinutes(3)); // minuti 0, 1 e 4
        period.Targets.Should().Equal(
            // 10, 30 (aggregato) e 50 (grezzo); un fallimento. Jitter solo |30-10|: 50 è troppo lontano.
            new TargetPeriodStats(Target.Name, ProbeKind.Icmp, 4, 3, 30, 10, 50, 20, null),
            new TargetPeriodStats(
                web.Name, ProbeKind.Http, 2, 2, (100 + 180) / 2.0, 100, 180, 80, new HttpPhases(20, 30, 40, 50)));
    }

    [Fact]
    public async Task Storico_vuoto_non_ha_ultimo_campione()
    {
        await _store.InitializeAsync(Ct);

        var history = await _store.GetHistoryAsync(Minute0, TimeSpan.FromMinutes(1), Ct);

        history.Buckets.Should().BeEmpty();
        history.LastSampleTime.Should().BeNull();
    }

    [Fact]
    public async Task Retention_elimina_i_campioni_grezzi_troppo_vecchi()
    {
        await _store.InitializeAsync(Ct);
        await _store.SaveAsync(
            [
                ProbeResult.Ok(Target, Minute0, 10),
                ProbeResult.Ok(Target, Minute0.AddDays(8), 10),
            ],
            Ct);

        await _store.RunMaintenanceAsync(Minute0.AddDays(8).AddMinutes(5), Ct);

        (await QueryAsync<long>("SELECT COUNT(*) FROM probe_results;")).Single().Should().Be(1);
    }

    private async Task<IEnumerable<T>> QueryAsync<T>(string sql)
    {
        await using var connection = new SqliteConnection($"Data Source={_dbPath};Pooling=False");
        await connection.OpenAsync(Ct);
        return await connection.QueryAsync<T>(sql);
    }

    private async Task ExecuteAsync(string sql)
    {
        await using var connection = new SqliteConnection($"Data Source={_dbPath};Pooling=False");
        await connection.OpenAsync(Ct);
        await connection.ExecuteAsync(sql);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            File.Delete(_dbPath + suffix);
        }
    }

#pragma warning disable IDE1006 // nomi delle colonne SQL
    private sealed record RollupRow(
        string target,
        string kind,
        long bucket_ms,
        long samples,
        long successes,
        double? latency_min,
        double? latency_avg,
        double? latency_max,
        double? jitter_sum,
        long jitter_count);
#pragma warning restore IDE1006
}
