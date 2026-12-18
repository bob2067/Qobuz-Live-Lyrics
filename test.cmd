@echo off
rem Builds and runs the tests with the C# compiler that ships with Windows.
setlocal
cd /d "%~dp0"
set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
"%CSC%" /nologo /out:tests.exe /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Core.dll src\Json.cs src\Lrc.cs src\NowPlaying.cs src\LyricsService.cs src\Settings.cs tests\Tests.cs
if errorlevel 1 (pause & exit /b 1)
tests.exe
pause
