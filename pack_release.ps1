$ErrorActionPreference = "Stop"

$root = $PSScriptRoot
$releaseDir = Join-Path $root "release"
$modSrc = Join-Path $root "mod"
$modZip = Join-Path $releaseDir "beamcarplay.zip"
$bridgeStage = Join-Path $releaseDir "BeamCarPlay-Bridge"
$bridgeZip = Join-Path $releaseDir "BeamCarPlay-Bridge-win64.zip"

New-Item -ItemType Directory -Path $releaseDir -Force | Out-Null

# 1. Build BeamCarPlayBridge.exe if not locked; otherwise copy existing up-to-date binary
$bridgeExe = Join-Path $root "bin\BeamCarPlayBridge.exe"
$running = Get-Process -Name "BeamCarPlayBridge" -ErrorAction SilentlyContinue
if (-not $running) {
    powershell -ExecutionPolicy Bypass -File (Join-Path $root "bridge\build.ps1")
    if ($LASTEXITCODE -ne 0) { throw "Bridge build failed" }
} elseif (-not (Test-Path $bridgeExe)) {
    throw "BeamCarPlayBridge.exe not found and process is running"
} else {
    Write-Host "[Pack] Bridge is currently running; packaging existing bin\BeamCarPlayBridge.exe"
}

# 2. Pack BeamNG Mod zip (ready to drop directly into BeamNG user mods/ folder)
if (Test-Path $modZip) { Remove-Item $modZip -Force }
$ProgressPreference = "SilentlyContinue"
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory($modSrc, $modZip, [System.IO.Compression.CompressionLevel]::Optimal, $false)
Write-Host "[Pack] Created BeamNG mod archive: $modZip"

# 3. Pack Bridge bundle (without ChairPlay binaries — users fetch official ChairPlay via script or Releases)
if (Test-Path $bridgeStage) { Remove-Item $bridgeStage -Recurse -Force }
if (Test-Path $bridgeZip) { Remove-Item $bridgeZip -Force }
New-Item -ItemType Directory -Path (Join-Path $bridgeStage "bin"), (Join-Path $bridgeStage "scripts") -Force | Out-Null
Copy-Item $bridgeExe (Join-Path $bridgeStage "bin\BeamCarPlayBridge.exe")
Copy-Item (Join-Path $root "Start-BeamCarPlay.bat") $bridgeStage
Copy-Item (Join-Path $root "README.md") $bridgeStage
Copy-Item (Join-Path $root "LICENSE") $bridgeStage
Copy-Item (Join-Path $root "scripts\download_chairplay.ps1") (Join-Path $bridgeStage "scripts\")

[System.IO.Compression.ZipFile]::CreateFromDirectory($bridgeStage, $bridgeZip, [System.IO.Compression.CompressionLevel]::Optimal, $false)
Remove-Item $bridgeStage -Recurse -Force
Write-Host "[Pack] Created Bridge archive: $bridgeZip"
