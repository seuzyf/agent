#!/usr/bin/env bash
set -euo pipefail

root_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
output_dir="$root_dir/dist/VisionAiCopilot"

command -v dotnet >/dev/null 2>&1 || {
  echo "dotnet SDK 8 is required; install it on Windows before publishing." >&2
  exit 127
}

dotnet publish "$root_dir/src/VisionAiCopilot/VisionAiCopilot.csproj" \
  -c Release -r win-x64 --self-contained true -o "$output_dir"
cp "$root_dir/operator_manual.json" "$output_dir/operator_manual.json"

test -f "$output_dir/VisionAiCopilot.exe"
echo "Published: $output_dir/VisionAiCopilot.exe"
