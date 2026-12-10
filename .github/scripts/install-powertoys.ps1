#Requires -Version 7
<#
.SYNOPSIS
  Installs a pinned PowerToys for the current user and turns on FancyZones, for the PowerToys Application tests.

.DESCRIPTION
  Downloads the per-user PowerToys installer of the pinned version from its GitHub release, checks its SHA-256, and
  installs it silently. PowerToys writes its settings on its first start, so the script starts it, waits for
  %LOCALAPPDATA%\Microsoft\PowerToys\settings.json, stops it, turns FancyZones on in that file, and starts it again.
  The Settings and first-run windows are closed, since they would take the foreground. Fails when FancyZones is not
  running at the end.
#>
param(
    [string]$Version = '0.102.3290.0',
    [string]$Tag = 'v0.102.3290',
    [string]$Sha256 = '5B65A6711D21B3AD6B44D84FE7944E1B9CD605D95F4C1533049465D31431884F',
    [ValidateSet('x64', 'arm64')][string]$Arch = 'x64'
)
$ErrorActionPreference = 'Stop'

$name = "PowerToysUserSetup-$Version-$Arch.exe"
$setup = Join-Path ([IO.Path]::GetTempPath()) $name
$clock = [Diagnostics.Stopwatch]::StartNew()
Invoke-WebRequest "https://github.com/microsoft/PowerToys/releases/download/$Tag/$name" -OutFile $setup
$hash = (Get-FileHash $setup -Algorithm SHA256).Hash
Write-Host "[powertoys] downloaded $name in $([int]$clock.Elapsed.TotalSeconds) s, SHA-256 $hash"
if ($hash -ne $Sha256) { throw "The PowerToys installer's SHA-256 is $hash, not the pinned $Sha256." }

$clock.Restart()
$p = Start-Process $setup -ArgumentList '/quiet', '/norestart' -PassThru -Wait
if ($p.ExitCode -ne 0) { throw "The PowerToys installer exited with $($p.ExitCode)." }
$exe = Join-Path $env:LOCALAPPDATA 'PowerToys\PowerToys.exe'
if (-not (Test-Path $exe)) { throw "PowerToys.exe is not in $exe after the install." }
Write-Host "[powertoys] installed in $([int]$clock.Elapsed.TotalSeconds) s"

function Stop-PowerToys {
    Get-Process | Where-Object ProcessName -like 'PowerToys*' | Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep 2
}

$settings = Join-Path $env:LOCALAPPDATA 'Microsoft\PowerToys\settings.json'
if (-not (Get-Process PowerToys -ErrorAction SilentlyContinue)) { Start-Process $exe }
for ($i = 0; $i -lt 60 -and -not (Test-Path $settings); $i++) { Start-Sleep 1 }
if (-not (Test-Path $settings)) { throw "PowerToys did not write $settings within 60 s." }
Start-Sleep 5
Stop-PowerToys

$json = Get-Content $settings -Raw | ConvertFrom-Json
$json.enabled | Add-Member -Force -NotePropertyName FancyZones -NotePropertyValue $true
$json | ConvertTo-Json -Depth 20 | Set-Content $settings

Start-Process $exe
for ($i = 0; $i -lt 30 -and -not (Get-Process PowerToys.FancyZones -ErrorAction SilentlyContinue); $i++) { Start-Sleep 1 }
Start-Sleep 5
Get-Process | Where-Object { $_.ProcessName -like 'PowerToys.Settings*' -or $_.ProcessName -like '*OOBE*' } |
    Stop-Process -Force -ErrorAction SilentlyContinue
if (-not (Get-Process PowerToys.FancyZones -ErrorAction SilentlyContinue)) { throw 'FancyZones is not running after PowerToys started.' }
Write-Host "[powertoys] running: $((Get-Process | Where-Object ProcessName -like 'PowerToys*' | ForEach-Object ProcessName | Sort-Object -Unique) -join ', ')"
