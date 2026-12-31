@echo off
pwsh.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Test-QuickAccept.ps1" %*
if errorlevel 1 (
  pause
  exit /b 1
)
pause
