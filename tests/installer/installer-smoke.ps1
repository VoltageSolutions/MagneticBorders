#Requires -Version 7
<#
.SYNOPSIS
  Installs, upgrades, and uninstalls a Magnetic Borders installer in silent mode, and checks what each step leaves behind.

.DESCRIPTION
  The test runs these steps for the current user, against a temporary install folder:
    1. A clean install: files, the uninstall entry, and no startup entry or settings file yet.
    2. An upgrade with the startup task, while the app runs and an old settings.json and a stale file exist. The
       running app must be closed, the stale file removed, and settings.json must keep its other keys and gain
       start_at_login. The installed app is then started, and must write its Run key (ENG-060).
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
    [switch]$Force
)
$ErrorActionPreference = 'Stop'

if (-not $Force -and -not $env:CI) {
    throw 'This test installs and removes the app for the current user. Run it on a CI runner or a test machine, or pass -Force.'
}
$installer = (Resolve-Path -LiteralPath $InstallerPath).Path
if ((Split-Path $installer -Leaf) -notmatch '^MagneticBorders-(?<version>.+)-(?<arch>x64|arm64)-setup\.exe$') {
    throw "Unexpected installer name: $installer"
}
$version = $Matches['version']
$arch = $Matches['arch']

$uninstallKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{CCBF5D12-4F34-4F27-84AD-BED380248A79}_is1'
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$dataDir = Join-Path $env:LOCALAPPDATA 'MagneticBorders'
$settingsFile = Join-Path $dataDir 'settings.json'
$root = Join-Path ([IO.Path]::GetTempPath()) ("mb-installer-" + [guid]::NewGuid().ToString('N'))
$installDir = Join-Path $root 'app'
$logFile = Join-Path $root 'setup.log'
$appExe = Join-Path $installDir 'MagneticBorders.exe'

if (Test-Path -LiteralPath $dataDir) { throw "$dataDir already exists; this test would remove it." }
if (Test-Path -LiteralPath $uninstallKey) { throw 'Magnetic Borders is already installed for this user; uninstall it first.' }
New-Item -ItemType Directory -Path $root | Out-Null

function Assert-That([bool]$Condition, [string]$Message) {
    if (-not $Condition) { throw "FAILED: $Message" }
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

function Test-EnginePipe {
    $pipe = New-Object System.IO.Pipes.NamedPipeClientStream('.', 'MagneticBorders', [System.IO.Pipes.PipeDirection]::InOut)
    try { $pipe.Connect(500); return $true } catch { return $false } finally { $pipe.Dispose() }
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
    if (-not $p.HasExited) { $p.Kill() }
    return $null
}

try {
    Write-Host "Installer: $installer (version $version, $arch)"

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

    # 2. Upgrade over the running app, with the startup task.
    New-Item -ItemType Directory -Force -Path $dataDir | Out-Null
    [IO.File]::WriteAllText($settingsFile, '{"schema":1,"enabled":false,"excluded_apps":["a.exe"],"extra":{"list":[1,2]}}', [Text.UTF8Encoding]::new($false))
    Set-Content -LiteralPath (Join-Path $installDir 'settings\stale.dll') -Value 'old'
    $engine = Start-Engine
    Invoke-Setup @('/TASKS="startup"')
    if ($engine) { Assert-That $engine.HasExited 'the installer closed the running app' }
    Assert-That ([bool](Select-String -LiteralPath $logFile -Pattern 'Version check: installed .+, installing .+, order 0' -Quiet)) 'the installer sees the earlier install as the same release'
    Assert-That (-not (Test-Path -LiteralPath (Join-Path $installDir 'settings\stale.dll'))) 'a file the new version does not have is removed'
    $bytes = [IO.File]::ReadAllBytes($settingsFile)
    Assert-That (-not ($bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF)) 'settings.json has no byte order mark'
    $settings = Get-Content -LiteralPath $settingsFile -Raw | ConvertFrom-Json
    Assert-That ($settings.start_at_login -eq $true) 'the startup task sets start_at_login'
    Assert-That ($settings.enabled -eq $false -and $settings.schema -eq 1) 'settings.json keeps its other values'
    Assert-That (@($settings.excluded_apps).Count -eq 1 -and @($settings.extra.list).Count -eq 2) 'settings.json keeps its lists and unknown keys'

    $engine = Start-Engine
    if ($engine) {
        $wrote = Wait-Until { [bool](Get-ItemProperty -LiteralPath $runKey -Name 'MagneticBorders' -ErrorAction SilentlyContinue) } 15
        Assert-That $wrote 'the running app writes its startup entry from start_at_login'
    }
    else {
        New-ItemProperty -LiteralPath $runKey -Name 'MagneticBorders' -Value "`"$appExe`"" -PropertyType String -Force | Out-Null
    }

    # 3. Uninstall, keeping settings.
    Invoke-Uninstall
    if ($engine) { Assert-That $engine.HasExited 'the uninstaller closed the running app' }
    Assert-That (-not (Test-Path -LiteralPath $appExe)) 'the program files are removed'
    Assert-That (-not (Test-Path -LiteralPath $uninstallKey)) 'the uninstall entry is removed'
    Assert-That (-not (Get-ItemProperty -LiteralPath $runKey -Name 'MagneticBorders' -ErrorAction SilentlyContinue)) 'the startup entry is removed'
    Assert-That (Test-Path -LiteralPath $settingsFile) 'settings are kept by a silent uninstall'

    # 4. Uninstall with /PURGEDATA.
    Invoke-Setup
    Invoke-Uninstall @('/PURGEDATA')
    Assert-That (-not (Test-Path -LiteralPath $dataDir)) '/PURGEDATA removes the settings folder'

    # 5. The default folder is the settings folder.
    New-Item -ItemType Directory -Force -Path (Join-Path $dataDir 'logs') | Out-Null
    [IO.File]::WriteAllText($settingsFile, '{"schema":1}', [Text.UTF8Encoding]::new($false))
    Invoke-Setup -DefaultFolder
    Assert-That (Test-Path -LiteralPath (Join-Path $dataDir 'MagneticBorders.exe')) 'the default folder is %LOCALAPPDATA%\MagneticBorders'
    Invoke-Uninstall -Folder $dataDir
    Assert-That (-not (Test-Path -LiteralPath (Join-Path $dataDir 'MagneticBorders.exe'))) 'the program is removed from the default folder'
    Assert-That ((Test-Path -LiteralPath $settingsFile) -and (Test-Path -LiteralPath (Join-Path $dataDir 'logs'))) 'settings and logs stay in the default folder'

    Write-Host 'Installer test passed.' -ForegroundColor Green
}
catch {
    Show-Log
    throw
}
finally {
    foreach ($p in @(Get-Process -Name 'MagneticBorders', 'MagneticBorders.Settings' -ErrorAction SilentlyContinue)) {
        if ($p.Path -and $p.Path.StartsWith($root, [StringComparison]::OrdinalIgnoreCase)) { $p.Kill() }
    }
    if (Test-Path -LiteralPath $uninstallKey) {
        $unins = Join-Path (Get-ItemProperty -LiteralPath $uninstallKey).InstallLocation 'unins000.exe'
        if (Test-Path -LiteralPath $unins) { Start-Process -FilePath $unins -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/PURGEDATA' -Wait }
    }
    Remove-ItemProperty -LiteralPath $runKey -Name 'MagneticBorders' -ErrorAction SilentlyContinue
    Remove-Item -LiteralPath $dataDir -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item -LiteralPath $root -Recurse -Force -ErrorAction SilentlyContinue
}
