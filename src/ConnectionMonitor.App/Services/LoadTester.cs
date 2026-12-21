using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using ConnectionMonitor.Core.Diagnostics;

namespace ConnectionMonitor.App.Services;

/// <summary>
/// Test sotto carico (bufferbloat): misura la latenza a riposo, poi riempie la linea con un download e poi con un
/// upload verso i server di prova di Cloudflare, continuando a misurarla. Dura circa 40 secondi.
/// </summary>
public sealed class LoadTester
{
    public static readonly IPAddress InternetTarget = IPAddress.Parse("1.1.1.1");

    private static readonly TimeSpan IdleDuration = TimeSpan.FromSeconds(8);

    /// <summary>Tempo per riempire la linea e le code prima di iniziare a misurare.</summary>
    private static readonly TimeSpan Warmup = TimeSpan.FromSeconds(3);

    private static readonly TimeSpan LoadDuration = TimeSpan.FromSeconds(12);

    /// <summary>Pausa tra download e upload, per far svuotare le code.</summary>
    private static readonly TimeSpan Pause = TimeSpan.FromSeconds(2);

    private static readonly TimeSpan PingInterval = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan PingTimeout = TimeSpan.FromSeconds(2);

    /// <summary>Più connessioni in parallelo: una sola spesso non basta a riempire una linea veloce.</summary>
    private const int Streams = 4;

    private const int TransferBytes = 25_000_000;
    private const int NoPhase = -1;

    private static readonly Uri DownloadUri = new($"https://speed.cloudflare.com/__down?bytes={TransferBytes}");
    private static readonly Uri UploadUri = new("https://speed.cloudflare.com/__up");

    private static readonly HttpClient Http = CreateClient();

    private readonly ConcurrentBag<LoadSample> _samples = [];

    /// <summary>Fase in cui i ping vengono registrati (<see cref="NoPhase"/> durante riscaldamento e pause).</summary>
    private volatile int _recording = NoPhase;

    private LoadTester()
    {
    }

    /// <summary>Esegue il test. <paramref name="targets"/> sono gli indirizzi da pingare (router, provider, Internet).</summary>
    public static async Task<LoadTestReport> RunAsync(
        IReadOnlyDictionary<LoadTestTarget, IPAddress> targets, IProgress<LoadPhase> progress, CancellationToken cancellationToken)
    {
        var tester = new LoadTester();
        using var stopPings = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var pings = targets.Select(t => tester.PingLoopAsync(t.Key, t.Value, stopPings.Token)).ToList();
        try
        {
            progress.Report(LoadPhase.Idle);
            tester._recording = (int)LoadPhase.Idle;
            await Task.Delay(IdleDuration, cancellationToken);
            tester._recording = NoPhase;

            progress.Report(LoadPhase.Download);
            var download = await tester.LoadAsync(LoadPhase.Download, DownloadOnceAsync, cancellationToken);

            await Task.Delay(Pause, cancellationToken);
            progress.Report(LoadPhase.Upload);
            var upload = await tester.LoadAsync(LoadPhase.Upload, UploadOnceAsync, cancellationToken);

            return LoadTestAnalyzer.Analyze(tester._samples, download, upload);
        }
        finally
        {
            await stopPings.CancelAsync();
            await Task.WhenAll(pings);
        }
    }

    /// <summary>Riempie la linea con <see cref="Streams"/> trasferimenti in parallelo; restituisce i Mbit/s (null se nulla è passato).</summary>
    private async Task<double?> LoadAsync(
        LoadPhase phase, Func<ByteCounter, CancellationToken, Task> transferOnce, CancellationToken cancellationToken)
    {
        var counter = new ByteCounter();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var workers = Enumerable.Range(0, Streams).Select(_ => KeepTransferringAsync(transferOnce, counter, stop.Token)).ToList();
        try
        {
            await Task.Delay(Warmup, cancellationToken);
            var startBytes = counter.Bytes;
            var clock = Stopwatch.StartNew();
            _recording = (int)phase;
            await Task.Delay(LoadDuration, cancellationToken);
            _recording = NoPhase;

            var bytes = counter.Bytes - startBytes;
            return bytes > 0 ? bytes * 8 / clock.Elapsed.TotalSeconds / 1_000_000 : null;
        }
        finally
        {
            _recording = NoPhase;
            await stop.CancelAsync();
            await Task.WhenAll(workers);
        }
    }

    private static async Task KeepTransferringAsync(
        Func<ByteCounter, CancellationToken, Task> transferOnce, ByteCounter counter, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await transferOnce(counter, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException)
            {
                // Server non raggiungibile o connessione interrotta: riprova tra poco. Se non passa nulla,
                // il risultato sarà "test non riuscito".
                try
                {
                    await Task.Delay(500, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }
    }

    private static async Task DownloadOnceAsync(ByteCounter counter, CancellationToken cancellationToken)
    {
        using var response = await Http.GetAsync(DownloadUri, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        await using var body = await response.Content.ReadAsStreamAsync(cancellationToken);
        var buffer = new byte[81920];
        int read;
        while ((read = await body.ReadAsync(buffer, cancellationToken)) > 0)
        {
            counter.Add(read);
        }
    }

    private static async Task UploadOnceAsync(ByteCounter counter, CancellationToken cancellationToken)
    {
        using var content = new CountingContent(TransferBytes, counter);
        using var response = await Http.PostAsync(UploadUri, content, cancellationToken);
        response.EnsureSuccessStatusCode();
    }

    private async Task PingLoopAsync(LoadTestTarget target, IPAddress address, CancellationToken cancellationToken)
    {
        using var ping = new Ping();
        while (!cancellationToken.IsCancellationRequested)
        {
            var phase = _recording;
            var started = Stopwatch.GetTimestamp();
            double? latency;
            try
            {
                var reply = await ping.SendPingAsync(address, PingTimeout, cancellationToken: cancellationToken);
                latency = reply.Status == IPStatus.Success ? reply.RoundtripTime : null;
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (PingException)
            {
                latency = null;
            }

            // Conta solo i ping iniziati e finiti nella stessa fase.
            if (phase != NoPhase && phase == _recording)
            {
                _samples.Add(new LoadSample((LoadPhase)phase, target, latency));
            }

            var wait = PingInterval - Stopwatch.GetElapsedTime(started);
            if (wait > TimeSpan.Zero)
            {
                try
                {
                    await Task.Delay(wait, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }
    }

    private static HttpClient CreateClient()
    {
        // HTTP/1.1: ogni trasferimento sulla sua connessione TCP (con HTTP/2 finirebbero tutti su una sola).
        var client = new HttpClient(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.None })
        {
            DefaultRequestVersion = HttpVersion.Version11,
            DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact,
            Timeout = Timeout.InfiniteTimeSpan,
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("ConnectionMonitor");
        return client;
    }

    private sealed class ByteCounter
    {
        private long _bytes;

        public long Bytes => Interlocked.Read(ref _bytes);

        public void Add(long count) => Interlocked.Add(ref _bytes, count);
    }

    /// <summary>Corpo dell'upload: byte casuali (non comprimibili) contati man mano che vengono inviati.</summary>
    private sealed class CountingContent(long totalBytes, ByteCounter counter) : HttpContent
    {
        private static readonly byte[] Chunk = CreateChunk();

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
        {
            for (var sent = 0L; sent < totalBytes;)
            {
                var size = (int)Math.Min(Chunk.Length, totalBytes - sent);
                await stream.WriteAsync(Chunk.AsMemory(0, size), cancellationToken);
                sent += size;
                counter.Add(size);
            }
        }

        protected override bool TryComputeLength(out long length)
        {
            length = totalBytes;
            return true;
        }

        private static byte[] CreateChunk()
        {
            var chunk = new byte[65536];
            Random.Shared.NextBytes(chunk);
            return chunk;
        }
    }
}
