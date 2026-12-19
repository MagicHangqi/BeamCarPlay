$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $PSScriptRoot
$vendorDir = Join-Path $root "vendor\ChairPlay"
$zipPath = Join-Path $root "vendor\ChairPlay-portable.zip"

New-Item -ItemType Directory -Path $vendorDir -Force | Out-Null

Write-Host "[BeamCarPlay] Querying latest ChairPlay release from GitHub..."
$headers = @{ "User-Agent" = "BeamCarPlay-Setup" }
$rel = Invoke-RestMethod -Uri "https://api.github.com/repos/NumberOneBot/ChairPlay/releases/latest" -Headers $headers

$zipAsset = $rel.assets | Where-Object { $_.name -match "portable\.zip$" } | Select-Object -First 1
$shaAsset = $rel.assets | Where-Object { $_.name -match "portable\.zip\.sha256$" } | Select-Object -First 1
if (-not $zipAsset) {
    throw "Could not find portable zip asset in ChairPlay release $($rel.tag_name)"
}

Write-Host "[BeamCarPlay] Downloading $($zipAsset.name) ($($rel.tag_name))..."
curl.exe -L --fail --retry 3 -sS -o $zipPath $zipAsset.browser_download_url
if ($LASTEXITCODE -ne 0) { throw "Download failed with exit code $LASTEXITCODE" }

if ($shaAsset) {
    $shaLine = curl.exe -L --fail -sS $shaAsset.browser_download_url
    $expected = ($shaLine.Trim() -split '\s+')[0].ToLower()
    $actual = (Get-FileHash -Path $zipPath -Algorithm SHA256).Hash.ToLower()
    if ($expected -ne $actual) {
        Remove-Item $zipPath -Force -ErrorAction SilentlyContinue
        throw "SHA-256 verification failed! Expected $expected, got $actual"
    }
    Write-Host "[BeamCarPlay] SHA-256 verified: $actual"
}

$ProgressPreference = "SilentlyContinue"
Expand-Archive -Path $zipPath -DestinationPath $vendorDir -Force
Remove-Item $zipPath -Force
Write-Host "[BeamCarPlay] ChairPlay installed into: $vendorDir"
