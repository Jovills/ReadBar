@echo off
rem Builds ReadBar.exe and ReadBarVoice32.exe with the C# compiler that comes with Windows (.NET Framework 4).
rem Output goes to src\bin\. Copy both files into the ReadBar folder to try them.
cd /d "%~dp0"
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist bin mkdir bin
"%CSC%" /nologo /target:winexe /platform:x64 /optimize+ /win32icon:ReadBar\ReadBar.ico /r:System.Windows.Forms.dll /r:System.Drawing.dll /out:bin\ReadBar.exe /recurse:ReadBar\*.cs
if errorlevel 1 (echo. & echo Build failed. & pause & exit /b 1)
"%CSC%" /nologo /target:exe /platform:x86 /optimize+ /out:bin\ReadBarVoice32.exe ReadBarVoice32\ReadBarVoice32.cs
if errorlevel 1 (echo. & echo Build failed. & pause & exit /b 1)
echo Built src\bin\ReadBar.exe and src\bin\ReadBarVoice32.exe - copy them into the ReadBar folder.
pause
