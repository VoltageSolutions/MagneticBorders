#Requires -Version 7
<#
.SYNOPSIS
  Installs or checks every tool needed to build, lint, test, and measure coverage for Magnetic Borders.
  Safe to re-run. Visual Studio changes need an elevated prompt and Visual Studio closed.

.EXAMPLE
  pwsh ./build.ps1 -Setup            # install what is missing
.EXAMPLE
  pwsh ./build.ps1 -Setup -CheckOnly # report only
#>
[CmdletBinding()]
param([switch]$CheckOnly)
$ErrorActionPreference = 'Stop'
$Root = Split-Path -Parent $PSScriptRoot
$missing = [System.Collections.Generic.List[string]]::new()

function Step([string]$Name, [scriptblock]$Test, [scriptblock]$Install) {
    if (& $Test) { Write-Host "  ok       $Name" -ForegroundColor Green; return }
    if ($CheckOnly) { Write-Host "  missing  $Name" -ForegroundColor Yellow; $missing.Add($Name); return }
    Write-Host "  install  $Name" -ForegroundColor Cyan
    & $Install
    if (-not (& $Test)) { Write-Host "  FAILED   $Name" -ForegroundColor Red; $missing.Add($Name) }
}
function Has([string]$cmd) { [bool](Get-Command $cmd -ErrorAction SilentlyContinue) }
# Picks up tools that an installer in this run added to PATH.
function Update-Path {
    $env:Path = @([Environment]::GetEnvironmentVariable('Path', 'Machine'), [Environment]::GetEnvironmentVariable('Path', 'User')) -join ';'
    $cargoBin = Join-Path $env:USERPROFILE '.cargo\bin'
    if ((Test-Path $cargoBin) -and ($env:Path -notlike "*$cargoBin*")) { $env:Path += ";$cargoBin" }
}

Write-Host 'Visual Studio components' -ForegroundColor White
$vsInstallerDir = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer'
$vswhere = Join-Path $vsInstallerDir 'vswhere.exe'
function Find-VS([string]$component) {
    if (-not (Test-Path $vswhere)) { return $null }
    $query = @('-latest', '-prerelease', '-products', '*', '-property', 'installationPath')
    if ($component) { $query += @('-requires', $component) }
    return (& $vswhere @query | Select-Object -First 1)
}
# Any Windows 10 or 11 SDK with the desktop headers.
function Test-WindowsSdk { [bool](Get-ChildItem (Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\Include\10.0.*\um\windows.h') -ErrorAction SilentlyContinue) }
$components = @(
    'Microsoft.VisualStudio.Component.VC.Tools.x86.x64',   # MSVC x64
    'Microsoft.VisualStudio.Component.VC.Tools.ARM64',     # MSVC ARM64 cross tools (C++, Rust, .NET Native AOT)
    'Microsoft.VisualStudio.Component.VC.CMake.Project',   # CMake + Ninja
    'Microsoft.VisualStudio.Component.VC.Llvm.Clang'       # clang-format, clang-tidy
)
$sdkComponent = 'Microsoft.VisualStudio.Component.Windows11SDK.26100'
$vs = Find-VS $null
if (-not $vs) {
    # No Visual Studio at all (the installer alone may be present): install the Build Tools with every component.
    Step 'Visual Studio Build Tools' { [bool](Find-VS $components[0]) } {
        $add = (@('Microsoft.VisualStudio.Workload.VCTools') + $components + $sdkComponent | ForEach-Object { "--add $_" }) -join ' '
        winget install --id Microsoft.VisualStudio.BuildTools -e --accept-source-agreements --accept-package-agreements `
            --override "--passive --wait --norestart --includeRecommended $add"
    }
    $vs = Find-VS $null
}
if ($vs) {
    $installer = Join-Path $vsInstallerDir 'setup.exe'
    $modify = { param($id) Start-Process -Wait -Verb RunAs $installer -ArgumentList "modify --installPath `"$vs`" --add $id --passive --norestart" }
    foreach ($c in $components) {
        Step $c { [bool](Find-VS $c) } { & $modify $c }
    }
    Step 'Windows SDK' { Test-WindowsSdk } { & $modify $sdkComponent }
}

# WinUI 3 builds from NuGet packages (Microsoft.WindowsAppSDK), so the Visual Studio WinUI workload is optional:
# it only adds project templates and XAML tooling. Report it, never fail on it.
$winui = Find-VS 'Microsoft.VisualStudio.ComponentGroup.WindowsAppSDK.Cs'
if ($winui) { Write-Host '  ok       WinUI application development (optional)' -ForegroundColor Green }
else { Write-Host '  optional WinUI application development workload (templates and XAML tooling; not needed to build)' -ForegroundColor DarkGray }

Write-Host 'Rust' -ForegroundColor White
Step 'rustup' { Has rustup } { winget install --id Rustlang.Rustup -e --accept-source-agreements --accept-package-agreements; Update-Path }
Push-Location (Join-Path $Root 'src\MagneticBorders\rust')   # rust-toolchain.toml pins the toolchain here
try {
    Step 'pinned toolchain'        { (rustup show active-toolchain 2>$null) -match 'msvc' } { rustup show active-toolchain | Out-Null }
    Step 'rustfmt + clippy'        { (rustup component list --installed) -match 'clippy' -and (rustup component list --installed) -match 'rustfmt' } { rustup component add rustfmt clippy }
    Step 'llvm-tools-preview'      { (rustup component list --installed) -match 'llvm-tools' } { rustup component add llvm-tools-preview }
    Step 'aarch64-pc-windows-msvc' { (rustup target list --installed) -match 'aarch64-pc-windows-msvc' } { rustup target add aarch64-pc-windows-msvc }
    Step 'cargo-llvm-cov'          { Has cargo-llvm-cov } { cargo install cargo-llvm-cov --locked }
    Step 'cargo-nextest'           { Has cargo-nextest } { cargo install cargo-nextest --locked }
} finally { Pop-Location }

Write-Host 'C++ coverage' -ForegroundColor White
Step 'OpenCppCoverage' { (Has OpenCppCoverage) -or (Test-Path "$env:ProgramFiles\OpenCppCoverage\OpenCppCoverage.exe") } {
    winget install --id OpenCppCoverage.OpenCppCoverage -e --accept-source-agreements --accept-package-agreements
}

Write-Host '.NET' -ForegroundColor White
# global.json pins an SDK with rollForward latestPatch: the same feature band (10.0.4xx) at that patch or later.
$sdkPin = [version](Get-Content -Raw (Join-Path $Root 'global.json') | ConvertFrom-Json).sdk.version
function Test-DotnetSdk {
    if (-not (Has dotnet)) { return $false }
    foreach ($line in @(dotnet --list-sdks 2>$null)) {
        if ($line -match '^(\d+)\.(\d+)\.(\d+)\s') {
            $v = [version]"$($Matches[1]).$($Matches[2]).$($Matches[3])"
            if ($v.Major -eq $sdkPin.Major -and $v.Minor -eq $sdkPin.Minor -and [int]($v.Build / 100) -eq [int]($sdkPin.Build / 100) -and $v.Build -ge $sdkPin.Build) { return $true }
        }
    }
    return $false
}
Step ".NET SDK $sdkPin (global.json)" { Test-DotnetSdk } {
    winget install --id "Microsoft.DotNet.SDK.$($sdkPin.Major)" -e --version "$sdkPin" --accept-source-agreements --accept-package-agreements
    Update-Path
    if (-not (Test-DotnetSdk)) {
        # winget may not carry that exact version: Microsoft's install script fetches any released SDK.
        $script = Join-Path $env:TEMP 'dotnet-install.ps1'
        Invoke-WebRequest 'https://dot.net/v1/dotnet-install.ps1' -OutFile $script
        & $script -Version "$sdkPin" -InstallDir (Join-Path $env:ProgramFiles 'dotnet')
        Update-Path
    }
}
Step 'dotnet local tools' { Push-Location $Root; try { dotnet tool restore *> $null; $LASTEXITCODE -eq 0 } finally { Pop-Location } } { Push-Location $Root; try { dotnet tool restore } finally { Pop-Location } }

Write-Host 'Docs' -ForegroundColor White
Step 'Python 3.12+' { (Has python) -and ((python -c "import sys;print(sys.version_info>=(3,12))") -eq 'True') } { winget install --id Python.Python.3.12 -e --accept-source-agreements --accept-package-agreements }
Step 'zensical' { python -m zensical --version *> $null; $LASTEXITCODE -eq 0 } { python -m pip install --user -r (Join-Path $Root 'docs\requirements.txt') }

Write-Host 'Installer' -ForegroundColor White
. (Join-Path $PSScriptRoot 'installer\inno.ps1')
Step "Inno Setup $InnoVersion" { [bool](Find-Iscc) } { Install-InnoSetup }

if ($missing.Count) { Write-Host "`nStill missing: $($missing -join ', ')" -ForegroundColor Yellow; exit 1 }
Write-Host "`nAll tools present." -ForegroundColor Green
