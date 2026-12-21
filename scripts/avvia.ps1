# Avvio per lo sviluppo: compila, chiude eventuali istanze aperte e avvia servizio e app.
# Si lancia con un doppio clic su Avvia.cmd nella cartella principale del progetto.

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$serviceDir = Join-Path $root 'src\ConnectionMonitor.Service'
$serviceExe = Join-Path $serviceDir 'bin\Debug\net10.0\ConnectionMonitor.Service.exe'
$appExe = Join-Path $root 'src\ConnectionMonitor.App\bin\Debug\net10.0-windows10.0.19041.0\ConnectionMonitor.App.exe'

# Se il servizio di Windows e' installato, quello di sviluppo non va avviato (userebbero la stessa pipe):
# il servizio installato lo avvia l'app quando si apre.
$useInstalledService = [bool](Get-Service -Name 'ConnectionMonitor' -ErrorAction SilentlyContinue)

Write-Host 'Chiudo le istanze gia aperte...'
Get-Process -Name 'ConnectionMonitor.App', 'ConnectionMonitor.Service' -ErrorAction SilentlyContinue |
    Where-Object { $_.SessionId -ne 0 } |  # sessione 0 = il servizio installato: non va toccato
    Stop-Process -Force
# Attende che Windows rilasci i file, altrimenti la compilazione non riesce a sovrascriverli.
Start-Sleep -Milliseconds 500

Write-Host 'Compilo...'
dotnet build (Join-Path $root 'ConnectionMonitor.slnx') -nologo -v q
if ($LASTEXITCODE -ne 0) {
    Write-Host ''
    Write-Host 'Compilazione non riuscita: vedi gli errori sopra.' -ForegroundColor Red
    Read-Host 'Premi Invio per chiudere'
    exit 1
}

if ($useInstalledService) {
    Write-Host 'Il servizio di Windows e'' installato: avvio l''app, che lo accende.' -ForegroundColor Yellow
    Write-Host 'Per provare modifiche al servizio rilancia "Installa servizio.cmd", che lo aggiorna.'
}
else {
    Write-Host 'Avvio il servizio...'
    # Stesse impostazioni di "dotnet run": configurazione Development, database e log in src\ConnectionMonitor.Service.
    $env:DOTNET_ENVIRONMENT = 'Development'
    $env:ASPNETCORE_ENVIRONMENT = 'Development'
    Start-Process -FilePath $serviceExe -WorkingDirectory $serviceDir -WindowStyle Minimized
}

Write-Host "Avvio l'app..."
Start-Process -FilePath $appExe

if (-not $useInstalledService) {
    Write-Host 'Fatto. Il servizio e'' nella finestra ridotta a icona e si chiude da solo un minuto dopo l''app.' -ForegroundColor Green
}
Start-Sleep -Seconds 2
