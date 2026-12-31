@echo off
setlocal
cd /d "%~dp0"
call ..\scripts\vc-x64.cmd || exit /b 1
if not exist bin mkdir bin
fxc.exe /nologo /O3 /T vs_4_0 /E Vertex /Fh bin\PointerVS.h /Vn PointerVS Pointer.hlsl || exit /b 1
fxc.exe /nologo /O3 /T ps_4_0 /E Pixel /Fh bin\PointerPS.h /Vn PointerPS Pointer.hlsl || exit /b 1
cl.exe /nologo /std:c++20 /EHsc /DUNICODE /D_UNICODE /O2 /LD /MT /W3 /utf-8 /Fo:bin\ Preview.cpp Benchmark.cpp Recording.cpp Launch.cpp /link /Brepro /IMPLIB:bin\Preview.lib /OUT:bin\AlongDesk.Preview.dll d3d11.lib dxgi.lib windowsapp.lib user32.lib advapi32.lib
exit /b %errorlevel%
