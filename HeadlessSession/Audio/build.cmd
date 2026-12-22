@echo off
setlocal
cd /d "%~dp0" || exit /b 1
call ..\..\scripts\vc-x64.cmd || exit /b 1
if not exist ..\out\Audio mkdir ..\out\Audio
pushd ..\out\Audio || exit /b 1
set "CPP=/nologo /utf-8 /std:c++20 /W4 /EHsc /MT /O2 /DUNICODE /D_UNICODE /DNTDDI_VERSION=0x0A000010"
cl %CPP% /LD /Fe:AlongDeskTap.dll ..\..\Audio\PlayerTap.cpp /link /Brepro /manifest:no || goto failed
cl %CPP% ..\..\Audio\AudioRelay.cpp /link /Brepro ole32.lib uuid.lib advapi32.lib winmm.lib || goto failed
cl %CPP% ..\..\Audio\RingTest.cpp /link /Brepro || goto failed
RingTest.exe || goto failed
set "SA=..\..\Audio\SessionAudio"
set "CPP=%CPP% /DNOMINMAX /permissive- /I%SA%\include /I%SA%\src"
set "LIBS=/Brepro ole32.lib uuid.lib advapi32.lib shell32.lib"
cl %CPP% /LD /DSA_BUILD /Fe:SessionAudio.dll %SA%\src\Player.cpp %SA%\src\Router.cpp /link %LIBS% tdh.lib || goto failed
cl %CPP% /LD /Fe:SessionEffect.dll %SA%\src\Effect.cpp /link %LIBS% /def:%SA%\src\Effect.def || goto failed
cl %CPP% /Fe:SessionSetup.exe %SA%\src\Setup.cpp /link %LIBS% audiobaseprocessingobject.lib legacy_stdio_definitions.lib || goto failed
cl %CPP% /Fe:SessionTests.exe %SA%\tests\Tests.cpp /link %LIBS% SessionAudio.lib audiomediatypecrt.lib /nodefaultlib:atls.lib || goto failed
SessionTests.exe || goto failed
cl %CPP% /DSA_BUILD %SA%\tests\RouterTests.cpp /link %LIBS% tdh.lib || goto failed
RouterTests.exe || goto failed
popd
exit /b 0
:failed
popd
exit /b 1
