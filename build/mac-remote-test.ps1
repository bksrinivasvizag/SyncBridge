# Builds the Mac version on this Windows PC, copies it to a Mac over SSH, and packages it there.
# Needs SSH key login to the Mac (no .NET needed on the Mac).
#
#   powershell -ExecutionPolicy Bypass -File build\mac-remote-test.ps1 -Mac user@192.168.1.20 -Key $env:USERPROFILE\.ssh\mykey
param(
    [Parameter(Mandatory = $true)][string]$Mac,
    [Parameter(Mandatory = $true)][string]$Key,
    [string]$Runtime = "osx-arm64",
    [string]$RemoteDir = "SyncBridge-test",
    # Also install the result into /Applications on the Mac (keeps jobs and settings).
    [switch]$Install
)
$ErrorActionPreference = "Stop"
$root = Resolve-Path (Join-Path $PSScriptRoot "..")
$ssh = @('-o', 'BatchMode=yes', '-o', 'IdentitiesOnly=yes', '-i', $Key)
$stage = Join-Path $root "dist\mac-stage"
$pub = Join-Path $stage "dist\prebuilt-$Runtime"

# 1. Build the Mac files here.
if (Test-Path $stage) { Remove-Item -Recurse -Force $stage }
dotnet publish (Join-Path $root "src\SyncBridge.Desktop\SyncBridge.Desktop.csproj") `
    -c Release -r $Runtime --self-contained true -p:UseAppHost=true -p:DebugType=none -o $pub
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }

# 2. Stage what the Mac packaging script needs, with the same folder layout.
foreach ($f in @("Directory.Build.props", "build\publish-mac.sh", "build\mac\Uninstall SyncBridge.command",
                 "build\mac\install-local.sh", "src\SyncBridge.Desktop\Assets\syncbridge.png")) {
    $dest = Join-Path $stage $f
    New-Item -ItemType Directory -Force (Split-Path $dest) | Out-Null
    Copy-Item (Join-Path $root $f) $dest
}
$tar = Join-Path $root "dist\mac-stage.tar.gz"
if (Test-Path $tar) { Remove-Item -Force $tar }
tar -czf $tar -C $stage .
if ($LASTEXITCODE -ne 0) { throw "tar failed" }

# 3. Copy to the Mac and package there.
ssh @ssh $Mac "rm -rf ~/$RemoteDir/repo && mkdir -p ~/$RemoteDir/repo"
scp -q @ssh $tar "${Mac}:$RemoteDir/stage.tar.gz"
ssh @ssh $Mac "cd ~/$RemoteDir/repo && tar -xzf ../stage.tar.gz && rm ../stage.tar.gz && PREBUILT=`$HOME/$RemoteDir/repo/dist/prebuilt-$Runtime sh build/publish-mac.sh $Runtime"
if ($LASTEXITCODE -ne 0) { throw "packaging on the Mac failed" }
Remove-Item -Force $tar
Remove-Item -Recurse -Force $stage

# 4. Copy the disk image back next to the Windows installer.
$version = ([xml](Get-Content (Join-Path $root "Directory.Build.props"))).Project.PropertyGroup.Version
$dmgName = "SyncBridge-$version-macos-$($Runtime.Split('-')[1]).dmg"
scp -q @ssh "${Mac}:$RemoteDir/repo/dist/$dmgName" (Join-Path $root "dist\$dmgName")
if ($LASTEXITCODE -ne 0) { throw "copying the disk image back failed" }
Write-Output "Disk image copied to $(Join-Path $root "dist\$dmgName")"

if ($Install) {
    ssh @ssh $Mac "cd ~/$RemoteDir/repo && sh build/mac/install-local.sh"
    if ($LASTEXITCODE -ne 0) { throw "installing on the Mac failed" }
}
