#Requires -Version 7
<#
.SYNOPSIS
  Arranges the published builds for local testing, in the same layout as the release zips:
  artifacts/local/<arch>/{cpp,rust}/ next to artifacts/local/<arch>/settings/.
  Each build finds the settings app in ..\settings\, exactly as it does after unzipping a release.

.EXAMPLE
  pwsh ./build.ps1 -Stage            # x64
.EXAMPLE
  pwsh ./build.ps1 -Stage -Arch arm64
#>
param([ValidateSet('x64', 'arm64')][string]$Arch = 'x64')
$ErrorActionPreference = 'Stop'
$artifacts = Join-Path (Split-Path -Parent $PSScriptRoot) 'artifacts'
$dest = Join-Path $artifacts "local\$Arch"
Remove-Item -Recurse -Force $dest -ErrorAction SilentlyContinue
foreach ($part in 'cpp', 'rust', 'settings') {
    $src = Join-Path $artifacts "$part\$Arch"
    if (-not (Test-Path $src)) { Write-Warning "$part has no $Arch publish yet (run build.ps1 -Target $part -Steps publish -Arch $Arch)"; continue }
    Copy-Item -Recurse $src (Join-Path $dest $part)
}
Write-Host "Ready: $dest" -ForegroundColor Green
Write-Host "  C++:  $dest\cpp\MagneticBorders.Cpp.exe"
Write-Host "  Rust: $dest\rust\magnetic-borders-rs.exe"
