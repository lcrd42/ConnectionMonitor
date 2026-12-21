using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using ConnectionMonitor.App.Localization;
using ConnectionMonitor.App.Services;
using ConnectionMonitor.App.ViewModels;
using ConnectionMonitor.App.Views;
using ConnectionMonitor.Contracts;

namespace ConnectionMonitor.App;

public partial class App : Application
{
    private readonly CancellationTokenSource _shutdown = new();
    private MonitorClient? _client;
    private MainWindow? _window;
    private TrayIcon? _tray;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // L'app resta attiva nel tray anche con la finestra chiusa; si esce dal menu del tray.
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;

            // Lingua e tema prima di creare la finestra, così si apre già come l'utente l'ha lasciata.
            var settings = AppSettings.Load();
            Loc.SetLanguage(Loc.Languages.FirstOrDefault(l => l.Code == settings.Language) ?? Loc.Default);
            RequestedThemeVariant = settings.Theme switch
            {
                "Dark" => ThemeVariant.Dark,
                "Light" => ThemeVariant.Light,
                _ => ThemeVariant.Default,
            };

            _client = new MonitorClient();
            var viewModel = new MainWindowViewModel(_client, settings);
            _window = new MainWindow { DataContext = viewModel };
            viewModel.SaveTextFile = SaveTextFileAsync;
            viewModel.ServiceUnreachable = () => Task.Run(MonitorServiceControl.StartIfInstalled);
            desktop.MainWindow = _window;

            _tray = CreateTray(desktop);
            viewModel.TrayStateChanged += UpdateTray;

            desktop.ShutdownRequested += (_, _) => _shutdown.Cancel();
            desktop.Exit += (_, _) =>
            {
                _tray?.Dispose();
                _client?.Dispose();
                MonitorServiceControl.StopIfInstalled();
            };

            // Il servizio lavora solo mentre l'app è aperta (anche solo nel tray). Il loop di connessione
            // riprova ogni pochi secondi, quindi non serve aspettare che sia partito.
            _ = Task.Run(MonitorServiceControl.StartIfInstalled);
            _window.Show();
            _ = viewModel.RunAsync(_shutdown.Token);
            _ = viewModel.CheckAdapterSettingsAsync();
        }

        base.OnFrameworkInitializationCompleted();
    }

    private TrayIcon CreateTray(IClassicDesktopStyleApplicationLifetime desktop)
    {
        var open = new NativeMenuItem(Loc.T("Tray_Open"));
        open.Click += (_, _) => ShowWindow();

        var exit = new NativeMenuItem(Loc.T("Tray_Exit"));
        Loc.LanguageChanged += () =>
        {
            open.Header = Loc.T("Tray_Open");
            exit.Header = Loc.T("Tray_Exit");
        };
        exit.Click += (_, _) =>
        {
            _shutdown.Cancel();
            if (_window is not null)
            {
                _window.AllowClose = true;
            }

            desktop.Shutdown();
        };

        var tray = new TrayIcon
        {
            Icon = TrayIconFactory.For(ConnectionState.Unknown),
            ToolTipText = $"ConnectionMonitor — {Loc.T("Tray_Connecting")}",
            Menu = [open, new NativeMenuItemSeparator(), exit],
        };
        tray.Clicked += (_, _) => ShowWindow();

        TrayIcon.SetIcons(this, [tray]);
        return tray;
    }

    private void UpdateTray(ConnectionState state, bool serviceConnected)
    {
        if (_tray is null)
        {
            return;
        }

        _tray.Icon = TrayIconFactory.For(state);
        var status = !serviceConnected
            ? "Tray_ServiceDown"
            : state switch
            {
                ConnectionState.Online => "Tray_Online",
                ConnectionState.Degraded => "Tray_Degraded",
                ConnectionState.Offline => "Tray_Offline",
                _ => "Tray_Waiting",
            };
        _tray.ToolTipText = $"ConnectionMonitor — {Loc.T(status)}";
    }

    /// <summary>Dialogo "Salva con nome" di Windows, poi scrive il testo in UTF-8 (con BOM, per Blocco note).</summary>
    private async Task<string?> SaveTextFileAsync(string suggestedName, string content)
    {
        if (_window is null)
        {
            return null;
        }

        var file = await _window.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            SuggestedFileName = suggestedName,
            DefaultExtension = "txt",
            FileTypeChoices = [new FilePickerFileType("Text") { Patterns = ["*.txt"] }],
        });
        if (file is null)
        {
            return null; // annullato
        }

        await using (var stream = await file.OpenWriteAsync())
        {
            stream.SetLength(0); // sovrascrivendo un file esistente non devono restare pezzi del vecchio
            await using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            await writer.WriteAsync(content);
        }

        return file.TryGetLocalPath() ?? file.Name;
    }

    private void ShowWindow()
    {
        if (_window is null)
        {
            return;
        }

        _window.Show();
        _window.WindowState = WindowState.Normal;
        _window.Activate();
    }
}
