@echo off
setlocal
cd /d "%~dp0" || exit /b 1
call ..\..\scripts\vc-x64.cmd || exit /b 1
if not exist ..\..\third_party\WinPcmFork\CMakeLists.txt (
    echo Initialize WinPcmFork with git submodule update --init --recursive. 1>&2
    exit /b 1
)
cmake -S ..\..\third_party\WinPcmFork -B ..\out\WinPcmForkBuild -A x64 -DBUILD_TESTING=ON -DCMAKE_EXE_LINKER_FLAGS="/MANIFESTUAC:level='requireAdministrator'" || exit /b 1
cmake --build ..\out\WinPcmForkBuild --config Release --parallel || exit /b 1
ctest --test-dir ..\out\WinPcmForkBuild -C Release --output-on-failure --no-tests=error || exit /b 1
if not exist ..\out\Audio mkdir ..\out\Audio
for %%f in (WinPcmFork.dll WinPcmFork.lib WinPcmForkEffect.dll WinPcmForkSetup.exe) do (
    copy /y "..\out\WinPcmForkBuild\Release\%%f" "..\out\Audio\" >nul || exit /b 1
)
pushd ..\out\Audio || exit /b 1
set "CPP=/nologo /utf-8 /std:c++20 /W4 /EHsc /MT /O2 /DUNICODE /D_UNICODE /DNTDDI_VERSION=0x0A000010"
cl %CPP% /LD /Fe:AlongDeskTap.dll ..\..\Audio\PlayerTap.cpp /link /Brepro /manifest:no || goto failed
cl %CPP% ..\..\Audio\AudioRelay.cpp /link /Brepro /MANIFEST:EMBED /MANIFESTUAC:"level='requireAdministrator' uiAccess='false'" ole32.lib uuid.lib advapi32.lib winmm.lib || goto failed
cl %CPP% ..\..\Audio\RingTest.cpp /link /Brepro /MANIFEST:EMBED /MANIFESTUAC:"level='requireAdministrator' uiAccess='false'" || goto failed
RingTest.exe || goto failed
popd
exit /b 0
:failed
popd
exit /b 1
