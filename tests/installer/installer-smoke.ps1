#Requires -Version 7
<#
.SYNOPSIS
  Installs, upgrades, and uninstalls a Magnetic Borders installer in silent mode, and checks what each step leaves behind.

.DESCRIPTION
  The test runs these steps for the current user, against a temporary install folder:
    1. A clean install: files, the uninstall entry, and no startup entry or settings file yet.
    2. An upgrade with the startup task, while the app runs and a settings.json and a stale file exist. The
       running app must be closed, the stale file removed, and the Run value must hold the quoted path of the
       installed app (INST-018).
    3. An uninstall that keeps the settings folder and removes the Run value.
    4. An install and an uninstall with /PURGEDATA, which removes the settings folder.
    5. An install into the default folder, which is the settings folder: the uninstall removes the program and keeps
       settings and logs.
  It writes to the real %LOCALAPPDATA%\MagneticBorders and HKCU, so it runs on a CI runner (CI is set) or on a test
  machine with -Force, and only when that settings folder does not exist yet.
  If the engine does not start (a runner with no usable desktop), the app-running checks are skipped with a warning.

.EXAMPLE
  pwsh tests/installer/installer-smoke.ps1 -InstallerPath artifacts/installer/MagneticBorders-0.6.0-x64-setup.exe -Force
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$InstallerPath,
    [switch]$Force,
    # Also write every check as JUnit XML for the Installer Tests report.
    [string]$JUnitPath
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '..\common\junit.ps1')

if (-not $Force -and -not $env:CI) {
    throw 'This test installs and removes the app for the current user. Run it on a CI runner or a test machine, or pass -Force.'
}
$installer = (Resolve-Path -LiteralPath $InstallerPath).Path
if ((Split-Path $installer -Leaf) -notmatch '^MagneticBorders-(?<version>.+)-(?<arch>x64|arm64)-setup\.exe$') {
    throw "Unexpected installer name: $installer"
}
$version = $Matches['version']
$arch = $Matches['arch']
$suite = New-JUnitSuite "installer-$arch"
$script:Part = 'setup'

$uninstallKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{CCBF5D12-4F34-4F27-84AD-BED380248A79}_is1'
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$dataDir = Join-Path $env:LOCALAPPDATA 'MagneticBorders'
$defaultDir = Join-Path $env:LOCALAPPDATA 'Programs\Magnetic Borders'
$settingsFile = Join-Path $dataDir 'settings.json'
$root = Join-Path ([IO.Path]::GetTempPath()) ("mb-installer-" + [guid]::NewGuid().ToString('N'))
$installDir = Join-Path $root 'app'
$logFile = Join-Path $root 'setup.log'
$appExe = Join-Path $installDir 'MagneticBorders.exe'

if (Test-Path -LiteralPath $dataDir) { throw "$dataDir already exists; this test would remove it." }
if (Test-Path -LiteralPath $uninstallKey) { throw 'Magnetic Borders is already installed for this user; uninstall it first.' }
if (Test-Path -LiteralPath $defaultDir) { throw "$defaultDir already exists; this test would remove it." }
New-Item -ItemType Directory -Path $root | Out-Null

# One check, reported as one JUnit case named after the part of the test it belongs to.
function Assert-That([bool]$Condition, [string]$Message) {
    if (-not $Condition) {
        Add-JUnitCase $suite "$($script:Part): $Message" 'failed' "FAILED: $Message"
        throw "FAILED: $Message"
    }
    Add-JUnitCase $suite "$($script:Part): $Message"
    Write-Host "ok: $Message"
}

function Show-Log {
    if (Test-Path -LiteralPath $logFile) { Get-Content -LiteralPath $logFile | Select-Object -Last 60 | ForEach-Object { Write-Host "  setup.log: $_" } }
}

function Invoke-Setup([string[]]$Extra = @(), [switch]$DefaultFolder) {
    $arguments = @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/LOG=`"$logFile`"") + $Extra
    if (-not $DefaultFolder) { $arguments += "/DIR=`"$installDir`"" }
    $p = Start-Process -FilePath $installer -ArgumentList $arguments -Wait -PassThru
    if ($p.ExitCode -ne 0) { Show-Log; throw "The installer exited with code $($p.ExitCode)." }
}

function Invoke-Uninstall([string[]]$Extra = @(), [string]$Folder = $installDir) {
    $arguments = @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/LOG=`"$logFile`"") + $Extra
    $p = Start-Process -FilePath (Join-Path $Folder 'unins000.exe') -ArgumentList $arguments -Wait -PassThru
    if ($p.ExitCode -ne 0) { Show-Log; throw "The uninstaller exited with code $($p.ExitCode)." }
    # The first uninstaller process hands over to a copy in the temporary folder; wait for the folder to go.
    $deadline = (Get-Date).AddSeconds(30)
    while ((Test-Path -LiteralPath (Join-Path $Folder 'MagneticBorders.exe')) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 300 }
}

# The engine's pipe for this user and session (PIPE-001).
$pipeName = 'MagneticBorders-{0}-{1}' -f [System.Security.Principal.WindowsIdentity]::GetCurrent().User.Value, (Get-Process -Id $PID).SessionId

function Test-EnginePipe {
    $pipe = New-Object System.IO.Pipes.NamedPipeClientStream('.', $pipeName, [System.IO.Pipes.PipeDirection]::InOut)
    try { $pipe.Connect(500); return $true } catch { return $false } finally { $pipe.Dispose() }
}

# Sends one command and returns the reply line, or $null when the engine does not answer.
function Send-EngineCommand([string]$Command) {
    $pipe = New-Object System.IO.Pipes.NamedPipeClientStream('.', $pipeName, [System.IO.Pipes.PipeDirection]::InOut)
    try {
        $pipe.Connect(2000)
        $writer = [IO.StreamWriter]::new($pipe); $writer.AutoFlush = $true
        $writer.WriteLine("{`"cmd`":`"$Command`"}")
        $read = [IO.StreamReader]::new($pipe).ReadLineAsync()
        if ($read.Wait(2000)) { return $read.Result } else { return $null }
    } catch { return $null } finally { $pipe.Dispose() }
}

# Checks the pipe of the running engine end to end: its security, a client that never reads, and quit.
function Test-RunningEnginePipe([System.Diagnostics.Process]$Engine) {
    # PIPE-002: owned by the user, and one allow entry for the user only, also on the elevated runner.
    Add-Type -AssemblyName System.IO.Pipes.AccessControl
    $pipe = New-Object System.IO.Pipes.NamedPipeClientStream('.', $pipeName, [System.IO.Pipes.PipeDirection]::InOut)
    $pipe.Connect(2000)
    $acl = [System.IO.Pipes.PipesAclExtensions]::GetAccessControl($pipe)
    $pipe.Dispose()
    $me = [System.Security.Principal.WindowsIdentity]::GetCurrent().User
    $sid = [System.Security.Principal.SecurityIdentifier]
    Assert-That ($acl.GetOwner($sid) -eq $me) 'the pipe is owned by the current user'
    $rules = @($acl.GetAccessRules($true, $true, $sid))
    Assert-That ($rules.Count -eq 1 -and $rules[0].IdentityReference -eq $me -and $rules[0].AccessControlType -eq 'Allow') 'only the current user may open the pipe'

    # R-01 and C-02: a client that sends a request and never reads its reply does not stall other clients.
    $idle = New-Object System.IO.Pipes.NamedPipeClientStream('.', $pipeName, [System.IO.Pipes.PipeDirection]::InOut)
    $idle.Connect(2000)
    $bytes = [Text.Encoding]::UTF8.GetBytes("{`"cmd`":`"status`"}`n")
    $idle.Write($bytes, 0, $bytes.Length)
    $status = Send-EngineCommand 'status'
    Assert-That ($status -match '"ok":true') "the engine answers while another client does not read (reply: $status)"

    # PIPE-014 and C-01: quit gets its reply, then the engine exits, with the idle client still connected.
    $reply = Send-EngineCommand 'quit'
    Assert-That ($reply -match '"ok":true') "quit gets a reply before the engine exits (reply: $reply)"
    Assert-That ($Engine.WaitForExit(5000)) 'the engine exits after quit, with a client still connected'
    $idle.Dispose()
}

function Wait-Until([scriptblock]$Condition, [int]$Seconds) {
    $deadline = (Get-Date).AddSeconds($Seconds)
    while ((Get-Date) -lt $deadline) {
        if (& $Condition) { return $true }
        Start-Sleep -Milliseconds 300
    }
    return $false
}

function Start-Engine {
    $p = Start-Process -FilePath $appExe -PassThru
    if (Wait-Until { Test-EnginePipe } 15) { return $p }
    Write-Warning 'The engine did not start on this machine, so the app-running checks are skipped.'
    Add-JUnitCase $suite "$($script:Part): the installed engine starts" 'skipped' 'The engine did not start within 15 seconds.'
    if (-not $p.HasExited) { $p.Kill() }
    return $null
}

try {
    Write-Host "Installer: $installer (version $version, $arch)"

    $script:Part = 'clean install'
    # 1. Clean install.
    Invoke-Setup
    Assert-That (Test-Path -LiteralPath $appExe) 'MagneticBorders.exe is installed'
    Assert-That (Test-Path -LiteralPath (Join-Path $installDir 'settings\MagneticBorders.Settings.exe')) 'the settings app is installed'
    Assert-That (Test-Path -LiteralPath (Join-Path $installDir 'LICENSE')) 'LICENSE is installed'
    Assert-That (Test-Path -LiteralPath (Join-Path $installDir 'unins000.exe')) 'the uninstaller is installed'
    $entry = Get-ItemProperty -LiteralPath $uninstallKey
    Assert-That ($entry.DisplayName -eq 'Magnetic Borders') 'the uninstall entry is named Magnetic Borders, without the version'
    Assert-That ($entry.DisplayVersion -eq $version) "the uninstall entry shows version $version"
    Assert-That ($entry.Publisher -eq 'Voltage Solutions') 'the uninstall entry shows the publisher'
    Assert-That (-not (Get-ItemProperty -LiteralPath $runKey -Name 'MagneticBorders' -ErrorAction SilentlyContinue)) 'no startup entry without the startup task'
    Assert-That (-not (Test-Path -LiteralPath $settingsFile)) 'no settings.json without the startup task'

    $script:Part = 'upgrade'
    # 2. Upgrade over the running app, with the startup task.
    New-Item -ItemType Directory -Force -Path $dataDir | Out-Null
    $oldSettings = '{"schema":1,"enabled":false,"excluded_apps":["a.exe"],"extra":{"list":[1,2]}}'
    [IO.File]::WriteAllText($settingsFile, $oldSettings, [Text.UTF8Encoding]::new($false))
    Set-Content -LiteralPath (Join-Path $installDir 'settings\stale.dll') -Value 'old'
    $engine = Start-Engine
    Invoke-Setup @('/TASKS="startup"')
    if ($engine) { Assert-That $engine.HasExited 'the installer closed the running app' }
    Assert-That ([bool](Select-String -LiteralPath $logFile -Pattern 'Version check: installed .+, installing .+, order 0' -Quiet)) 'the installer sees the earlier install as the same release'
    Assert-That (-not (Test-Path -LiteralPath (Join-Path $installDir 'settings\stale.dll'))) 'a file the new version does not have is removed'
    $run = (Get-ItemProperty -LiteralPath $runKey -Name 'MagneticBorders' -ErrorAction SilentlyContinue).MagneticBorders
    Assert-That ($run -eq "`"$appExe`"") 'the startup task writes the Run value with the quoted path of the installed app'
    Assert-That ([IO.File]::ReadAllText($settingsFile) -eq $oldSettings) 'the upgrade keeps settings.json'

    $engine = Start-Engine
    if ($engine) {
        Test-RunningEnginePipe $engine
        $engine = Start-Engine
    }

    $script:Part = 'uninstall'
    # 3. Uninstall, keeping settings.
    Invoke-Uninstall
    if ($engine) { Assert-That $engine.HasExited 'the uninstaller closed the running app' }
    Assert-That (-not (Test-Path -LiteralPath $appExe)) 'the program files are removed'
    Assert-That (-not (Test-Path -LiteralPath $uninstallKey)) 'the uninstall entry is removed'
    Assert-That (-not (Get-ItemProperty -LiteralPath $runKey -Name 'MagneticBorders' -ErrorAction SilentlyContinue)) 'the startup entry is removed'
    Assert-That (Test-Path -LiteralPath $settingsFile) 'settings are kept by a silent uninstall'

    $script:Part = 'uninstall with /PURGEDATA'
    # 4. Uninstall with /PURGEDATA.
    Invoke-Setup
    Invoke-Uninstall @('/PURGEDATA')
    Assert-That (-not (Test-Path -LiteralPath $dataDir)) '/PURGEDATA removes the settings folder'

    $script:Part = 'default folder'
    # 5. The default folder is %LOCALAPPDATA%\Programs\Magnetic Borders, apart from the settings and logs.
    New-Item -ItemType Directory -Force -Path (Join-Path $dataDir 'logs') | Out-Null
    [IO.File]::WriteAllText($settingsFile, '{"schema":1}', [Text.UTF8Encoding]::new($false))
    Invoke-Setup -DefaultFolder
    Assert-That (Test-Path -LiteralPath (Join-Path $defaultDir 'MagneticBorders.exe')) 'the default folder is %LOCALAPPDATA%\Programs\Magnetic Borders'
    Assert-That (-not (Test-Path -LiteralPath (Join-Path $dataDir 'MagneticBorders.exe'))) 'nothing is installed in the settings folder'
    Invoke-Uninstall -Folder $defaultDir
    Assert-That (-not (Test-Path -LiteralPath (Join-Path $defaultDir 'MagneticBorders.exe'))) 'the program is removed from the default folder'
    Assert-That ((Test-Path -LiteralPath $settingsFile) -and (Test-Path -LiteralPath (Join-Path $dataDir 'logs'))) 'settings and logs stay'

    Write-Host 'Installer test passed.' -ForegroundColor Green
}
catch {
    Show-Log
    $last = if ($suite.Cases.Count) { $suite.Cases[$suite.Cases.Count - 1] } else { $null }
    if (-not $last -or $last.Outcome -ne 'failed') { Add-JUnitCase $suite "$($script:Part): runs to the end" 'failed' $_.Exception.Message }
    throw
}
finally {
    Save-JUnit $suite $JUnitPath
    foreach ($p in @(Get-Process -Name 'MagneticBorders', 'MagneticBorders.Settings' -ErrorAction SilentlyContinue)) {
        if ($p.Path -and $p.Path.StartsWith($root, [StringComparison]::OrdinalIgnoreCase)) { $p.Kill() }
    }
    if (Test-Path -LiteralPath $uninstallKey) {
        $unins = Join-Path (Get-ItemProperty -LiteralPath $uninstallKey).InstallLocation 'unins000.exe'
        if (Test-Path -LiteralPath $unins) { Start-Process -FilePath $unins -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/PURGEDATA' -Wait }
    }
    Remove-ItemProperty -LiteralPath $runKey -Name 'MagneticBorders' -ErrorAction SilentlyContinue
    Remove-Item -LiteralPath $dataDir -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item -LiteralPath $defaultDir -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item -LiteralPath $root -Recurse -Force -ErrorAction SilentlyContinue
}
