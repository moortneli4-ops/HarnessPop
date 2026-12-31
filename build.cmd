@echo off
setlocal
cd /d "%~dp0"
set "FX=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319"
if not exist "%FX%\csc.exe" (
  echo .NET Framework 4.x x64 compiler not found.
  exit /b 1
)
"%FX%\csc.exe" /nologo /target:winexe /platform:x64 /optimize+ /out:HarnessPop.exe /reference:System.Web.Extensions.dll /reference:"%FX%\WPF\WindowsBase.dll" /reference:"%FX%\WPF\PresentationCore.dll" /reference:"%FX%\WPF\PresentationFramework.dll" /reference:System.Xaml.dll Pop.cs
exit /b %errorlevel%
