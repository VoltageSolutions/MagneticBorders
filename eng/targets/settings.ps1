# WinUI 3 settings app (src/MagneticBorders.Settings): restore, lint, build, test, coverage, publish.
# Called by build.ps1 with the context from common.ps1. Runs in src/MagneticBorders.Settings.

function Get-SettingsPlatform($ctx) { if ($ctx.Arch -ieq 'arm64') { 'ARM64' } else { 'x64' } }

# MSBuild properties that make a CI build reproducible.
function Get-SettingsCiProps($ctx) {
    if ($ctx.Ci) { return @('-p:ContinuousIntegrationBuild=true', '-p:Deterministic=true') }
    return @()
}

function Invoke-Restore($ctx) {
    $restoreArgs = @('restore', 'MagneticBorders.Settings.slnx')
    if ($ctx.Ci) { $restoreArgs += '--locked-mode' }
    Exec { dotnet @restoreArgs } 'dotnet restore'
    Push-Location $ctx.RepoRoot
    try { Exec { dotnet tool restore } 'dotnet tool restore' } finally { Pop-Location }
}

function Invoke-Lint($ctx) {
    # C#: formatting and analyzer findings at error severity (warnings are errors in the build itself).
    Exec { dotnet format MagneticBorders.Settings.slnx --verify-no-changes --severity error --no-restore } 'dotnet format'

    # XAML: XamlStyler in passive mode reports files that need formatting and never rewrites them.
    Push-Location $ctx.RepoRoot
    try {
        Exec { dotnet tool restore } 'dotnet tool restore'
        $config = Join-Path $ctx.RepoRoot 'Settings.XamlStyler'
        $files = Get-ChildItem (Join-Path $ctx.RepoRoot 'src\MagneticBorders.Settings') -Recurse -Filter '*.xaml' |
            Where-Object { $_.FullName -notmatch '\\(obj|bin|\.vs)\\' }
        $env:DOTNET_ROLL_FORWARD = 'Major'   # the tool may target an older runtime than the pinned SDK provides
        foreach ($f in $files) {
            Exec { dotnet xstyler --passive --config $config --file $f.FullName } "xstyler $($f.Name)"
        }
    } finally { Pop-Location }
}

function Invoke-Build($ctx) {
    $platform = Get-SettingsPlatform $ctx
    $buildArgs = @('build', 'MagneticBorders.Settings.slnx', '-c', 'Release', "-p:Platform=$platform", '--no-restore') + (Get-SettingsCiProps $ctx)
    Exec { dotnet @buildArgs } 'dotnet build'
}

# Test classes that use real Windows: a named pipe (PipeEngineClientTests) and the registry (RunKeyStartupEntryTests).
$script:SettingsIntegration = @('PipeEngineClientTests', 'RunKeyStartupEntryTests')

function Invoke-Test($ctx) {
    if ($ctx.Arch -ieq 'arm64') { Write-Host 'Tests run on x64 only; skipped.' -ForegroundColor DarkGray; return }
    $project = 'tests\MagneticBorders.Settings.Tests.csproj'
    $classes = $script:SettingsIntegration | ForEach-Object { "MagneticBorders.Settings.Tests.$_." }
    $dotnetTest = { param([string]$Group, [string]$Filter)
        $trx = Get-TestResultFile $ctx $Group 'trx'
        $testArgs = @('test', $project, '-c', 'Release', '-p:Platform=x64', '--no-restore', '--filter', $Filter,
            '--results-directory', (Split-Path $trx), '--logger', "trx;LogFileName=$(Split-Path $trx -Leaf)")
        Exec { dotnet @testArgs } "dotnet test ($Group)"
    }
    Invoke-TestGroups $ctx ([ordered]@{
            unit        = { & $dotnetTest 'unit' (($classes | ForEach-Object { "FullyQualifiedName!~$_" }) -join '&') }
            integration = { & $dotnetTest 'integration' (($classes | ForEach-Object { "FullyQualifiedName~$_" }) -join '|') }
        })
}

# Every test the part's tools discover, named as in its result files (the census in eng/tests.ps1).
function Get-TestDiscovery($ctx) {
    $project = 'tests\MagneticBorders.Settings.Tests.csproj'
    # xUnit lists each test as Namespace.Class.Method, with the arguments of a Theory row in parentheses.
    $listed = dotnet test $project -c Release -p:Platform=x64 --no-restore --list-tests
    if ($LASTEXITCODE -ne 0) { throw 'dotnet test --list-tests failed' }
    $listed | Where-Object { $_ -match '^\s{4}\S' } | ForEach-Object { ($_.Trim() -split '\(', 2)[0] }
}

# Starts the published app with --smoke: it opens the settings window and the flyout, then exits. Run after publish.
# An ARM64 build only runs on an ARM64 machine; an x64 build also runs on ARM64 under emulation.
function Invoke-Smoke($ctx) {
    if ($ctx.Arch -ieq 'arm64' -and $env:PROCESSOR_ARCHITECTURE -ine 'ARM64') { Write-Host 'An ARM64 build needs an ARM64 machine; skipped.' -ForegroundColor DarkGray; return }
    $exe = Join-Path $ctx.ArtifactsDir 'MagneticBorders.Settings.exe'
    if (-not (Test-Path $exe)) { throw "Missing $exe. Run the publish step for $($ctx.Arch) first." }
    $junit = Join-Path $ctx.TestResultsRoot "application\settings-smoke-$($ctx.Arch).xml"
    Exec { pwsh -NoProfile -File (Join-Path $ctx.RepoRoot 'tests\smoke\smoke-settings.ps1') -ExePath $exe -JUnitPath $junit } 'settings smoke test'
}

function Invoke-Coverage($ctx) {
    if ($ctx.Arch -ieq 'arm64') { Write-Host 'Coverage runs on x64 only; skipped.' -ForegroundColor DarkGray; return }
    $raw = Join-Path $ctx.TestWork 'coverage-raw'
    if (Test-Path $raw) { Remove-Item $raw -Recurse -Force }
    $testArgs = @('test', 'tests\MagneticBorders.Settings.Tests.csproj', '-c', 'Release', '-p:Platform=x64', '--no-restore',
        '--collect:XPlat Code Coverage', '--settings', 'tests\coverage.runsettings', '--results-directory', $raw)
    Exec { dotnet @testArgs } 'dotnet test (coverage)'

    Push-Location $ctx.RepoRoot
    try {
        Exec { dotnet tool restore } 'dotnet tool restore'
        $merged = Join-Path $ctx.TestWork 'coverage-merged'
        $rgArgs = @("-reports:$raw\**\coverage.cobertura.xml", "-targetdir:$merged", '-reporttypes:Cobertura;TextSummary')
        Exec { dotnet reportgenerator @rgArgs } 'reportgenerator'
        New-Item -ItemType Directory -Force -Path $ctx.CoverageDir | Out-Null
        $out = Join-Path $ctx.CoverageDir 'settings.cobertura.xml'
        Copy-Item (Join-Path $merged 'Cobertura.xml') $out -Force
        Get-Content (Join-Path $merged 'Summary.txt') | Write-Host
        Assert-Coverage $out 40
    } finally { Pop-Location }
}

function Invoke-Publish($ctx) {
    $platform = Get-SettingsPlatform $ctx
    if (Test-Path $ctx.ArtifactsDir) { Remove-Item (Join-Path $ctx.ArtifactsDir '*') -Recurse -Force }
    $publishDir = $ctx.ArtifactsDir.TrimEnd('\') + '\'
    $pubArgs = @('publish', 'app\MagneticBorders.Settings.csproj', '-c', 'Release', "-p:Platform=$platform", '--self-contained',
        '--no-restore', "-p:PublishDir=$publishDir") + (Get-SettingsCiProps $ctx)
    Exec { dotnet @pubArgs } 'dotnet publish'
    # The Native AOT symbols file is ~35 MB and is not needed at run time.
    Get-ChildItem $ctx.ArtifactsDir -Filter '*.pdb' -Recurse | Remove-Item -Force
}
