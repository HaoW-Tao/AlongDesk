@echo off
setlocal DisableDelayedExpansion
set "AD_RETRY=0"
if "%~1"=="elevated" set "AD_RETRY=1"
set "AD_DIAGNOSTIC_FILE=%~f0"
set "AD_PS=%ProgramFiles%\PowerShell\7\pwsh.exe"
if defined ProgramW6432 set "AD_PS=%ProgramW6432%\PowerShell\7\pwsh.exe"
if not exist "%AD_PS%" set "AD_PS=%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe"
if defined PROCESSOR_ARCHITEW6432 if not exist "%ProgramW6432%\PowerShell\7\pwsh.exe" set "AD_PS=%SystemRoot%\Sysnative\WindowsPowerShell\v1.0\powershell.exe"
"%AD_PS%" -NoProfile -Command "$ErrorActionPreference='Stop'; $dir=Split-Path -LiteralPath $env:AD_DIAGNOSTIC_FILE; $parts=[IO.File]::ReadAllText($env:AD_DIAGNOSTIC_FILE) -split ('#Begin'+'DiagnosticPowerShell'),2; $code=if ($parts.Count -eq 2) { $parts[1] } else { [IO.File]::ReadAllText((Join-Path $dir 'AlongDesk-Diagnostics.ps1')) }; $admin=([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator); if (!$admin) { if ($env:AD_RETRY -eq '1') {throw 'Administrator access required'}; Start-Process -FilePath $env:AD_DIAGNOSTIC_FILE -Verb RunAs -ArgumentList 'elevated'; exit 42 }; & ([scriptblock]::Create($code)) -OutputDirectory $dir -Repair"
set "rc=%errorlevel%"
if "%rc%"=="42" exit /b 0
if not "%rc%"=="0" echo Diagnostic interrupted. Please review the error above.
pause
exit /b %rc%
