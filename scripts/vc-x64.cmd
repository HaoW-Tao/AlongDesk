@echo off
if /i "%VSCMD_ARG_TGT_ARCH%"=="x64" exit /b 0
set "AlongDeskVS="
for /f "usebackq delims=" %%i in (`"%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set "AlongDeskVS=%%i"
if not defined AlongDeskVS (
    echo Install Visual Studio C++ x64 tools and Windows SDK. 1>&2
    exit /b 1
)
call "%AlongDeskVS%\VC\Auxiliary\Build\vcvars64.bat" >nul
exit /b %errorlevel%
