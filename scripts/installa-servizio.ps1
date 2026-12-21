# Installa (o aggiorna) ConnectionMonitor come servizio di Windows ad avvio manuale: lo avvia l'app quando si
# apre e lo ferma quando si esce, cosi' lavora solo mentre l'app e' attiva.
# Si lancia con un doppio clic su "Installa servizio.cmd" nella cartella principale del progetto.
#
# 1. Senza privilegi: chiude le istanze di sviluppo e compila il servizio in Release.
# 2. Con privilegi di amministratore (Windows chiede conferma): copia i file in Program Files, registra il
#    servizio ad avvio manuale con riavvio in caso di errore, e da' agli utenti il permesso di avviarlo e fermarlo.

param([switch]$Elevated)

$ErrorActionPreference = 'Stop'
$serviceName = 'ConnectionMonitor'
$root = Split-Path -Parent $PSScriptRoot
$publishDir = Join-Path $root 'artifacts\service'
$installDir = Join-Path $env:ProgramFiles 'ConnectionMonitor\Service'
$dataDir = Join-Path $env:ProgramData 'ConnectionMonitor'
$devDatabase = Join-Path $root 'src\ConnectionMonitor.Service\data\monitor.db'

function Wait-AndExit([int]$code) {
    Write-Host ''
    Read-Host 'Premi Invio per chiudere'
    exit $code
}

try {
    if (-not $Elevated) {
        Write-Host 'Chiudo le istanze di sviluppo (Avvia.cmd)...'
        Get-Process -Name 'ConnectionMonitor.Service' -ErrorAction SilentlyContinue |
            Where-Object { $_.SessionId -ne 0 } |  # sessione 0 = il servizio installato, lo ferma la parte admin
            Stop-Process -Force

        Write-Host 'Compilo il servizio (Release)...'
        dotnet publish (Join-Path $root 'src\ConnectionMonitor.Service') -c Release -o $publishDir -nologo -v q
        if ($LASTEXITCODE -ne 0) {
            Write-Host 'Compilazione non riuscita: vedi gli errori sopra.' -ForegroundColor Red
            Wait-AndExit 1
        }

        Write-Host 'Chiedo i permessi di amministratore per installare il servizio...'
        Start-Process powershell -Verb RunAs -ArgumentList @(
            '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSCommandPath`"", '-Elevated')
        exit 0
    }

    $existing = Get-Service -Name $serviceName -ErrorAction SilentlyContinue
    if ($existing -and $existing.Status -ne 'Stopped') {
        Write-Host 'Fermo il servizio installato per aggiornarlo...'
        Stop-Service -Name $serviceName -Force
        (Get-Service -Name $serviceName).WaitForStatus('Stopped', [TimeSpan]::FromSeconds(30))
    }

    Write-Host "Copio i file in $installDir..."
    New-Item -ItemType Directory -Force -Path $installDir | Out-Null
    Copy-Item -Path (Join-Path $publishDir '*') -Destination $installDir -Recurse -Force

    # Alla prima installazione porta con se' lo storico raccolto durante lo sviluppo.
    $database = Join-Path $dataDir 'monitor.db'
    if (-not (Test-Path $database) -and (Test-Path $devDatabase)) {
        Write-Host 'Copio lo storico raccolto finora nel database del servizio...'
        New-Item -ItemType Directory -Force -Path $dataDir | Out-Null
        foreach ($suffix in '', '-wal', '-shm') {
            if (Test-Path "$devDatabase$suffix") {
                Copy-Item "$devDatabase$suffix" "$database$suffix"
            }
        }
    }

    $exe = Join-Path $installDir 'ConnectionMonitor.Service.exe'
    if (-not $existing) {
        Write-Host 'Registro il servizio...'
        New-Service -Name $serviceName -BinaryPathName "`"$exe`"" -DisplayName 'ConnectionMonitor' `
            -Description 'Monitora la connessione di rete (latenza, perdita, interruzioni) per la dashboard ConnectionMonitor.' `
            -StartupType Manual | Out-Null
    }

    # Avvio manuale (anche per chi aggiorna un'installazione precedente ad avvio automatico).
    sc.exe config $serviceName start= demand | Out-Null
    # Permessi: come quelli predefiniti di Windows, ma gli utenti collegati al PC (IU) possono anche avviarlo (RP)
    # e fermarlo (WP). Cosi' l'app, che gira senza privilegi, lo accende e lo spegne senza chiedere conferma.
    sc.exe sdset $serviceName 'D:(A;;CCLCSWRPWPDTLOCRRC;;;SY)(A;;CCDCLCSWRPWPDTLOCRSDRCWDWO;;;BA)(A;;CCLCSWRPWPLOCRRC;;;IU)(A;;CCLCSWLOCRRC;;;SU)' | Out-Null
    # In caso di crash: riavvio dopo 1 minuto (azzerando il conteggio ogni giorno).
    sc.exe failure $serviceName reset= 86400 actions= restart/60000/restart/60000/restart/60000 | Out-Null

    Write-Host ''
    Write-Host 'ConnectionMonitor e'' installato: partira'' quando apri l''app e si fermera'' quando la chiudi.' -ForegroundColor Green
    Write-Host "Programma:  $installDir"
    Write-Host "Dati e log: $dataDir"
    Write-Host 'Per la dashboard usa Avvia.cmd (avvia solo l''app) o l''eseguibile dell''app.'
    Wait-AndExit 0
}
catch {
    Write-Host ''
    Write-Host "Installazione non riuscita: $($_.Exception.Message)" -ForegroundColor Red
    Wait-AndExit 1
}
