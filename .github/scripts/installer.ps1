#Requires -Version 7
<#
.SYNOPSIS
  Builds the Inno Setup installers: one per architecture, for the C++ build and the settings app.

.DESCRIPTION
  Output: <OutDir>/MagneticBorders-<version>-<x64|arm64>-setup.exe. Each installs for the current user, with no
  administrator prompt (eng/installer/MagneticBorders.iss, docs/spec/installer.md).
  The staged files come from package.ps1 -Folders, so an installer holds the same layout as a release zip:
  MagneticBorders.exe, settings/, LICENSE. Inputs are the published folders that package.ps1 reads.
  With -PullRequest and -Sha, the version label is <version>-pr<number>-<short sha> (a preview build), the same label
  as tester-build.ps1. On GitHub Actions the step outputs `x64` and `arm64` hold the setup file names without .exe.
  -Install installs Inno Setup $InnoVersion for the current user when ISCC.exe is not found (eng/installer/inno.ps1).

.EXAMPLE
  pwsh .github/scripts/installer.ps1 -Install
.EXAMPLE
  pwsh .github/scripts/installer.ps1 -Version 0.6.0 -Arch x64 -InputDir artifacts/in -OutDir artifacts/release
.EXAMPLE
  pwsh .github/scripts/installer.ps1 -InputDir artifacts -OutDir artifacts/installer -PullRequest 2 -Sha 0123456789abcdef
#>
[CmdletBinding()]
param(
    [string]$Version,
    [ValidateSet('x64', 'arm64')][string[]]$Arch = @('x64', 'arm64'),
    [string]$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..' '..')).Path,
    [string]$InputDir,
    [string]$OutDir,
    [int]$PullRequest,
    [string]$Sha,
    [switch]$Install
)
$ErrorActionPreference = 'Stop'

. (Join-Path $RepoRoot 'eng' 'installer' 'inno.ps1')   # Find-Iscc, Install-InnoSetup, and the pinned $InnoVersion

if (-not $InputDir) { $InputDir = Join-Path $RepoRoot 'artifacts' }
if (-not $OutDir) { $OutDir = Join-Path $RepoRoot 'artifacts' 'release' }
# ISCC resolves a relative path from the script's folder, not from here, so every path it gets must be absolute.
$InputDir = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($InputDir)
$OutDir = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutDir)
if (-not $Version) {
    $global:LASTEXITCODE = 0
    $Version = (& (Join-Path $PSScriptRoot 'check-version.ps1') -RepoRoot $RepoRoot -SkipBranchCheck | Select-Object -Last 1)
    if ($LASTEXITCODE -ne 0 -or -not $Version) { throw 'The version sources disagree; see check-version.ps1.' }
}
if ($PullRequest -gt 0 -and $Sha) { $Version = "$Version-pr$PullRequest-$($Sha.Substring(0, 7))" }
if ($Version -notmatch '^(\d+)\.(\d+)\.(\d+)') { throw "The version '$Version' does not start with major.minor.patch." }
$numericVersion = "$($Matches[1]).$($Matches[2]).$($Matches[3]).0"

$iscc = Find-Iscc
if (-not $iscc -and $Install) { Install-InnoSetup; $iscc = Find-Iscc }
if (-not $iscc) { throw 'ISCC.exe (Inno Setup 7) was not found. Run `pwsh ./build.ps1 -Setup`, or pass -Install.' }
Write-Host "Inno Setup compiler: $iscc"

$script = Join-Path $RepoRoot 'eng' 'installer' 'MagneticBorders.iss'
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$stageRoot = Join-Path $OutDir 'stage-installer'
if (Test-Path $stageRoot) { Remove-Item -Recurse -Force $stageRoot }

try {
    foreach ($a in $Arch) {
        & (Join-Path $PSScriptRoot 'package.ps1') -Version $Version -Arch $a -Engine cpp -RepoRoot $RepoRoot -InputDir $InputDir -OutDir $stageRoot -Folders
        $stage = Join-Path $stageRoot "MagneticBorders-$Version-$a"
        if (-not (Test-Path (Join-Path $stage 'MagneticBorders.exe'))) { throw "Packaging did not produce $stage" }

        & $iscc "/DAppVersion=$Version" "/DNumericVersion=$numericVersion" "/DArch=$a" "/DStageDir=$stage" "/DOutputDir=$OutDir" $script
        if ($LASTEXITCODE -ne 0) { throw "ISCC failed with exit code $LASTEXITCODE for $a." }

        $name = "MagneticBorders-$Version-$a-setup"
        $exe = Join-Path $OutDir "$name.exe"
        if (-not (Test-Path $exe)) { throw "Inno Setup did not produce $exe" }
        Write-Host ("{0}  {1:n1} MB" -f $exe, ((Get-Item $exe).Length / 1MB))
        if ($env:GITHUB_OUTPUT) { "$a=$name" | Out-File -FilePath $env:GITHUB_OUTPUT -Append -Encoding utf8 }
    }
}
finally {
    if (Test-Path $stageRoot) { Remove-Item -Recurse -Force $stageRoot }
}
Write-Host "Built $($Arch.Count) installer(s) for version $Version in $OutDir" -ForegroundColor Green
