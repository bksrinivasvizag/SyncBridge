# Builds the Windows installer: dist\SyncBridge-Setup-<version>.exe
# Needs the .NET 8 SDK and Inno Setup 6 (winget install JRSoftware.InnoSetup).
#
#   powershell -ExecutionPolicy Bypass -File build\build-installer.ps1
$ErrorActionPreference = "Stop"
$root = Resolve-Path (Join-Path $PSScriptRoot "..")
$version = ([xml](Get-Content (Join-Path $root "Directory.Build.props"))).Project.PropertyGroup.Version
$files = Join-Path $root "dist\installer-files"

# 1. Publish the app as a normal self-contained folder (starts faster than a single-file exe).
if (Test-Path $files) { Remove-Item -Recurse -Force $files }
dotnet publish (Join-Path $root "src\SyncBridge.Desktop\SyncBridge.Desktop.csproj") `
    -c Release -r win-x64 --self-contained true -p:DebugType=none -o $files
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }

# 2. Compile the installer.
$iscc = @(
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw "Inno Setup 6 not found. Install it with: winget install JRSoftware.InnoSetup" }

& $iscc /Q "/DAppVersion=$version" "/DSourceDir=$files" (Join-Path $root "build\installer\SyncBridge.iss")
if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed" }
Write-Output "Built $(Join-Path $root "dist\SyncBridge-Setup-$version.exe")"
