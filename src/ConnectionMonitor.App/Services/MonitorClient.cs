using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Principal;
using ConnectionMonitor.Contracts;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Grpc.Net.Client;

namespace ConnectionMonitor.App.Services;

/// <summary>Client gRPC verso il servizio, sulla named pipe locale.</summary>
public sealed class MonitorClient : IDisposable
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(2);

    private readonly GrpcChannel _channel;
    private readonly Contracts.Monitor.MonitorClient _client;

    public MonitorClient()
    {
        var handler = new SocketsHttpHandler { ConnectCallback = ConnectPipeAsync };

        _channel = GrpcChannel.ForAddress("http://localhost", new GrpcChannelOptions { HttpHandler = handler });
        _client = new Contracts.Monitor.MonitorClient(_channel);
    }

    /// <summary>
    /// Apre la named pipe verso il servizio. Se il servizio non è avviato lancia <see cref="TimeoutException"/>:
    /// è un caso previsto, gestito dal ViewModel che mostra "servizio non raggiungibile" e riprova.
    /// <see cref="DebuggerNonUserCodeAttribute"/> evita che il debugger si fermi su questa eccezione attesa.
    /// </summary>
    [DebuggerNonUserCode]
    private static async ValueTask<Stream> ConnectPipeAsync(
        SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        var pipe = new NamedPipeClientStream(
            ".", PipeNames.Monitor, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
        try
        {
            // Con un timeout, se il servizio non è avviato l'errore arriva subito invece di restare appesi.
            await pipe.ConnectAsync(ConnectTimeout, cancellationToken).ConfigureAwait(false);
            EnsureTrustedServer(pipe);
            return pipe;
        }
        catch
        {
            await pipe.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// A servizio spento un altro programma potrebbe creare una pipe con lo stesso nome e fingersi il servizio.
    /// La pipe vera è di sistema o amministratori (servizio installato) o dell'utente stesso (sviluppo).
    /// </summary>
    private static void EnsureTrustedServer(NamedPipeClientStream pipe)
    {
        var owner = pipe.GetAccessControl().GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
        using var user = WindowsIdentity.GetCurrent();
        if (owner is null
            || !(owner.IsWellKnown(WellKnownSidType.LocalSystemSid)
                 || owner.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid)
                 || owner == user.User))
        {
            throw new IOException("La pipe non appartiene al servizio ConnectionMonitor.");
        }
    }

    public AsyncServerStreamingCall<StatusSnapshot> WatchStatus(CancellationToken cancellationToken) =>
        _client.WatchStatus(new Empty(), cancellationToken: cancellationToken);

    public async Task<IReadOnlyList<Sample>> GetSamplesAsync(DateTimeOffset from, CancellationToken cancellationToken)
    {
        var response = await _client.GetSamplesAsync(
            new GetSamplesRequest { From = Timestamp.FromDateTimeOffset(from) },
            cancellationToken: cancellationToken);
        return response.Samples;
    }

    public async Task<GetHistoryResponse> GetHistoryAsync(
        DateTimeOffset from, TimeSpan bucket, CancellationToken cancellationToken) =>
        await _client.GetHistoryAsync(
            new GetHistoryRequest
            {
                From = Timestamp.FromDateTimeOffset(from),
                Bucket = Duration.FromTimeSpan(bucket),
            },
            cancellationToken: cancellationToken);

    public async Task<Report> GetReportAsync(DateTimeOffset from, CancellationToken cancellationToken) =>
        await _client.GetReportAsync(
            new GetReportRequest { From = Timestamp.FromDateTimeOffset(from) },
            cancellationToken: cancellationToken);

    public async Task<DailySummary> GetDailySummaryAsync(CancellationToken cancellationToken) =>
        await _client.GetDailySummaryAsync(new Empty(), cancellationToken: cancellationToken);

    public async Task<TrafficReport> GetTrafficAsync(DateTimeOffset from, CancellationToken cancellationToken) =>
        await _client.GetTrafficAsync(
            new GetTrafficRequest { From = Timestamp.FromDateTimeOffset(from) },
            cancellationToken: cancellationToken);

    public void Dispose() => _channel.Dispose();
}
