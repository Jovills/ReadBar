#!/bin/sh
# Builds ReadBar's code together with Tests.cs and runs the checks (needs Mono).
set -e
cd "$(dirname "$0")"
mkdir -p bin
mcs -langversion:5 -r:System.Windows.Forms.dll -r:System.Drawing.dll -main:Tests -out:bin/Tests.exe \
    -recurse:'../src/ReadBar/*.cs' Tests.cs
LANG=C.UTF-8 mono bin/Tests.exe ..
