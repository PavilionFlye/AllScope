#!/usr/bin/env bash
# Builds AllScope.exe (64-bit, .NET Framework 4.8, which ships with Windows 10/11).
# Needs: dotnet SDK 8 + Mono's 4.8 reference assemblies, binutils-mingw-w64 (windres), python3 + Pillow.
set -euo pipefail
cd "$(dirname "$0")"
mkdir -p build
(cd res && python3 make_icon.py allscope.ico >/dev/null && x86_64-w64-mingw32-windres --preprocessor=cpp -O res -o ../build/app.res app.rc)
dotnet build AllScope.csproj -c Release -nologo -v q 2>&1 | grep -E "error|warning CS" | sort -u || true
cp build/bin/AllScope.exe build/AllScope.exe
echo "built build/AllScope.exe ($(stat -c %s build/AllScope.exe) bytes)"
# the optional File watch add-on (its own file on purpose: see addon/FileWatch/FileWatchModule.cs)
dotnet build addon/FileWatch/AllScope.FileWatch.csproj -c Release -nologo -v q 2>&1 | grep -E "error|warning CS" | sort -u || true
echo "built build/addon/AllScope.FileWatch.dll ($(stat -c %s build/addon/AllScope.FileWatch.dll) bytes)"
