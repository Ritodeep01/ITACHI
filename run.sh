#!/usr/bin/env bash
# Builds the core and tools into dist/app and the screen into dist/v2. Usage: ./run.sh [--build-only]
set -e; cd "$(dirname "$0")"; mkdir -p dist
for p in Itachi.Shell Itachi.Service Itachi.Cli Itachi.Control; do dotnet build "src/$p" -c Release -v q --nologo -o dist/app 2>&1 | grep -E " error |rror\(s\)" | sort -u | cut -c1-300; done
dotnet build src/Itachi.Spatial -c Release -v q --nologo -o dist/v2 2>&1 | grep -E " error |rror\(s\)" | sort -u | cut -c1-300 || true
[ "$1" = "--build-only" ] || { ./dist/v2/ItachiSpatial.exe & }
