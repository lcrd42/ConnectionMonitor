using System.Net;
using System.Net.Sockets;
using ConnectionMonitor.Core.Probing;

namespace ConnectionMonitor.Probes.Tests;

public sealed class HttpProbeTests : IDisposable
{
    private readonly HttpListener _listener = new();
    private readonly string _baseUrl;
    private readonly HttpProbe _probe = new(TimeProvider.System, TimeSpan.FromSeconds(2));

    public HttpProbeTests()
    {
        // "localhost" non richiede permessi di amministratore per HttpListener.
        var port = FreePort();
        _baseUrl = $"http://localhost:{port}/";
        _listener.Prefixes.Add(_baseUrl);
        _listener.Start();
        _ = ServeAsync();
    }

    [Fact]
    public async Task Risposta_200_e_un_successo()
    {
        var result = await _probe.ExecuteAsync(Target("ok"), TestContext.Current.CancellationToken);

        result.Success.Should().BeTrue(result.Error);
        result.LatencyMs.Should().BeGreaterThan(0);

        // http su localhost: niente DNS (nome riservato) né TLS; la latenza è la somma delle fasi.
        var phases = result.Phases!;
        phases.DnsMs.Should().BeLessThan(1);
        phases.TlsMs.Should().Be(0);
        phases.ConnectMs.Should().BeGreaterThan(0);
        phases.ResponseMs.Should().BeGreaterThan(0);
        result.LatencyMs.Should().Be(phases.TotalMs);
    }

    [Theory]
    [InlineData("HTTP/1.1 204 No Content\r\n", 204)]
    [InlineData("HTTP/1.0 503 Service Unavailable\r\n", 503)]
    [InlineData("HTTP/1.1 200", 200)]
    [InlineData("SSH-2.0-OpenSSH\r\n", null)]
    [InlineData("HTTP/1.1 2", null)]
    public void Legge_lo_status_dalla_prima_riga(string response, int? expected)
    {
        HttpProbe.ParseStatusCode(System.Text.Encoding.ASCII.GetBytes(response)).Should().Be(expected);
    }

    [Fact]
    public async Task Url_non_http_e_un_fallimento()
    {
        var result = await _probe.ExecuteAsync(
            new ProbeTarget("ftp", ProbeKind.Http, "ftp://example.com/"), TestContext.Current.CancellationToken);

        result.Success.Should().BeFalse();
        result.Error.Should().Contain("non valido");
    }

    [Fact]
    public async Task Risposta_404_conta_come_successo_perche_il_server_risponde()
    {
        var result = await _probe.ExecuteAsync(Target("404"), TestContext.Current.CancellationToken);

        result.Success.Should().BeTrue(result.Error);
    }

    [Fact]
    public async Task Risposta_503_e_un_fallimento()
    {
        var result = await _probe.ExecuteAsync(Target("503"), TestContext.Current.CancellationToken);

        result.Success.Should().BeFalse();
        result.Error.Should().Be("HTTP 503");
    }

    [Fact]
    public async Task Porta_chiusa_e_un_fallimento_senza_eccezioni()
    {
        var result = await _probe.ExecuteAsync(
            new ProbeTarget("chiusa", ProbeKind.Http, $"http://127.0.0.1:{FreePort()}/"),
            TestContext.Current.CancellationToken);

        result.Success.Should().BeFalse();
        result.Error.Should().NotBeNullOrEmpty();
    }

    private ProbeTarget Target(string path) => new(path, ProbeKind.Http, _baseUrl + path);

    private async Task ServeAsync()
    {
        while (_listener.IsListening)
        {
            HttpListenerContext ctx;
            try
            {
                ctx = await _listener.GetContextAsync();
            }
            catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException)
            {
                return;
            }

            ctx.Response.StatusCode = ctx.Request.Url!.AbsolutePath switch
            {
                "/404" => 404,
                "/503" => 503,
                _ => 200,
            };
            ctx.Response.Close();
        }
    }

    private static int FreePort()
    {
        using var socket = new TcpListener(IPAddress.Loopback, 0);
        socket.Start();
        return ((IPEndPoint)socket.LocalEndpoint).Port;
    }

    public void Dispose()
    {
        _listener.Close();
    }
}
