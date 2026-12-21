# Rimuove il servizio di Windows ConnectionMonitor. I dati raccolti (C:\ProgramData\ConnectionMonitor) restano.
# Si lancia con un doppio clic su "Disinstalla servizio.cmd" nella cartella principale del progetto.

param([switch]$Elevated)

$ErrorActionPreference = 'Stop'
$serviceName = 'ConnectionMonitor'
$installDir = Join-Path $env:ProgramFiles 'ConnectionMonitor'
$dataDir = Join-Path $env:ProgramData 'ConnectionMonitor'

if (-not $Elevated) {
    Start-Process powershell -Verb RunAs -ArgumentList @(
        '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSCommandPath`"", '-Elevated')
    exit 0
}

try {
    $service = Get-Service -Name $serviceName -ErrorAction SilentlyContinue
    if ($service) {
        if ($service.Status -ne 'Stopped') {
            Write-Host 'Fermo il servizio...'
            Stop-Service -Name $serviceName -Force
            $service.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(30))
        }

        Write-Host 'Rimuovo il servizio...'
        sc.exe delete $serviceName | Out-Null
    }
    else {
        Write-Host 'Il servizio non era installato.'
    }

    if (Test-Path $installDir) {
        Write-Host "Elimino i file del programma ($installDir)..."
        Remove-Item -Path $installDir -Recurse -Force
    }

    Write-Host ''
    Write-Host 'ConnectionMonitor non e'' piu'' installato come servizio.' -ForegroundColor Green
    Write-Host "I dati raccolti restano in $dataDir (eliminali a mano se non servono piu')."
}
catch {
    Write-Host ''
    Write-Host "Disinstallazione non riuscita: $($_.Exception.Message)" -ForegroundColor Red
}

Write-Host ''
Read-Host 'Premi Invio per chiudere'
