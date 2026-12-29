@echo off
rem Builds ReadBar.exe and ReadBarVoice32.exe with the C# compiler that comes with Windows (.NET Framework 4).
cd /d "%~dp0"
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
"%CSC%" /nologo /target:winexe /platform:x64 /optimize+ /win32icon:ReadBar.ico /r:System.Windows.Forms.dll /r:System.Drawing.dll /out:ReadBar.exe ReadBar.cs
if errorlevel 1 (echo. & echo Build failed. & pause & exit /b 1)
"%CSC%" /nologo /target:exe /platform:x86 /optimize+ /out:ReadBarVoice32.exe ReadBarVoice32.cs
if errorlevel 1 (echo. & echo Build failed. & pause & exit /b 1)
echo Built src\ReadBar.exe and src\ReadBarVoice32.exe - copy them into the ReadBar folder.
pause
