@echo off
rem Doppio clic per installare o aggiornare il servizio di Windows (vedi scripts\installa-servizio.ps1).
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\installa-servizio.ps1"
