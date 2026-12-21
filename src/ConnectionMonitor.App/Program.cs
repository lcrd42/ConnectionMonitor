using Avalonia;

namespace ConnectionMonitor.App;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args) =>
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);

    // Usato anche dal designer XAML.
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            // Disegno con la CPU invece che con la GPU: l'interfaccia cambia ogni 2 secondi, e senza Direct3D
            // non si carica il driver della scheda video: memoria privata da ~290 a ~60 MB, CPU invariata (misurato).
            .With(new Win32PlatformOptions { RenderingMode = [Win32RenderingMode.Software] })
            .LogToTrace();
}
