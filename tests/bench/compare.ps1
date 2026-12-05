#Requires -Version 7
<#
.SYNOPSIS
  Quick comparison of the two engines: runs tests/bench/bench.ps1 with short defaults and prints the summary.

.DESCRIPTION
  The build watcher calls this for the "compare" target. It expects the published builds (build.ps1 -Steps
  publish, then eng/stage-local.ps1). Parameters override the quick defaults, for example -IdleSeconds 60. For a full run, call tests/bench/bench.ps1 directly.

.EXAMPLE
  pwsh tests/bench/compare.ps1
.EXAMPLE
  pwsh tests/bench/compare.ps1 -Runs 3 -Engines cpp,rust
#>
[CmdletBinding()]
param(
    [int]$Runs = 2,
    [int]$IdleSeconds = 20,
    [int]$Drags = 5,
    [int]$AttractDrags = 3,
    [int]$SoakDrags = 100,
    [ValidateSet('cpp', 'rust')][string[]]$Engines = @('cpp', 'rust')
)
$ErrorActionPreference = 'Stop'
$bench = Join-Path $PSScriptRoot 'bench.ps1'
& $bench -Runs $Runs -IdleSeconds $IdleSeconds -Drags $Drags -AttractDrags $AttractDrags -SoakDrags $SoakDrags -Engines $Engines
exit $LASTEXITCODE
