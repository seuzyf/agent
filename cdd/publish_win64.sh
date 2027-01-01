#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")"
dotnet publish -c Release -r win-x64 --self-contained true -o dist/CcdVisionStudio
test -s dist/CcdVisionStudio/CcdVisionStudio.exe
