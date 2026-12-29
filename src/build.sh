#!/bin/sh
# Builds ReadBar.exe and ReadBarVoice32.exe with Mono's C# compiler, against the real
# .NET Framework 4.6.2 API (so the program only uses methods that Windows has).
# Output goes to src/bin/. Copy both files into the ReadBar folder to try them.
set -e
cd "$(dirname "$0")"
A=/usr/lib/mono/4.6.2-api
REF="-r:$A/mscorlib.dll -r:$A/System.dll -r:$A/System.Core.dll -r:$A/System.Drawing.dll -r:$A/System.Windows.Forms.dll"
mkdir -p bin
mcs -langversion:5 -nostdlib -target:winexe -platform:x64 -optimize+ -win32icon:ReadBar/ReadBar.ico \
  $REF -out:bin/ReadBar.exe -recurse:'ReadBar/*.cs'
# 32-bit helper for Windows voices that only work in 32-bit programs
mcs -langversion:5 -nostdlib -target:exe -platform:x86 -optimize+ \
  -r:$A/mscorlib.dll -r:$A/System.dll -out:bin/ReadBarVoice32.exe ReadBarVoice32/ReadBarVoice32.cs
echo "Built bin/ReadBar.exe and bin/ReadBarVoice32.exe"
