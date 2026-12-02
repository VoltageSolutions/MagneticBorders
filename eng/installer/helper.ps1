# Helper for the Magnetic Borders installer (MagneticBorders.iss). It runs under Windows PowerShell 5.1, which
# every supported Windows version has, so keep this file ASCII and free of PowerShell 7 syntax.
#
#   Stop           Asks a running engine to quit over the named pipe, closes the settings app, waits, and ends
#                  whatever is still running from an installed copy. The installer calls it before it replaces
#                  or removes files.
#   EnableStartup  Sets start_at_login to true in %LOCALAPPDATA%\MagneticBorders\settings.json. The running engine
#                  owns the Run key and writes it from this setting (docs/spec/contract.md, CFG-034), so the
#                  installer sets the setting and never the key. Other keys are kept, and an unreadable file is
#                  left alone.
param(
    [Parameter(Mandatory)][ValidateSet('Stop', 'EnableStartup')][string]$Action
)
$ErrorActionPreference = 'Stop'

function Stop-MagneticBorders {
    $pipe = $null
    try {
        $pipe = New-Object System.IO.Pipes.NamedPipeClientStream('.', 'MagneticBorders', [System.IO.Pipes.PipeDirection]::InOut)
        $pipe.Connect(1500)
        $utf8 = New-Object System.Text.UTF8Encoding($false)
        $writer = New-Object System.IO.StreamWriter($pipe, $utf8)
        $writer.AutoFlush = $true
        $writer.WriteLine('{"cmd":"quit"}')
        $reader = New-Object System.IO.StreamReader($pipe, $utf8)
        [void]$reader.ReadLineAsync().Wait(2000)
    }
    catch {
        # No engine is listening, or it already left.
    }
    finally {
        if ($pipe) { $pipe.Dispose() }
    }

    # The settings app exits when its last window closes.
    foreach ($p in @(Get-Process -Name 'MagneticBorders.Settings' -ErrorAction SilentlyContinue)) {
        [void]$p.CloseMainWindow()
    }

    $names = 'MagneticBorders', 'MagneticBorders.Cpp', 'magnetic-borders-rs', 'MagneticBorders.Settings'
    $deadline = (Get-Date).AddSeconds(8)
    while ((Get-Date) -lt $deadline -and @(Get-Process -Name $names -ErrorAction SilentlyContinue).Count -gt 0) {
        Start-Sleep -Milliseconds 200
    }

    # Anything left from an installed copy would keep its files locked.
    foreach ($p in @(Get-Process -Name 'MagneticBorders', 'MagneticBorders.Settings' -ErrorAction SilentlyContinue)) {
        try { $p.Kill(); [void]$p.WaitForExit(3000) } catch { }
    }
}

function Enable-Startup {
    $dir = Join-Path $env:LOCALAPPDATA 'MagneticBorders'
    $path = Join-Path $dir 'settings.json'
    New-Item -ItemType Directory -Force -Path $dir | Out-Null

    if (Test-Path -LiteralPath $path) {
        try { $settings = [IO.File]::ReadAllText($path) | ConvertFrom-Json } catch { return }
        if ($settings -isnot [pscustomobject]) { return }
    }
    else {
        $settings = [pscustomobject]@{ schema = 1 }
    }

    if ($settings.PSObject.Properties['start_at_login']) {
        $settings.start_at_login = $true
    }
    else {
        Add-Member -InputObject $settings -NotePropertyName 'start_at_login' -NotePropertyValue $true
    }

    # UTF-8 without a byte order mark, and a temporary file in the same folder, then a replace (CFG-022).
    $temp = "$path.tmp"
    [IO.File]::WriteAllText($temp, ($settings | ConvertTo-Json -Depth 10), (New-Object System.Text.UTF8Encoding($false)))
    Move-Item -LiteralPath $temp -Destination $path -Force
}

try {
    switch ($Action) {
        'Stop' { Stop-MagneticBorders }
        'EnableStartup' { Enable-Startup }
    }
}
catch {
    Write-Output "installer-helper: $Action failed: $($_.Exception.Message)"
}
exit 0
