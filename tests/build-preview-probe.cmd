@echo off
setlocal
cd /d "%~dp0"
call ..\scripts\vc-x64.cmd || exit /b 1
if not exist bin mkdir bin
cl.exe /nologo /std:c++20 /EHsc /O2 /MT /utf-8 /Fo:bin\PreviewProbe.obj PreviewProbe.cpp /link /out:bin\PreviewProbe.exe /subsystem:windows /entry:wmainCRTStartup /MANIFEST:EMBED /MANIFESTUAC:"level='requireAdministrator' uiAccess='false'"
exit /b %errorlevel%
