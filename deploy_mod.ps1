$ErrorActionPreference = "Stop"

$srcMod = Join-Path $PSScriptRoot "mod"
$dstMod = Join-Path $env:LOCALAPPDATA "BeamNG\BeamNG.drive\current\mods\unpacked\beamcarplay"

if (-not (Test-Path $srcMod)) {
    throw "Source mod directory not found: $srcMod"
}

New-Item -ItemType Directory -Path $dstMod -Force | Out-Null

# Mirror cleanly using robocopy (exit codes 0..7 are success)
$null = & robocopy $srcMod $dstMod /MIR /NFL /NDL /NJH /NJS /NC /NS
if ($LASTEXITCODE -ge 8) {
    throw "robocopy failed with exit code $LASTEXITCODE"
}

Write-Host "Deployed BeamCarPlay mod to: $dstMod"
Get-ChildItem -Path $dstMod -Recurse -File | ForEach-Object {
    Write-Host ("  " + $_.FullName.Substring($dstMod.Length + 1))
}
