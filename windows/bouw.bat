@echo off
rem Bouwt MrIndex.exe met de C#-compiler die standaard in Windows zit. Niets te installeren.
cd /d "%~dp0"
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /optimize+ /target:winexe /out:MrIndex.exe /win32res:src\app.res /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.IO.Compression.dll /resource:..\shared\strings.tsv,strings.tsv /resource:..\shared\splash.jpg,splash.jpg src\Lang.cs src\Core.cs src\Ui.cs
set RESULT=%ERRORLEVEL%
if %RESULT%==0 (echo MrIndex.exe is gebouwd.) else (echo Bouwen mislukt.)
if not "%1"=="nopause" pause
exit /b %RESULT%
