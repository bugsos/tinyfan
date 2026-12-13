@echo off
rem Builds TinyFan.exe into %1 (default dist\TinyFan.exe).
setlocal
cd /d "%~dp0"
set "NET=%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319"
set "OUT=%~1"
if "%OUT%"=="" set "OUT=dist\TinyFan.exe"

if not exist dist mkdir dist

"%NET%\csc.exe" /nologo /utf8output /codepage:65001 /optimize+ /warn:4 /target:winexe /platform:x64 ^
  /main:TinyFan.MainWindow ^
  /win32manifest:src\app.manifest ^
  /win32icon:assets\fan.ico ^
  /resource:assets\pawnio\LpcIO.bin,LpcIO.bin ^
  /resource:assets\pawnio\IntelMSR.bin,IntelMSR.bin ^
  /resource:assets\pawnio\LpcACPIEC.bin,LpcACPIEC.bin ^
  /resource:assets\pawnio\SmbusI801.bin,SmbusI801.bin ^
  /out:"%OUT%" ^
  /lib:"%NET%\WPF" ^
  /r:WindowsBase.dll,PresentationCore.dll,PresentationFramework.dll,System.Xaml.dll,System.Drawing.dll,System.Windows.Forms.dll,System.Web.Extensions.dll,System.ServiceProcess.dll ^
  src\*.cs

if errorlevel 1 exit /b %errorlevel%
echo Built %OUT% successfully!
exit /b 0
