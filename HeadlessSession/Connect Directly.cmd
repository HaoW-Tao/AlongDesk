@echo off
setlocal
set "ps=powershell.exe"
where pwsh.exe >nul 2>nul && set "ps=pwsh.exe"
"%ps%" -NoProfile -WindowStyle Hidden -File "%~dp0Open.ps1" -AutoConnect %*
