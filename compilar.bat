@echo off
setlocal
set "BASE=%~dp0"
set "FW=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319"
if not exist "%FW%\csc.exe" (
  echo No se encontro el compilador de .NET Framework en:
  echo   %FW%
  exit /b 1
)
"%FW%\csc.exe" /nologo /target:winexe /platform:anycpu /optimize+ /codepage:65001 ^
  /out:"%BASE%Sonidos.exe" /win32icon:"%BASE%icono.ico" ^
  /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll ^
  /r:"%FW%\WPF\PresentationCore.dll" /r:"%FW%\WPF\WindowsBase.dll" ^
  "%BASE%Sonidos.cs"
if errorlevel 1 (
  echo.
  echo Hubo un error al compilar.
  exit /b 1
)
echo Listo: Sonidos.exe
