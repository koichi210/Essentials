@echo off
rem Build ShellMenu.dll (Explorer context menu shell extension driven by ShellMenu.json). Needs the VS2019 C++ compiler (x64).
rem Usage: Tools\build.bat  ->  ShellMenu\ShellMenu.dll (commit it; each tool copies it next to its exe at build time)
setlocal
set "VCVARS=D:\Program Files (x86)\Microsoft Visual Studio\2019\Professional\VC\Auxiliary\Build\vcvars64.bat"
if not exist "%VCVARS%" set "VCVARS=C:\Program Files (x86)\Microsoft Visual Studio\2019\Professional\VC\Auxiliary\Build\vcvars64.bat"
call "%VCVARS%" >nul || exit /b 1
pushd "%~dp0..\src"
rem /MT embeds the VC runtime: the DLL is loaded into Explorer, so it must not depend on another runtime
cl /nologo /LD /MT /EHsc /O2 /W3 /utf-8 ShellMenu.cpp /link /DEF:ShellMenu.def /OUT:..\ShellMenu.dll
set RESULT=%ERRORLEVEL%
del /q ShellMenu.obj ..\ShellMenu.lib ..\ShellMenu.exp 2>nul
popd
exit /b %RESULT%
