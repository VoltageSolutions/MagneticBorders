# Helper for the Magnetic Borders installer (MagneticBorders.iss). It runs under Windows PowerShell 5.1, which
# every supported Windows version has, so keep this file ASCII and free of PowerShell 7 syntax.
#
#   Stop           Asks a running engine to quit over the named pipe, closes the settings app, waits, and ends
#                  whatever is still running from an installed copy. The installer calls it before it replaces
#                  or removes files.
param(
    [Parameter(Mandatory)][ValidateSet('Stop')][string]$Action
)
$ErrorActionPreference = 'Stop'

function Stop-MagneticBorders {
    $pipe = $null
    try {
        # The engine's pipe for this user and session (PIPE-001).
        $sid = [System.Security.Principal.WindowsIdentity]::GetCurrent().User.Value
        $session = (Get-Process -Id $PID).SessionId
        $name = "MagneticBorders-$sid-$session"
        $pipe = New-Object System.IO.Pipes.NamedPipeClientStream('.', $name, [System.IO.Pipes.PipeDirection]::InOut)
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

try {
    switch ($Action) {
        'Stop' { Stop-MagneticBorders }
    }
}
catch {
    Write-Output "installer-helper: $Action failed: $($_.Exception.Message)"
}
exit 0
