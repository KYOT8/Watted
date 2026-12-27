#!/bin/sh
# Buduje Assets/Watted.Start.dll. Potrzebny jest tylko zig (pip install ziglang==0.17.1) - działa na Windows, Linuksie i macOS.
# setup.bat nie uruchamia tego skryptu: gotowa biblioteka leży w Assets.
set -e
cd "$(dirname "$0")"
ZIG="${ZIG:-python3 -m ziglang}"
$ZIG c++ -target x86_64-windows-gnu -std=c++20 -O2 -fno-exceptions -fno-rtti -Wall -Wextra \
  -shared -s -Wl,--gc-sections start.cpp start.rc -o ../../Assets/Watted.Start.dll -loleaut32 -lole32 -luser32
rm -f ../../Assets/*.pdb ../../Assets/*.lib
