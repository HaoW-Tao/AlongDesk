@echo off
setlocal
if "%~1"=="" (
    powershell.exe -NoProfile -STA -File "%~dp0Audio\Play.ps1" -ChooseFile
) else (
    powershell.exe -NoProfile -STA -File "%~dp0Audio\Play.ps1" -Media "%~f1"
)
if errorlevel 1 (
    pause
    exit /b 1
)
