@echo off
rem Doppio clic per rimuovere il servizio di Windows (vedi scripts\disinstalla-servizio.ps1).
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\disinstalla-servizio.ps1"
