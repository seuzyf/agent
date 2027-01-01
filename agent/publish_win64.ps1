$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$output = Join-Path $root "dist\VisionAiCopilot"

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw "dotnet SDK 8 is required; install it on Windows before publishing."
}


dotnet publish (Join-Path $root "src\VisionAiCopilot\VisionAiCopilot.csproj") `
    -c Release -r win-x64 --self-contained true -o $output
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Copy-Item (Join-Path $root "operator_manual.json") (Join-Path $output "operator_manual.json") -Force

$exe = Join-Path $output "VisionAiCopilot.exe"
if (-not (Test-Path $exe)) {
    throw "Publish completed without $exe"
}
Write-Host "Published: $exe"
