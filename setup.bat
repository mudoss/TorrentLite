@echo off
setlocal
cd /d "%~dp0"
set CSC=
if exist "%windir%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" set CSC=%windir%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not defined CSC if exist "%windir%\Microsoft.NET\Framework\v4.0.30319\csc.exe" set CSC=%windir%\Microsoft.NET\Framework\v4.0.30319\csc.exe
if not defined CSC (
  echo csc.exe not found. .NET Framework 4.x is required.
  pause
  exit /b 1
)
set REFS=/r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Numerics.dll
echo Building TorrentLite.exe ...
"%CSC%" /nologo /target:winexe /optimize+ /debug- /warn:1 /platform:anycpu /main:TorrentLite.Program /out:TorrentLite.exe /win32icon:app.ico /win32manifest:app.manifest %REFS% src\*.cs
if errorlevel 1 goto fail
echo Building Setup.exe ...
"%CSC%" /nologo /target:winexe /optimize+ /debug- /warn:1 /platform:anycpu /main:TorrentLite.SetupProgram /out:Setup.exe /win32icon:app.ico /win32manifest:setup.manifest /resource:TorrentLite.exe,TorrentLite.payload %REFS% src\*.cs
if errorlevel 1 goto fail
echo.
echo Done: TorrentLite.exe and Setup.exe created.
pause
exit /b 0
:fail
echo.
echo BUILD ERROR - send the message above.
pause
exit /b 1
