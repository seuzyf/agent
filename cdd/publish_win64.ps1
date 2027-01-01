$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot
dotnet publish -c Release -r win-x64 --self-contained true -o dist/CcdVisionStudio
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
if (!(Test-Path dist/CcdVisionStudio/CcdVisionStudio.exe)) { throw "Missing EXE" }
