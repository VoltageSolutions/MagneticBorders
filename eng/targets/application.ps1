# Application tests (tests/application): the published engines, started as a user would, against real test windows
# and real mouse input, and the published settings app through UI Automation. Build.ps1 runs them only when named
# (-Target application), because they take over the mouse. The test step needs the published apps in
# artifacts/<part>/<arch>/ (./build.ps1 -Target cpp,rust,settings -Steps publish). On ARM64 it runs only the settings
# window tests (the SettingsUi category without the Flyout surface): hosted ARM64 runners do not deliver real mouse
# input, which UI Automation does not need, and their "Microsoft account" prompt holds the foreground, so the flyout,
# which closes when it loses focus, does not stay open.

$script:AppTestProject = 'MagneticBorders.ApplicationTests\MagneticBorders.ApplicationTests.csproj'

function Invoke-Restore($ctx) {
    $restoreArgs = @('restore', $script:AppTestProject)
    if ($ctx.Ci) { $restoreArgs += '--locked-mode' }
    Exec { dotnet @restoreArgs } 'dotnet restore'
}

function Invoke-Lint($ctx) {
    Exec { dotnet format $script:AppTestProject --verify-no-changes --severity error --no-restore } 'dotnet format'
}

function Invoke-Build($ctx) {
    $buildArgs = @('build', $script:AppTestProject, '-c', 'Release', '--no-restore')
    if ($ctx.Ci) { $buildArgs += @('-p:ContinuousIntegrationBuild=true') }
    Exec { dotnet @buildArgs } 'dotnet build'
}

function Invoke-Test($ctx) {
    foreach ($part in 'cpp', 'rust', 'settings') {
        $dir = Join-Path $ctx.RepoRoot "artifacts\$part\$($ctx.Arch)"
        if (-not (Get-ChildItem $dir -Filter '*.exe' -ErrorAction SilentlyContinue)) {
            throw "The published $part engine is missing in $dir. Run ./build.ps1 -Target $part -Steps restore,build,publish -Arch $($ctx.Arch)."
        }
    }
    # Which tests: on ARM64 the settings window tests; with -Group desktop or powertoys, the tests without or with the
    # PowerToys category (CI installs PowerToys between the two runs); otherwise all of them.
    $uiOnly = $ctx.Arch -eq 'arm64'
    $only = @($ctx.Groups | Where-Object { $_ -in 'desktop', 'powertoys' })
    $part = if ($uiOnly) { 'arm64' } elseif ($only.Count -eq 1) { $only[0] } else { $null }
    $folder = Split-Path (Get-TestResultFile $ctx 'application' 'trx')
    $trx = Join-Path $folder $(if ($part) { "application-$part.trx" } else { 'application.trx' })
    if (Test-Path -LiteralPath $trx) { Remove-Item -LiteralPath $trx -Force }
    $testArgs = @('test', $script:AppTestProject, '-c', 'Release', '--no-build', '--results-directory', $folder,
        '--logger', "trx;LogFileName=$(Split-Path $trx -Leaf)")
    $filter = switch ($part) {
        'arm64' { 'Category=SettingsUi&Surface!=Flyout' }
        'desktop' { 'Category!=PowerToys' }
        'powertoys' { 'Category=PowerToys' }
    }
    if ($filter) { $testArgs += @('--filter', $filter) }
    # The attraction drags get one retry each (DragRetry in Harness.cs); each retry is written here and shown as a warning.
    $retries = Join-Path $folder "retries-$(if ($part) { $part } else { 'all' }).txt"
    if (Test-Path -LiteralPath $retries) { Remove-Item -LiteralPath $retries -Force }
    $env:MB_RETRY_LOG = $retries
    $failed = $null
    try { Exec { dotnet @testArgs } 'dotnet test' } catch { $failed = $_.Exception.Message }
    finally { Remove-Item Env:MB_RETRY_LOG -ErrorAction SilentlyContinue }
    if (Test-Path -LiteralPath $retries) {
        foreach ($line in Get-Content -LiteralPath $retries) {
            Write-Host "[application] $line"
            if ($env:GITHUB_ACTIONS) { Write-Host "::warning title=Application test retried::$line" }
        }
    }

    # The same summary and census as the other groups: no failed or skipped test, and every listed test ran. The census
    # covers the full x64 run: one run of all the tests, or the desktop run and then the powertoys run, read together.
    # The ARM64 run is a subset by design.
    $read = { param($file) Read-Trx $file | ForEach-Object { $_ | Add-Member -NotePropertyName Group -NotePropertyValue 'application' -PassThru } }
    $results = @(if (Test-Path -LiteralPath $trx) { & $read $trx })
    $census = switch ($part) {
        'arm64' { Write-Host '[application] census: ARM64 runs the settings window tests only'; $null }
        'desktop' { Write-Host '[application] census: after the powertoys run'; $null }
        'powertoys' {
            $desktop = Join-Path $folder 'application-desktop.trx'
            if (-not (Test-Path -LiteralPath $desktop)) { "The census needs the desktop run first: ./build.ps1 -Target application -Steps test -Group desktop" }
            else { Test-Census $ctx (@(& $read $desktop) + $results) (Get-TestDiscovery $ctx) }
        }
        default { Test-Census $ctx $results (Get-TestDiscovery $ctx) }
    }
    $problems = @($failed, (Show-TestSummary $ctx $results), $census) | Where-Object { $_ }
    if ($problems) { throw ($problems -join '; ') }
}

# Every test the project lists, named as in the TRX file (the census in eng/tests.ps1).
function Get-TestDiscovery($ctx) {
    $listed = dotnet test $script:AppTestProject -c Release --no-build --list-tests
    if ($LASTEXITCODE -ne 0) { throw 'dotnet test --list-tests failed' }
    $listed | Where-Object { $_ -match '^\s{4}\S' } | ForEach-Object { ($_.Trim() -split '\(', 2)[0] }
}
