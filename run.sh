#!/usr/bin/env bash
# Builds ZANGETSU into dist/app (and dist/v2 on Windows). Usage: ./run.sh [--build-only]
set -e; cd "$(dirname "$0")"; mkdir -p dist
case "$(uname -s)" in
  MINGW*|MSYS*|CYGWIN*)
    for p in Zangetsu.Shell Zangetsu.Service Zangetsu.Cli Zangetsu.Control; do dotnet build "src/$p" -c Release -v q --nologo -o dist/app 2>&1 | grep -E " error |rror\(s\)" | sort -u | cut -c1-300; done
    dotnet build src/Zangetsu.App -c Release -v q --nologo -o dist/app 2>&1 | grep -E " error |rror\(s\)" | sort -u | cut -c1-300 || true
    dotnet build src/Zangetsu.Spatial -c Release -v q --nologo -o dist/v2 2>&1 | grep -E " error |rror\(s\)" | sort -u | cut -c1-300 || true
    if [ "${1:-}" != "--build-only" ]; then
      if [ -x dist/app/ZangetsuApp.exe ]; then ./dist/app/ZangetsuApp.exe & else ./dist/v2/ZangetsuSpatial.exe & fi
    fi
    ;;
  *)
    for p in Zangetsu.Service Zangetsu.Cli; do dotnet build "src/$p" -c Release -v q --nologo -o dist/app 2>&1 | grep -E " error |rror\(s\)" | sort -u | cut -c1-300; done
    [ "${1:-}" = "--build-only" ] || { ./dist/app/ZangetsuCore & }
    ;;
esac
