@echo off
powershell.exe -NoProfile -File "%~dp0ArchGuard.ps1" -Stop
if errorlevel 1 (pause & exit /b 1)
