using ConnectionMonitor.Contracts;
using ConnectionMonitor.Core.Analysis;
using ConnectionMonitor.Core.Configuration;
using ConnectionMonitor.Core.Probing;
using ConnectionMonitor.Core.Storage;
using ConnectionMonitor.Probes;
using ConnectionMonitor.Service;
using ConnectionMonitor.Service.Ipc;
using ConnectionMonitor.Storage;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Hosting.WindowsServices;
using Microsoft.Extensions.Options;
using Serilog;
using NetworkPath = ConnectionMonitor.Core.Probing.NetworkPath;

if (OperatingSystem.IsWindows() && WindowsServiceHelpers.IsWindowsService())
{
    DataDirectory.Secure();
}

var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    // Come Windows Service la directory corrente è System32: appsettings va cercato accanto all'exe.
    ContentRootPath = WindowsServiceHelpers.IsWindowsService() ? AppContext.BaseDirectory : null,
});

// Funziona sia da console (sviluppo) sia come Windows Service (installato con sc.exe / installer).
builder.Services.AddWindowsService(o => o.ServiceName = "ConnectionMonitor");

builder.Services.AddSerilog((_, logger) => logger.ReadFrom.Configuration(builder.Configuration));

// API gRPC solo su named pipe locale: nessuna porta di rete aperta.
builder.WebHost.ConfigureKestrel(kestrel =>
    kestrel.ListenNamedPipe(PipeNames.Monitor, listen => listen.Protocols = HttpProtocols.Http2));
if (OperatingSystem.IsWindows())
{
    var pipeSecurity = PipeSecurityFactory.Create();
    builder.WebHost.UseNamedPipes(pipes =>
    {
        pipes.CurrentUserOnly = false;
        pipes.PipeSecurity = pipeSecurity;
    });
}

builder.Services.AddGrpc();

builder.Services
    .AddOptions<MonitorOptions>()
    .Bind(builder.Configuration.GetSection(MonitorOptions.SectionName))
    .Validate(o => o.ProbeTimeout < o.Interval, "Monitor:ProbeTimeout deve essere minore di Monitor:Interval")
    .Validate(o => o.OutageThreshold >= 1 && o.RecoveryThreshold >= 1, "Le soglie di outage devono essere >= 1")
    .Validate(o => o.StatsWindow > TimeSpan.Zero, "Monitor:StatsWindow deve essere positivo")
    .Validate(o => o.PathRefreshInterval >= TimeSpan.FromMinutes(1), "Monitor:PathRefreshInterval deve essere almeno 1 minuto")
    .Validate(
        o => !o.Targets.Any(t => t.Name is NetworkPath.GatewayTargetName or NetworkPath.IspTargetName),
        $"I nomi '{NetworkPath.GatewayTargetName}' e '{NetworkPath.IspTargetName}' sono riservati ai target scoperti")
    .Validate(o => o.Targets.Select(t => t.Name).Distinct().Count() == o.Targets.Count, "I nomi dei target devono essere univoci")
    .ValidateOnStart();

builder.Services
    .AddOptions<StorageOptions>()
    .Bind(builder.Configuration.GetSection(StorageOptions.SectionName));

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<SqliteProbeResultStore>();
builder.Services.AddSingleton<IProbeResultStore>(sp => sp.GetRequiredService<SqliteProbeResultStore>());
builder.Services.AddSingleton<ITrafficStore>(sp => sp.GetRequiredService<SqliteProbeResultStore>());

static TimeSpan ProbeTimeout(IServiceProvider sp) => sp.GetRequiredService<IOptions<MonitorOptions>>().Value.ProbeTimeout;
builder.Services.AddSingleton<IProbe>(sp => new IcmpProbe(sp.GetRequiredService<TimeProvider>(), ProbeTimeout(sp)));
builder.Services.AddSingleton<IProbe>(sp => new DnsProbe(sp.GetRequiredService<TimeProvider>(), ProbeTimeout(sp)));
builder.Services.AddSingleton<IProbe>(sp => new HttpProbe(sp.GetRequiredService<TimeProvider>(), ProbeTimeout(sp)));
builder.Services.AddSingleton<ProbeRunner>();
builder.Services.AddSingleton(sp => new ConnectivityEvaluator(sp.GetRequiredService<IOptions<MonitorOptions>>().Value));

builder.Services.AddSingleton<StatusHub>();
builder.Services.AddSingleton<NetworkPathMonitor>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<NetworkPathMonitor>());
builder.Services.AddHostedService<MonitorWorker>();
builder.Services.AddHostedService<MaintenanceWorker>();
builder.Services.AddHostedService<ClientWatchdog>();
builder.Services.AddSingleton<TrafficMonitor>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<TrafficMonitor>());

var app = builder.Build();
app.MapGrpcService<MonitorGrpcService>();
await app.RunAsync();
