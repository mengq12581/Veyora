@echo off
pwsh.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Launch-StudioPreview.ps1" %*
if errorlevel 1 (
  pause
  exit /b 1
)
