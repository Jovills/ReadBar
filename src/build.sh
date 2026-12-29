#!/bin/sh
# Builds ReadBar.exe with Mono's C# compiler.
cd "$(dirname "$0")"
mcs -langversion:5 -target:winexe -platform:x64 -optimize+ -win32icon:ReadBar.ico \
    -r:System.Windows.Forms.dll -r:System.Drawing.dll -out:ReadBar.exe ReadBar.cs
