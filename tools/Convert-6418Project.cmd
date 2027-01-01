@echo off
setlocal
rem 6418 offline project converter: double-click to choose a *.rvproj.json and save as .VY.
rem Uses PowerShell 7 (pwsh) only; Windows PowerShell 5.1 is never used.
set "PWSH="
where pwsh.exe >nul 2>nul
if not errorlevel 1 set "PWSH=pwsh.exe"
if not defined PWSH if exist "%ProgramFiles%\PowerShell\7\pwsh.exe" set "PWSH=%ProgramFiles%\PowerShell\7\pwsh.exe"
if not defined PWSH (
  echo [6418] PowerShell 7 ^(pwsh.exe^) was not found.
  echo [6418] Please install PowerShell 7 ^(https://aka.ms/powershell^). Windows PowerShell 5.1 is not supported.
  pause
  exit /b 1
)
rem Tell the script that this cmd keeps the window open when launched with no arguments (double-click),
rem so the script does not wait for Enter a second time.
if "%~1"=="" set "VEYORA_CONVERT_LAUNCHED_BY_CMD=1"
"%PWSH%" -NoLogo -NoProfile -ExecutionPolicy Bypass -Sta -File "%~dp0Convert-6418Project.ps1" %*
set "CODE=%ERRORLEVEL%"
rem Keep the window open when launched with no arguments (double-click) so the user can read the prompts.
if "%~1"=="" pause
exit /b %CODE%
