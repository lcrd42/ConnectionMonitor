using System.Diagnostics;
using CommunityToolkit.WinUI.Notifications;

namespace ConnectionMonitor.App.Services;

/// <summary>Notifiche toast di Windows.</summary>
public static class NotificationService
{
    public static void Show(string title, string message)
    {
        try
        {
            new ToastContentBuilder()
                .AddText(title)
                .AddText(message)
                .Show();
        }
        catch (Exception ex)
        {
            // Le notifiche possono essere disattivate dall'utente o non disponibili: non è un errore fatale.
            Trace.TraceWarning($"Notifica non mostrata: {ex.Message}");
        }
    }
}
