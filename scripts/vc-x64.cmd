@echo off
set "AlongDeskSDK=10.0.26100.0"
if /i "%VSCMD_ARG_TGT_ARCH%"=="x64" if "%WindowsSDKVersion%"=="%AlongDeskSDK%\" goto verify
set "AlongDeskVS="
for /f "usebackq delims=" %%i in (`"%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set "AlongDeskVS=%%i"
if not defined AlongDeskVS goto missing
call "%AlongDeskVS%\VC\Auxiliary\Build\vcvars64.bat" %AlongDeskSDK% >nul || goto missing
:verify
if not "%WindowsSDKVersion%"=="%AlongDeskSDK%\" goto missing
set "PATH=%WindowsSdkDir%bin\%AlongDeskSDK%\x64;%PATH%"
where cl.exe >nul || goto missing
where fxc.exe >nul || goto missing
for %%f in ("bin\%AlongDeskSDK%\x64\fxc.exe" "Include\%AlongDeskSDK%\winrt\Windows.Graphics.Capture.h" "Include\%AlongDeskSDK%\cppwinrt\winrt\Windows.Graphics.Capture.h" "Lib\%AlongDeskSDK%\um\x64\audiobaseprocessingobject.lib" "Lib\%AlongDeskSDK%\um\x64\audiomediatypecrt.lib") do if not exist "%WindowsSdkDir%%%~f" (
    echo Missing Windows SDK file %%~f 1>&2
    exit /b 1
)
exit /b 0
:missing
echo Install the Visual Studio x64 C++ tools and Windows SDK %AlongDeskSDK% with fxc.exe. 1>&2
exit /b 1
