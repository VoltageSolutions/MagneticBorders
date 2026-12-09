# Test groups for build.ps1's test step: running a part's tests once per group, reading the results, the summary that
# fails on any failed or skipped test, and the census that fails when a test ran in no group or in more than one.
# Groups: unit (pure logic), integration (in-process tests against real Windows), and conformance (the fixtures in
# tests/fixtures through each engine). Results go to artifacts/test-results/<group>/<part>.<xml|trx>. The
# application and installer groups come from the scripts in tests/ (smoke, installer), not from this step.

$script:TestGroups = @('unit', 'integration', 'conformance')

function Get-TestResultFile($ctx, [string]$Group, [string]$Extension = 'xml') {
    $dir = Join-Path $ctx.TestResultsRoot $Group
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
    return Join-Path $dir "$($ctx.Target).$Extension"
}

# Runs each requested group that the part has. Runners maps a group to a script block that runs it and writes its result
# file (Get-TestResultFile). Every group runs even when an earlier one fails; afterwards the summary and, when every
# group ran, the census decide the step's result. The census lists tests with the part's Get-TestDiscovery function.
function Invoke-TestGroups($ctx, [System.Collections.IDictionary]$Runners) {
    $failed = [Collections.Generic.List[string]]::new()
    foreach ($group in $script:TestGroups) {
        if (-not $Runners.Contains($group)) { continue }
        if ($ctx.Groups -notcontains $group) { Write-Host "[$($ctx.Target)] $group tests: not requested" -ForegroundColor DarkGray; continue }
        foreach ($stale in 'xml', 'trx') {
            $old = Join-Path (Join-Path $ctx.TestResultsRoot $group) "$($ctx.Target).$stale"
            if (Test-Path -LiteralPath $old) { Remove-Item -LiteralPath $old -Force }
        }
        Write-Host "[$($ctx.Target)] $group tests" -ForegroundColor Cyan
        try { & $Runners[$group] }
        catch { $failed.Add($group); Write-Host "[$($ctx.Target)] $group tests failed: $($_.Exception.Message)" -ForegroundColor Red }
    }
    $results = @(Read-PartResults $ctx)
    $summaryProblem = Show-TestSummary $ctx $results
    $censusProblem = $null
    $allRan = -not ($Runners.Keys | Where-Object { $ctx.Groups -notcontains $_ })
    if ($allRan) { $censusProblem = Test-Census $ctx $results (Get-TestDiscovery $ctx) }
    else { Write-Host "[$($ctx.Target)] census: not run here, not every group ran (run the census step after the others)" -ForegroundColor DarkGray }
    $problems = @()
    if ($failed.Count -gt 0) { $problems += "test run failed in: $($failed -join ', ')" }
    if ($summaryProblem) { $problems += $summaryProblem }
    if ($censusProblem) { $problems += $censusProblem }
    if ($problems) { throw ($problems -join '; ') }
}

# Every result of this part across the groups: Group, Key (the name the census compares), Name, and Outcome
# (passed, failed, or skipped).
function Read-PartResults($ctx) {
    foreach ($group in $script:TestGroups) {
        foreach ($ext in 'xml', 'trx') {
            $file = Join-Path (Join-Path $ctx.TestResultsRoot $group) "$($ctx.Target).$ext"
            if (-not (Test-Path -LiteralPath $file)) { continue }
            $reader = if ($ext -eq 'trx') { 'Read-Trx' } else { 'Read-JUnit' }
            foreach ($r in (& $reader $file)) { $r | Add-Member -NotePropertyName Group -NotePropertyValue $group -PassThru }
        }
    }
}

# JUnit XML from ctest, cargo-nextest, and tests/common/junit.ps1. The key is classname::name for nextest (the
# classname is the test binary) and the name alone for ctest (whose classname repeats the name).
function Read-JUnit([string]$Path) {
    [xml]$x = Get-Content -LiteralPath $Path -Raw
    foreach ($c in $x.SelectNodes('//testcase')) {
        $outcome = 'passed'
        if ($c.SelectSingleNode('failure') -or $c.SelectSingleNode('error')) { $outcome = 'failed' }
        elseif ($c.SelectSingleNode('skipped') -or $c.status -eq 'notrun' -or $c.status -eq 'disabled') { $outcome = 'skipped' }
        $key = if ($c.classname -and $c.classname -ne $c.name) { "$($c.classname)::$($c.name)" } else { $c.name }
        [pscustomobject]@{ Key = $key; Name = $c.name; Outcome = $outcome }
    }
}

# TRX from dotnet test. The key is the test method (Class.Method), so the rows of a Theory count once.
function Read-Trx([string]$Path) {
    [xml]$x = Get-Content -LiteralPath $Path -Raw
    $ns = [Xml.XmlNamespaceManager]::new($x.NameTable)
    $ns.AddNamespace('t', 'http://microsoft.com/schemas/VisualStudio/TeamTest/2010')
    $methods = @{}
    foreach ($u in $x.SelectNodes('//t:UnitTest', $ns)) {
        $m = $u.SelectSingleNode('t:TestMethod', $ns)
        $methods[$u.id] = "$($m.className).$($m.name)"
    }
    foreach ($r in $x.SelectNodes('//t:UnitTestResult', $ns)) {
        $outcome = switch ($r.outcome) { 'Passed' { 'passed' } 'NotExecuted' { 'skipped' } default { 'failed' } }
        [pscustomobject]@{ Key = $methods[$r.testId]; Name = $r.testName; Outcome = $outcome }
    }
}

# Prints totals per group and names every failed or skipped test. Returns a problem text, or $null.
function Show-TestSummary($ctx, $Results) {
    Write-Host "[$($ctx.Target)] test results" -ForegroundColor Cyan
    foreach ($g in ($Results | Group-Object Group)) {
        $o = $g.Group | Group-Object Outcome -AsHashTable -AsString
        $n = { param($k) if ($o -and $o.ContainsKey($k)) { $o[$k].Count } else { 0 } }
        Write-Host ("  {0,-12} {1,5} tests  {2,5} passed  {3,3} failed  {4,3} skipped" -f $g.Name, $g.Count, (& $n 'passed'), (& $n 'failed'), (& $n 'skipped'))
    }
    $bad = @($Results | Where-Object Outcome -ne 'passed')
    foreach ($b in $bad) { Write-Host "  $($b.Outcome): [$($b.Group)] $($b.Name)" -ForegroundColor Red }
    $failed = @($bad | Where-Object Outcome -eq 'failed').Count
    $skipped = @($bad | Where-Object Outcome -eq 'skipped').Count
    if ($failed -or $skipped) { return "$failed failed and $skipped skipped (skipped tests are not allowed)" }
    return $null
}

# Compares the tests the tools discover with the tests that ran. Every discovered test must have run in exactly one
# group. Writes artifacts/test-results/census/<part>.txt. Returns a problem text, or $null.
function Test-Census($ctx, $Results, $Discovered) {
    $discovered = @($Discovered | Sort-Object -Unique)
    $byKey = $Results | Group-Object Key -AsHashTable -AsString
    $missing = @($discovered | Where-Object { -not $byKey -or -not $byKey.ContainsKey($_) })
    $duplicated = @()
    if ($byKey) {
        foreach ($k in $byKey.Keys) {
            $groups = @($byKey[$k] | ForEach-Object Group | Sort-Object -Unique)
            if ($groups.Count -gt 1) { $duplicated += "$k ($($groups -join ', '))" }
        }
    }
    $ran = if ($byKey) { $byKey.Count } else { 0 }
    $line = "census: discovered $($discovered.Count), ran $ran, missing $($missing.Count), duplicated $($duplicated.Count)"
    $dir = Join-Path $ctx.TestResultsRoot 'census'
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
    $text = @($line) + ($missing | ForEach-Object { "missing: $_" }) + ($duplicated | ForEach-Object { "duplicated: $_" })
    Set-Content -LiteralPath (Join-Path $dir "$($ctx.Target).txt") -Value $text -Encoding utf8
    $color = if ($missing.Count -or $duplicated.Count) { 'Red' } else { 'Green' }
    Write-Host "[$($ctx.Target)] $line" -ForegroundColor $color
    foreach ($t in ($text | Select-Object -Skip 1)) { Write-Host "  $t" -ForegroundColor Red }
    if ($missing.Count -or $duplicated.Count) { return "the census found $($missing.Count) missing and $($duplicated.Count) duplicated tests" }
    return $null
}

# The census step: after the groups ran in separate test steps (as CI does, to run unit tests of every part at once and
# integration tests one part at a time), reads every group's results, prints the summary, and runs the census.
function Invoke-Census($ctx) {
    if (-not (Get-Command Get-TestDiscovery -CommandType Function -ErrorAction SilentlyContinue)) {
        Write-Host "[$($ctx.Target)] census: no tests" -ForegroundColor DarkGray
        return
    }
    if ($ctx.Arch -ne 'x64') { Write-Host 'tests run on x64 only; no census'; return }
    $results = @(Read-PartResults $ctx)
    $problems = @(Show-TestSummary $ctx $results) + @(Test-Census $ctx $results (Get-TestDiscovery $ctx)) | Where-Object { $_ }
    if ($problems) { throw ($problems -join '; ') }
}
