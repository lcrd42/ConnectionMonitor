using System.ComponentModel;
using System.ServiceProcess;

namespace ConnectionMonitor.App.Services;

/// <summary>
/// Il servizio installato ha l'avvio manuale: lo avvia l'app quando si apre e lo ferma quando si esce, così
/// lavora solo mentre l'app è attiva. L'installazione dà agli utenti il permesso di avviarlo e fermarlo, senza
/// richiesta di amministratore. Se il servizio non è installato (sviluppo) non fa nulla.
/// </summary>
internal static class MonitorServiceControl
{
    private const string ServiceName = "ConnectionMonitor";

    public static void StartIfInstalled() => Try(service =>
    {
        if (service.Status == ServiceControllerStatus.Stopped)
        {
            service.Start();
        }
    });

    public static void StopIfInstalled() => Try(service =>
    {
        if (service.Status is ServiceControllerStatus.Running or ServiceControllerStatus.StartPending)
        {
            service.Stop();
        }
    });

    private static void Try(Action<ServiceController> action)
    {
        try
        {
            using var service = new ServiceController(ServiceName);
            action(service);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            // Non installato, o installato con una versione precedente che non dà i permessi: l'app mostra
            // "servizio non raggiungibile". Se resta acceso per errore, si ferma da solo senza app collegate.
        }
    }
}
