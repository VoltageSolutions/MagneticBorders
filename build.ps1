#Requires -Version 7
<#
.SYNOPSIS
  Builds, checks, tests, and packages Magnetic Borders. The one entry point for developers, the build watcher,
  and the GitHub workflows, so a step that passes locally passes in CI.

.DESCRIPTION
  Targets: cpp (C++ engine), rust (Rust engine), settings (settings app), docs (docs site), and application (the
  Application tests in tests/application, which run the published engines with real mouse input; only when named,
  because they take over the mouse).
  Steps run in the order given, for each target in turn:
    restore   fetch pinned dependencies from the lock files
    lint      formatting and static analysis, read-only
    build     release build for -Arch, warnings as errors
    test      the unit, integration, and conformance test groups (x64 only); fails on any failed or skipped
              test, or when a discovered test ran in no group or in more than one (eng/tests.ps1)
    census    after test steps that each ran some of the groups: the summary and the census over all of them
    coverage  tests with coverage; fails below 40 percent line coverage
    publish   release output into artifacts/<target>/<arch>/
    smoke     settings only: starts the published app with --smoke
  A step that does not apply to a target is skipped. The code behind each target is in eng/targets/.

.EXAMPLE
  ./build.ps1                                  # restore, lint, build, and test everything for x64
.EXAMPLE
  ./build.ps1 cpp,rust -Steps lint,test
.EXAMPLE
  ./build.ps1 cpp -Steps test -Group integration     # only the C++ integration tests
.EXAMPLE
  ./build.ps1 application -Steps test -Group desktop  # the Application tests that need no PowerToys
.EXAMPLE
  ./build.ps1 -Arch arm64 -Steps restore,build,publish
.EXAMPLE
  ./build.ps1 -Stage                           # publish the apps and lay them out in artifacts/local/<arch>/ to run
.EXAMPLE
  ./build.ps1 -Setup                           # install the toolchains (elevated, Visual Studio closed)
#>
[CmdletBinding()]
param(
    # Not a ValidateSet: `-Target cpp,rust` from the workflows and the watcher arrives as one string.
    [Parameter(Position = 0)][Alias('Targets')][string[]]$Target = @('cpp', 'rust', 'settings', 'docs'),
    [string[]]$Steps = @('restore', 'lint', 'build', 'test'),
    [ValidateSet('x64', 'arm64')][string]$Arch = 'x64',
    # Test groups for the test step: unit, integration, and conformance. All by default. The application target has
    # its own two: desktop (everything that needs no PowerToys) and powertoys (FancyZones). With neither, it runs both.
    [string[]]$Group = @('unit', 'integration', 'conformance'),
    # Locked restores and deterministic builds, as in GitHub CI.
    [switch]$Ci,
    # Install or check the toolchains (eng/setup-dev.ps1), then exit. Add -CheckOnly to report only.
    [switch]$Setup,
    [switch]$CheckOnly,
    # After the steps, copy the published builds to artifacts/local/<arch>/ in the release zip layout.
    # Without -Steps, the steps are restore, build, and publish.
    [switch]$Stage
)
$ErrorActionPreference = 'Stop'
$eng = Join-Path $PSScriptRoot 'eng'

if ($Setup) {
    & (Join-Path $eng 'setup-dev.ps1') -CheckOnly:$CheckOnly
    exit $LASTEXITCODE
}

$split = { param($v) @($v | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ }) }
$Target = & $split $Target
if ($Stage -and -not $PSBoundParameters.ContainsKey('Steps')) {
    $Steps = @('restore', 'build', 'publish')
    if (-not $PSBoundParameters.ContainsKey('Target')) { $Target = @('cpp', 'rust', 'settings') }
}
$Steps = & $split $Steps
$Group = & $split $Group

$knownTargets = 'cpp', 'rust', 'settings', 'docs', 'application'
$knownSteps = 'restore', 'lint', 'build', 'test', 'census', 'coverage', 'publish', 'smoke'
foreach ($t in $Target) { if ($t -notin $knownTargets) { throw "Unknown target '$t'. Use one or more of: $($knownTargets -join ', ')." } }
foreach ($s in $Steps) { if ($s -notin $knownSteps) { throw "Unknown step '$s'. Use one or more of: $($knownSteps -join ', ')." } }
$knownGroups = 'unit', 'integration', 'conformance', 'desktop', 'powertoys'
foreach ($g in $Group) { if ($g -notin $knownGroups) { throw "Unknown test group '$g'. Use one or more of: $($knownGroups -join ', ')." } }

. (Join-Path $eng 'common.ps1')

foreach ($t in $Target) {
    $ctx = New-CiContext -Target $t -Arch $Arch -Ci:$Ci -Groups $Group
    # A child scope per target, so one target's Invoke-<Step> functions never run for another.
    & {
        . (Join-Path $eng "targets/$t.ps1")
        foreach ($step in $Steps) {
            $fn = "Invoke-$((Get-Culture).TextInfo.ToTitleCase($step))"
            if (-not (Get-Command $fn -CommandType Function -ErrorAction SilentlyContinue)) {
                Write-Host "[$t/$Arch] ${step}: not applicable" -ForegroundColor DarkGray
                continue
            }
            Write-Host "[$t/$Arch] $step" -ForegroundColor Cyan
            $sw = [Diagnostics.Stopwatch]::StartNew()
            Push-Location $ctx.SourceDir
            try { & $fn $ctx } finally { Pop-Location }
            Write-Host ("[$t/$Arch] $step done in {0:n1}s" -f $sw.Elapsed.TotalSeconds) -ForegroundColor Green
        }
    }
}

if ($Stage) { & (Join-Path $eng 'stage-local.ps1') -Arch $Arch }
