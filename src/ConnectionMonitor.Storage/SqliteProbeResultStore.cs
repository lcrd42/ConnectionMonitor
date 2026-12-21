using ConnectionMonitor.Core.Analysis;
using ConnectionMonitor.Core.Probing;
using ConnectionMonitor.Core.Storage;
using ConnectionMonitor.Core.Traffic;
using Dapper;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;

namespace ConnectionMonitor.Storage;

/// <summary>
/// Storage su SQLite (WAL). I campioni grezzi finiscono in <c>probe_results</c>;
/// la manutenzione li aggrega in <c>probe_rollup_1m</c> e applica la retention.
/// I timestamp sono salvati come millisecondi Unix UTC.
/// </summary>
public sealed class SqliteProbeResultStore : IProbeResultStore, ITrafficStore
{
    private const long MinuteMs = 60_000;

    /// <summary>
    /// Due sonde riuscite contano per il jitter solo se distano al massimo così: oltre (servizio fermo,
    /// PC in standby) la differenza di latenza non dice nulla sulla stabilità della connessione.
    /// </summary>
    private const long MaxJitterGapMs = 60_000;

    /// <summary>
    /// Campioni grezzi con <c>delta</c> = |differenza di latenza| rispetto alla sonda precedente dello stesso
    /// target, se entrambe riuscite e vicine (vedi <see cref="MaxJitterGapMs"/>). Il filtro deve includere
    /// un margine prima dell'intervallo voluto, perché il primo campione trovi il suo precedente.
    /// </summary>
    private static string RawWithDelta(string where) =>
        $"""
        SELECT target, kind, ts_ms, success, latency_ms,
               CASE WHEN success = 1
                     AND LAG(success) OVER w = 1
                     AND ts_ms - LAG(ts_ms) OVER w <= {MaxJitterGapMs}
                    THEN ABS(latency_ms - LAG(latency_ms) OVER w) END AS delta
        FROM probe_results
        WHERE {where}
        WINDOW w AS (PARTITION BY target ORDER BY ts_ms)
        """;

    /// <summary>Migrazioni in ordine: l'indice + 1 è la versione dello schema (PRAGMA user_version).</summary>
    private static readonly string[] Migrations =
    [
        // v1: campioni grezzi e aggregati a 1 minuto
        """
        CREATE TABLE IF NOT EXISTS probe_results (
            id          INTEGER PRIMARY KEY,
            target      TEXT    NOT NULL,
            kind        TEXT    NOT NULL,
            ts_ms       INTEGER NOT NULL,
            success     INTEGER NOT NULL,
            latency_ms  REAL,
            error       TEXT
        );
        CREATE INDEX IF NOT EXISTS ix_probe_results_ts ON probe_results (ts_ms);
        CREATE INDEX IF NOT EXISTS ix_probe_results_target_ts ON probe_results (target, ts_ms);

        CREATE TABLE IF NOT EXISTS probe_rollup_1m (
            target       TEXT    NOT NULL,
            kind         TEXT    NOT NULL,
            bucket_ms    INTEGER NOT NULL,
            samples      INTEGER NOT NULL,
            successes    INTEGER NOT NULL,
            latency_min  REAL,
            latency_avg  REAL,
            latency_max  REAL,
            PRIMARY KEY (target, bucket_ms)
        ) WITHOUT ROWID;
        """,

        // v2: outage
        """
        CREATE TABLE IF NOT EXISTS outages (
            id        INTEGER PRIMARY KEY,
            start_ms  INTEGER NOT NULL,
            end_ms    INTEGER
        );
        CREATE INDEX IF NOT EXISTS ix_outages_start ON outages (start_ms);
        """,

        // v3: lo storico legge gli aggregati per intervallo di tempo, su tutti i target
        """
        CREATE INDEX IF NOT EXISTS ix_probe_rollup_1m_bucket ON probe_rollup_1m (bucket_ms);
        """,

        // v4: jitter negli aggregati (somma e numero delle differenze, per poterli ri-aggregare),
        // ricalcolato per i minuti di cui esistono ancora i dati grezzi.
        $"""
        ALTER TABLE probe_rollup_1m ADD COLUMN jitter_sum REAL;
        ALTER TABLE probe_rollup_1m ADD COLUMN jitter_count INTEGER NOT NULL DEFAULT 0;
        WITH src AS ({RawWithDelta("1 = 1")}),
        agg AS (
            SELECT target, (ts_ms / {MinuteMs}) * {MinuteMs} AS bucket_ms, SUM(delta) AS js, COUNT(delta) AS jc
            FROM src
            GROUP BY target, bucket_ms
        )
        UPDATE probe_rollup_1m
        SET jitter_sum = agg.js, jitter_count = agg.jc
        FROM agg
        WHERE agg.target = probe_rollup_1m.target AND agg.bucket_ms = probe_rollup_1m.bucket_ms;
        """,

        // v5: dove si trovava il guasto (router, provider, Internet); NULL per gli outage precedenti
        """
        ALTER TABLE outages ADD COLUMN cause TEXT;
        """,

        // v6: fasi delle sonde HTTP (DNS, TCP, TLS, risposta); NULL per le altre sonde e i campioni precedenti
        """
        ALTER TABLE probe_results ADD COLUMN dns_ms REAL;
        ALTER TABLE probe_results ADD COLUMN connect_ms REAL;
        ALTER TABLE probe_results ADD COLUMN tls_ms REAL;
        ALTER TABLE probe_results ADD COLUMN response_ms REAL;
        """,

        // v7: traffico per programma, a minuti
        """
        CREATE TABLE IF NOT EXISTS traffic_1m (
            bucket_ms  INTEGER NOT NULL,
            process    TEXT    NOT NULL,
            bytes_in   INTEGER NOT NULL,
            bytes_out  INTEGER NOT NULL,
            PRIMARY KEY (bucket_ms, process)
        ) WITHOUT ROWID;
        """,

        // v8: nessuna query filtra per target; l'indice faceva riscrivere una pagina per target a ogni ciclo
        // (scritture su disco circa triple) e spingeva le letture recenti a scorrere tutta la tabella.
        """
        DROP INDEX IF EXISTS ix_probe_results_target_ts;
        """,
    ];

    private readonly StorageOptions _options;
    private readonly string _connectionString;
    private readonly SemaphoreSlim _initLock = new(1, 1);
    private bool _initialized;

    public SqliteProbeResultStore(IOptions<StorageOptions> options)
    {
        _options = options.Value;
        DatabasePath = _options.ResolveDatabasePath();
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Pooling = true,
        }.ToString();
    }

    public string DatabasePath { get; }

    public async Task InitializeAsync(CancellationToken cancellationToken)
    {
        // Più worker possono chiamarlo all'avvio: lo schema viene creato una sola volta.
        await _initLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_initialized)
            {
                await MigrateAsync(cancellationToken).ConfigureAwait(false);
                _initialized = true;
            }
        }
        finally
        {
            _initLock.Release();
        }
    }

    private async Task MigrateAsync(CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(DatabasePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await connection.ExecuteAsync("PRAGMA journal_mode = WAL;").ConfigureAwait(false);

        var version = await connection.ExecuteScalarAsync<long>("PRAGMA user_version;").ConfigureAwait(false);
        for (var next = (int)version; next < Migrations.Length; next++)
        {
            await using var tx = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await connection.ExecuteAsync(Migrations[next], transaction: tx).ConfigureAwait(false);
            // PRAGMA non accetta parametri; il valore è un intero generato qui, non input esterno.
            await connection.ExecuteAsync($"PRAGMA user_version = {next + 1};", transaction: tx).ConfigureAwait(false);
            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task SaveAsync(IReadOnlyCollection<ProbeResult> results, CancellationToken cancellationToken)
    {
        if (results.Count == 0)
        {
            return;
        }

        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var tx = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        await connection.ExecuteAsync(
            """
            INSERT INTO probe_results
                (target, kind, ts_ms, success, latency_ms, error, dns_ms, connect_ms, tls_ms, response_ms)
            VALUES (@Target, @Kind, @TsMs, @Success, @LatencyMs, @Error, @DnsMs, @ConnectMs, @TlsMs, @ResponseMs);
            """,
            results.Select(r => new
            {
                Target = r.TargetName,
                Kind = r.Kind.ToString(),
                TsMs = r.Timestamp.ToUnixTimeMilliseconds(),
                Success = r.Success ? 1 : 0,
                r.LatencyMs,
                r.Error,
                r.Phases?.DnsMs,
                r.Phases?.ConnectMs,
                r.Phases?.TlsMs,
                r.Phases?.ResponseMs,
            }),
            transaction: tx).ConfigureAwait(false);

        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ProbeResult>> GetResultsAsync(DateTimeOffset from, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        var rows = await connection.QueryAsync<ResultRow>(
            new CommandDefinition(
                """
                SELECT target AS Target, kind AS Kind, ts_ms AS TsMs, success AS Success,
                       latency_ms AS LatencyMs, error AS Error,
                       dns_ms AS DnsMs, connect_ms AS ConnectMs, tls_ms AS TlsMs, response_ms AS ResponseMs
                FROM probe_results
                WHERE ts_ms >= @From
                ORDER BY ts_ms;
                """,
                new { From = from.ToUnixTimeMilliseconds() },
                cancellationToken: cancellationToken)).ConfigureAwait(false);

        return rows.Select(r => new ProbeResult(
            r.Target,
            Enum.Parse<ProbeKind>(r.Kind),
            DateTimeOffset.FromUnixTimeMilliseconds(r.TsMs),
            r.Success != 0,
            r.LatencyMs,
            r.Error,
            r is { DnsMs: { } dns, ConnectMs: { } connect, TlsMs: { } tls, ResponseMs: { } response }
                ? new HttpPhases(dns, connect, tls, response)
                : null)).ToList();
    }

    public async Task<LatencyHistory> GetHistoryAsync(
        DateTimeOffset from, TimeSpan bucket, CancellationToken cancellationToken)
    {
        var bucketMs = Math.Max(1, (long)bucket.TotalMilliseconds);
        var fromMs = from.ToUnixTimeMilliseconds() / bucketMs * bucketMs;
        var parameters = new { BucketMs = bucketMs, FromMs = fromMs, MinuteMs, MaxJitterGapMs };

        // Bucket multipli del minuto: aggregati a 1 minuto fin dove esistono, poi i dati grezzi del minuto
        // in corso (non ancora aggregato). Bucket più piccoli: solo dati grezzi.
        // La latenza è sommata solo sulle sonde riuscite, così la media non è falsata dai fallimenti;
        // il jitter è portato come somma e conteggio delle differenze, così si ri-aggrega correttamente.
        var sql = bucketMs % MinuteMs == 0
            ? $"""
              WITH boundary(b) AS (SELECT COALESCE(MAX(bucket_ms) + @MinuteMs, 0) FROM probe_rollup_1m),
              raw AS ({RawWithDelta("ts_ms >= MAX(@FromMs, (SELECT b FROM boundary)) - @MaxJitterGapMs")}),
              parts AS (
                  SELECT target, kind, (bucket_ms / @BucketMs) * @BucketMs AS start_ms,
                         samples, successes, latency_avg * successes AS latency_sum, jitter_sum, jitter_count
                  FROM probe_rollup_1m
                  WHERE bucket_ms >= @FromMs AND bucket_ms < (SELECT b FROM boundary)
                  UNION ALL
                  SELECT target, kind, (ts_ms / @BucketMs) * @BucketMs,
                         1, success, CASE WHEN success = 1 THEN latency_ms END,
                         delta, CASE WHEN delta IS NULL THEN 0 ELSE 1 END
                  FROM raw
                  WHERE ts_ms >= MAX(@FromMs, (SELECT b FROM boundary))
              )
              SELECT target AS Target, kind AS Kind, start_ms AS StartMs,
                     SUM(samples) AS Samples, SUM(successes) AS Successes,
                     SUM(latency_sum) / NULLIF(SUM(successes), 0) AS AvgLatencyMs,
                     SUM(jitter_sum) / NULLIF(SUM(jitter_count), 0) AS JitterMs,
                     SUM(jitter_count) AS JitterCount
              FROM parts
              GROUP BY target, kind, start_ms
              ORDER BY start_ms;
              """
            : $"""
              WITH raw AS ({RawWithDelta("ts_ms >= @FromMs - @MaxJitterGapMs")})
              SELECT target AS Target, kind AS Kind, (ts_ms / @BucketMs) * @BucketMs AS StartMs,
                     COUNT(*) AS Samples, SUM(success) AS Successes,
                     AVG(CASE WHEN success = 1 THEN latency_ms END) AS AvgLatencyMs,
                     AVG(delta) AS JitterMs,
                     COUNT(delta) AS JitterCount
              FROM raw
              WHERE ts_ms >= @FromMs
              GROUP BY target, kind, StartMs
              ORDER BY StartMs;
              """;

        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        // Le due letture nella stessa transazione vedono lo stesso snapshot (WAL): l'ultimo campione
        // restituito corrisponde esattamente a quanto incluso nei bucket, anche se nel frattempo il
        // worker salva un nuovo ciclo.
        await using var tx = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        var rows = await connection.QueryAsync<BucketRow>(
            new CommandDefinition(sql, parameters, tx, cancellationToken: cancellationToken)).ConfigureAwait(false);
        var lastMs = await connection.ExecuteScalarAsync<long?>(
            new CommandDefinition("SELECT MAX(ts_ms) FROM probe_results;", transaction: tx,
                cancellationToken: cancellationToken)).ConfigureAwait(false);

        var buckets = rows.Select(r => new LatencyBucket(
            r.Target,
            Enum.Parse<ProbeKind>(r.Kind),
            DateTimeOffset.FromUnixTimeMilliseconds(r.StartMs),
            (int)r.Samples,
            (int)r.Successes,
            r.AvgLatencyMs,
            r.JitterMs,
            (int)r.JitterCount)).ToList();

        return new LatencyHistory(buckets, lastMs is { } ms ? DateTimeOffset.FromUnixTimeMilliseconds(ms) : null);
    }

    public async Task<PeriodStats> GetPeriodStatsAsync(
        DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken)
    {
        var parameters = new
        {
            FromMs = from.ToUnixTimeMilliseconds(),
            ToMs = to.ToUnixTimeMilliseconds(),
            MinuteMs,
            MaxJitterGapMs,
        };

        // Come lo storico: aggregati a 1 minuto fin dove esistono, poi dati grezzi. Minimo e massimo degli
        // aggregati sono già calcolati sulle sole sonde riuscite.
        var statsSql = $"""
            WITH boundary(b) AS (SELECT COALESCE(MAX(bucket_ms) + @MinuteMs, 0) FROM probe_rollup_1m),
            raw AS ({RawWithDelta(
                "ts_ms >= MAX(@FromMs, (SELECT b FROM boundary)) - @MaxJitterGapMs AND ts_ms < @ToMs")}),
            parts AS (
                SELECT target, kind, samples, successes, latency_avg * successes AS latency_sum,
                       latency_min, latency_max, jitter_sum, jitter_count
                FROM probe_rollup_1m
                WHERE bucket_ms >= @FromMs AND bucket_ms < MIN(@ToMs, (SELECT b FROM boundary))
                UNION ALL
                SELECT target, kind, 1, success,
                       CASE WHEN success = 1 THEN latency_ms END,
                       CASE WHEN success = 1 THEN latency_ms END,
                       CASE WHEN success = 1 THEN latency_ms END,
                       delta, CASE WHEN delta IS NULL THEN 0 ELSE 1 END
                FROM raw
                WHERE ts_ms >= MAX(@FromMs, (SELECT b FROM boundary))
            )
            SELECT target AS Target, kind AS Kind,
                   SUM(samples) AS Samples, SUM(successes) AS Successes,
                   SUM(latency_sum) / NULLIF(SUM(successes), 0) AS AvgLatencyMs,
                   MIN(latency_min) AS MinLatencyMs, MAX(latency_max) AS MaxLatencyMs,
                   SUM(jitter_sum) / NULLIF(SUM(jitter_count), 0) AS JitterMs
            FROM parts
            GROUP BY target, kind
            ORDER BY target;
            """;

        // Tempo monitorato: minuti distinti con almeno un campione, da aggregati e dati grezzi insieme.
        const string monitoredSql = """
            SELECT COUNT(*) FROM (
                SELECT bucket_ms AS minute FROM probe_rollup_1m WHERE bucket_ms >= @FromMs AND bucket_ms < @ToMs
                UNION
                SELECT (ts_ms / @MinuteMs) * @MinuteMs FROM probe_results WHERE ts_ms >= @FromMs AND ts_ms < @ToMs
            );
            """;

        const string phasesSql = """
            SELECT target AS Target, AVG(dns_ms) AS DnsMs, AVG(connect_ms) AS ConnectMs,
                   AVG(tls_ms) AS TlsMs, AVG(response_ms) AS ResponseMs
            FROM probe_results
            WHERE ts_ms >= @FromMs AND ts_ms < @ToMs AND dns_ms IS NOT NULL
            GROUP BY target;
            """;

        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var tx = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var rows = await connection.QueryAsync<PeriodRow>(
            new CommandDefinition(statsSql, parameters, tx, cancellationToken: cancellationToken)).ConfigureAwait(false);
        var phases = (await connection.QueryAsync<PhasesRow>(
                new CommandDefinition(phasesSql, parameters, tx, cancellationToken: cancellationToken)).ConfigureAwait(false))
            .ToDictionary(p => p.Target);
        var minutes = await connection.ExecuteScalarAsync<long>(
            new CommandDefinition(monitoredSql, parameters, tx, cancellationToken: cancellationToken)).ConfigureAwait(false);

        var targets = rows.Select(r => new TargetPeriodStats(
            r.Target,
            Enum.Parse<ProbeKind>(r.Kind),
            (int)r.Samples,
            (int)r.Successes,
            r.AvgLatencyMs,
            r.MinLatencyMs,
            r.MaxLatencyMs,
            r.JitterMs,
            phases.TryGetValue(r.Target, out var p) && p is { DnsMs: { } dns, ConnectMs: { } connect, TlsMs: { } tls, ResponseMs: { } response }
                ? new HttpPhases(dns, connect, tls, response)
                : null)).ToList();

        return new PeriodStats(targets, TimeSpan.FromMinutes(minutes));
    }

    public async Task<DateTimeOffset?> GetFirstSampleTimeAsync(DateTimeOffset from, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        var ms = await connection.ExecuteScalarAsync<long?>(
            new CommandDefinition(
                "SELECT MIN(ts_ms) FROM probe_results WHERE ts_ms >= @From;",
                new { From = from.ToUnixTimeMilliseconds() },
                cancellationToken: cancellationToken)).ConfigureAwait(false);
        return ms is { } v ? DateTimeOffset.FromUnixTimeMilliseconds(v) : null;
    }

    public async Task RunMaintenanceAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var nowMs = now.ToUnixTimeMilliseconds();
        var currentMinuteMs = nowMs / MinuteMs * MinuteMs;

        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var tx = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        // Ri-aggrega dall'ultimo bucket già scritto (incluso, è idempotente) fino al minuto corrente (escluso,
        // perché ancora in corso). Così un riavvio o un ciclo saltato non lasciano buchi.
        await connection.ExecuteAsync(
            $"""
            WITH first_bucket(b) AS (SELECT COALESCE(MAX(bucket_ms), 0) FROM probe_rollup_1m),
            src AS ({RawWithDelta(
                "ts_ms >= (SELECT b FROM first_bucket) - @MaxJitterGapMs AND ts_ms < @CurrentMinuteMs")})
            INSERT OR REPLACE INTO probe_rollup_1m
                (target, kind, bucket_ms, samples, successes, latency_min, latency_avg, latency_max,
                 jitter_sum, jitter_count)
            SELECT target,
                   kind,
                   (ts_ms / @MinuteMs) * @MinuteMs AS bucket_ms,
                   COUNT(*),
                   SUM(success),
                   MIN(latency_ms),
                   AVG(latency_ms),
                   MAX(latency_ms),
                   SUM(delta),
                   COUNT(delta)
            FROM src
            WHERE ts_ms >= (SELECT b FROM first_bucket)
            GROUP BY target, kind, bucket_ms;
            """,
            new { MinuteMs, CurrentMinuteMs = currentMinuteMs, MaxJitterGapMs },
            transaction: tx).ConfigureAwait(false);

        await connection.ExecuteAsync(
            "DELETE FROM probe_results WHERE ts_ms < @Cutoff;",
            new { Cutoff = nowMs - (long)_options.RawRetention.TotalMilliseconds },
            transaction: tx).ConfigureAwait(false);

        await connection.ExecuteAsync(
            """
            DELETE FROM probe_rollup_1m WHERE bucket_ms < @Cutoff;
            DELETE FROM traffic_1m WHERE bucket_ms < @Cutoff;
            """,
            new { Cutoff = nowMs - (long)_options.MinuteRollupRetention.TotalMilliseconds },
            transaction: tx).ConfigureAwait(false);

        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<long> StartOutageAsync(
        DateTimeOffset start, FaultLocation cause, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        return await connection.ExecuteScalarAsync<long>(
            new CommandDefinition(
                "INSERT INTO outages (start_ms, cause) VALUES (@Start, @Cause) RETURNING id;",
                new
                {
                    Start = start.ToUnixTimeMilliseconds(),
                    Cause = cause == FaultLocation.Unknown ? null : cause.ToString(),
                },
                cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    public async Task EndOutageAsync(long id, DateTimeOffset end, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await connection.ExecuteAsync(
            new CommandDefinition(
                "UPDATE outages SET end_ms = @End WHERE id = @Id;",
                new { Id = id, End = end.ToUnixTimeMilliseconds() },
                cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<Outage>> GetOutagesAsync(DateTimeOffset from, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        var rows = await connection.QueryAsync<OutageRow>(
            new CommandDefinition(
                """
                SELECT id AS Id, start_ms AS StartMs, end_ms AS EndMs, cause AS Cause
                FROM outages
                WHERE end_ms IS NULL OR end_ms >= @From
                ORDER BY start_ms;
                """,
                new { From = from.ToUnixTimeMilliseconds() },
                cancellationToken: cancellationToken)).ConfigureAwait(false);

        return rows.Select(r => new Outage(
            r.Id,
            DateTimeOffset.FromUnixTimeMilliseconds(r.StartMs),
            r.EndMs is { } e ? DateTimeOffset.FromUnixTimeMilliseconds(e) : null,
            Enum.TryParse<FaultLocation>(r.Cause, out var cause) ? cause : FaultLocation.Unknown)).ToList();
    }

    public async Task CloseDanglingOutagesAsync(CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await connection.ExecuteAsync(
            new CommandDefinition(
                """
                UPDATE outages
                SET end_ms = COALESCE(
                    (SELECT MAX(ts_ms) FROM probe_results WHERE ts_ms >= outages.start_ms),
                    start_ms)
                WHERE end_ms IS NULL;
                """,
                cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    public async Task SaveTrafficAsync(IReadOnlyCollection<ProcessMinute> minutes, CancellationToken cancellationToken)
    {
        if (minutes.Count == 0)
        {
            return;
        }

        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var tx = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await connection.ExecuteAsync(
            """
            INSERT INTO traffic_1m (bucket_ms, process, bytes_in, bytes_out)
            VALUES (@BucketMs, @Process, @BytesIn, @BytesOut)
            ON CONFLICT (bucket_ms, process) DO UPDATE
            SET bytes_in = bytes_in + excluded.bytes_in, bytes_out = bytes_out + excluded.bytes_out;
            """,
            minutes.Select(m => new { BucketMs = m.Minute.ToUnixTimeMilliseconds(), m.Process, m.BytesIn, m.BytesOut }),
            transaction: tx).ConfigureAwait(false);
        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ProcessBytes>> GetTrafficAsync(DateTimeOffset from, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        var rows = await connection.QueryAsync<TrafficRow>(
            new CommandDefinition(
                """
                SELECT process AS Process, SUM(bytes_in) AS BytesIn, SUM(bytes_out) AS BytesOut
                FROM traffic_1m
                WHERE bucket_ms >= @FromMs
                GROUP BY process;
                """,
                new { FromMs = from.ToUnixTimeMilliseconds() / MinuteMs * MinuteMs },
                cancellationToken: cancellationToken)).ConfigureAwait(false);
        return rows.Select(r => new ProcessBytes(r.Process, r.BytesIn, r.BytesOut)).ToList();
    }

    private async Task<SqliteConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        return connection;
    }

    private sealed record ResultRow(
        string Target,
        string Kind,
        long TsMs,
        long Success,
        double? LatencyMs,
        string? Error,
        double? DnsMs,
        double? ConnectMs,
        double? TlsMs,
        double? ResponseMs);

    // Classe con proprietà e non record posizionale: con un risultato vuoto SQLite non sa dire i tipi delle
    // colonne calcolate e Dapper non troverebbe il costruttore corrispondente.
    private sealed class BucketRow
    {
        public string Target { get; init; } = "";
        public string Kind { get; init; } = "";
        public long StartMs { get; init; }
        public long Samples { get; init; }
        public long Successes { get; init; }
        public double? AvgLatencyMs { get; init; }

        public double? JitterMs { get; init; }

        public long JitterCount { get; init; }
    }

    // Classi con proprietà: le colonne calcolate non hanno un tipo dichiarato (vedi BucketRow).
    private sealed class PeriodRow
    {
        public string Target { get; init; } = "";
        public string Kind { get; init; } = "";
        public long Samples { get; init; }
        public long Successes { get; init; }
        public double? AvgLatencyMs { get; init; }
        public double? MinLatencyMs { get; init; }
        public double? MaxLatencyMs { get; init; }
        public double? JitterMs { get; init; }
    }

    private sealed class PhasesRow
    {
        public string Target { get; init; } = "";
        public double? DnsMs { get; init; }
        public double? ConnectMs { get; init; }
        public double? TlsMs { get; init; }
        public double? ResponseMs { get; init; }
    }

    private sealed record OutageRow(long Id, long StartMs, long? EndMs, string? Cause);

    private sealed class TrafficRow
    {
        public string Process { get; init; } = "";
        public long BytesIn { get; init; }
        public long BytesOut { get; init; }
    }
}
