@echo off
setlocal
cd /d "%~dp0" || exit /b 1
call ..\scripts\vc-x64.cmd || exit /b 1
cl /nologo /std:c++20 /Zs tests\CapturePolicy.cpp || exit /b 1
if not exist out mkdir out
call Audio\build.cmd || exit /b 1
pushd out || exit /b 1
set "CPP=/nologo /std:c++20 /EHsc /MT /O2 /W4 /utf-8 /DUNICODE /D_UNICODE"
set "LIBS=/Brepro shell32.lib user32.lib wtsapi32.lib secur32.lib advapi32.lib userenv.lib ole32.lib crypt32.lib uuid.lib"
cl %CPP% /Fe:AudioPolicyTests.exe ..\tests\AudioPolicy.cpp || goto failed
AudioPolicyTests.exe || goto failed
cl %CPP% /Fe:ConsoleAudio.exe ..\native\ConsoleAudio.cpp /link /Brepro ole32.lib advapi32.lib uuid.lib wtsapi32.lib || goto failed
cl %CPP% /Fe:FullBroker.exe ..\native\broker.cpp /link %LIBS% Audio\SessionAudio.lib || goto failed
cl %CPP% /LD /DFULL_HOST /Fo:FullHost.obj /Fe:FullHost.dll ..\native\broker.cpp /link %LIBS% || goto failed
popd
exit /b 0
:failed
popd
exit /b 1
