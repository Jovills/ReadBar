#!/bin/sh
# Builds ReadBar.exe with Mono's C# compiler, against the real .NET Framework 4.6.2 API
# (so the program only uses methods that Windows has).
cd "$(dirname "$0")"
A=/usr/lib/mono/4.6.2-api
mcs -langversion:5 -nostdlib -target:winexe -platform:x64 -optimize+ -win32icon:ReadBar.ico \
  -r:$A/mscorlib.dll -r:$A/System.dll -r:$A/System.Core.dll -r:$A/System.Drawing.dll -r:$A/System.Windows.Forms.dll \
  -out:ReadBar.exe ReadBar.cs
# 32-bit helper for Windows voices that only work in 32-bit programs
mcs -langversion:5 -nostdlib -target:exe -platform:x86 -optimize+ \
  -r:$A/mscorlib.dll -r:$A/System.dll -out:ReadBarVoice32.exe ReadBarVoice32.cs
