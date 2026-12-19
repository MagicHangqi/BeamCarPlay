$ErrorActionPreference = "Stop"
$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) {
    throw "csc.exe not found at $csc"
}

$root = Split-Path -Parent $PSScriptRoot
$outDir = Join-Path $root "bin"
New-Item -ItemType Directory -Path $outDir -Force | Out-Null
$outExe = Join-Path $outDir "BeamCarPlayBridge.exe"

$sources = @(
    (Join-Path $PSScriptRoot "BridgeLayout.cs"),
    (Join-Path $PSScriptRoot "SharedMemoryBridge.cs"),
    (Join-Path $PSScriptRoot "D3D11TextureCapture.cs"),
    (Join-Path $PSScriptRoot "ChairPlayApiClient.cs"),
    (Join-Path $PSScriptRoot "WebServer.cs"),
    (Join-Path $PSScriptRoot "Program.cs")
)

$args = @(
    "/nologo",
    "/target:exe",
    "/platform:x64",
    "/unsafe+",
    "/optimize+",
    "/out:$outExe",
    "/r:System.dll",
    "/r:System.Core.dll",
    "/r:System.Drawing.dll",
    "/r:System.Web.Extensions.dll"
) + $sources

Write-Host "Building $outExe ..."
& $csc @args
if ($LASTEXITCODE -ne 0) { throw "Compilation failed with exit code $LASTEXITCODE" }
Write-Host "Build succeeded: $outExe"
