# Builds SyncBridge for Windows as one self-contained .exe (no .NET install needed on the target PC).
# Output: dist\SyncBridge-windows-x64\SyncBridge.exe and dist\SyncBridge-windows-x64.zip
#
#   powershell -ExecutionPolicy Bypass -File build\publish-windows.ps1 [-Runtime win-arm64]
param([string]$Runtime = "win-x64")

$ErrorActionPreference = "Stop"
$root = Resolve-Path (Join-Path $PSScriptRoot "..")
$name = "SyncBridge-windows-" + $Runtime.Split("-")[1]
$out = Join-Path $root "dist\$name"

if (Test-Path $out) { Remove-Item -Recurse -Force $out }
dotnet publish (Join-Path $root "src\SyncBridge.Desktop\SyncBridge.Desktop.csproj") `
    -c Release -r $Runtime --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true `
    -p:DebugType=none -o $out
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }

$zip = Join-Path $root "dist\$name.zip"
if (Test-Path $zip) { Remove-Item -Force $zip }
Compress-Archive -Path (Join-Path $out "*") -DestinationPath $zip
Write-Output "Built $out\SyncBridge.exe"
Write-Output "Zipped $zip"
