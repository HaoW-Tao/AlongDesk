@echo off
setlocal
if "%~1"=="" (
    pwsh.exe -NoProfile -STA -File "%~dp0Audio\Play.ps1" -ChooseFile
) else (
    pwsh.exe -NoProfile -STA -File "%~dp0Audio\Play.ps1" -Media "%~f1"
)
if errorlevel 1 (
    pause
    exit /b 1
)
