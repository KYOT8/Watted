#!/bin/sh
# Buduje Assets/Watted.Shelf.exe. Potrzebny jest tylko zig (pip install ziglang==0.17.1) - działa na Windows, Linuksie i macOS.
# setup.bat nie uruchamia tego skryptu: gotowy program leży w Assets.
set -e
cd "$(dirname "$0")"
ZIG="${ZIG:-python3 -m ziglang}"
$ZIG c++ -target x86_64-windows-gnu -municode -std=c++20 -O2 -fno-exceptions -fno-rtti -Wall -Wextra \
  -s -Wl,--gc-sections -Wl,--subsystem,windows shelf.cpp shelf.rc -o ../../Assets/Watted.Shelf.exe \
  -lole32 -loleaut32 -luuid -lshell32 -luser32 -lgdi32 -lgdiplus -lshcore
rm -f ../../Assets/*.pdb ../../Assets/*.lib
