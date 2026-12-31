@echo off
pwsh.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Launch-Station6418.ps1" %*
if errorlevel 1 (
  pause
  exit /b 1
)
