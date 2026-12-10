# Application tests (tests/application): the published engines, started as a user would, against real test windows
# and real mouse input. Build.ps1 runs them only when named (-Target application), because they take over the mouse.
# The test step needs the published apps in artifacts/<part>/<arch>/ (./build.ps1 -Target cpp,rust -Steps publish).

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
    foreach ($part in 'cpp', 'rust') {
        $dir = Join-Path $ctx.RepoRoot "artifacts\$part\$($ctx.Arch)"
        if (-not (Get-ChildItem $dir -Filter '*.exe' -ErrorAction SilentlyContinue)) {
            throw "The published $part engine is missing in $dir. Run ./build.ps1 -Target $part -Steps restore,build,publish -Arch $($ctx.Arch)."
        }
    }
    $trx = Get-TestResultFile $ctx 'application' 'trx'
    if (Test-Path -LiteralPath $trx) { Remove-Item -LiteralPath $trx -Force }
    $testArgs = @('test', $script:AppTestProject, '-c', 'Release', '--no-build', '--results-directory', (Split-Path $trx),
        '--logger', "trx;LogFileName=$(Split-Path $trx -Leaf)")
    $failed = $null
    try { Exec { dotnet @testArgs } 'dotnet test' } catch { $failed = $_.Exception.Message }

    # The same summary and census as the other groups: no failed or skipped test, and every listed test ran.
    $results = @(if (Test-Path -LiteralPath $trx) {
            Read-Trx $trx | ForEach-Object { $_ | Add-Member -NotePropertyName Group -NotePropertyValue 'application' -PassThru }
        })
    $problems = @($failed, (Show-TestSummary $ctx $results), (Test-Census $ctx $results (Get-TestDiscovery $ctx))) | Where-Object { $_ }
    if ($problems) { throw ($problems -join '; ') }
}

# Every test the project lists, named as in the TRX file (the census in eng/tests.ps1).
function Get-TestDiscovery($ctx) {
    $listed = dotnet test $script:AppTestProject -c Release --no-build --list-tests
    if ($LASTEXITCODE -ne 0) { throw 'dotnet test --list-tests failed' }
    $listed | Where-Object { $_ -match '^\s{4}\S' } | ForEach-Object { ($_.Trim() -split '\(', 2)[0] }
}
