<#
    Helper run (elevated) by the TP6-S installer and uninstaller. Not meant to be run by hand.

    setup.ps1 stop      -AppDir <dir>                     stop the service (before files are replaced)
    setup.ps1 register  -AppDir <dir>                     register the sign-in task for all users
    setup.ps1 printer   -Port <n> -PrinterName <name>     wait for the service, add the Windows printer
    setup.ps1 uninstall -AppDir <dir> -PrinterName <name> remove printer + task, stop the service
#>
param(
    [Parameter(Mandatory)][ValidateSet('stop', 'register', 'printer', 'uninstall')][string]$Action,
    [string]$AppDir,
    [int]$Port = 8631,
    [string]$PrinterName = 'TP6-S'
)
$ErrorActionPreference = 'Stop'
$taskName = 'TP6-S printer service'
$logFile = Join-Path $env:TEMP 'tp6s-setup.log'
function Write-Log([string]$msg) { "$(Get-Date -Format s)  [$Action] $msg" | Add-Content -LiteralPath $logFile }

# Earlier script-based installs put the program here (per user).
$legacyDir = Join-Path $env:LOCALAPPDATA 'Programs\TP6S'

function Stop-Tp6sService {
    if (Get-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue) {
        Stop-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue
    }
    $dirs = @($AppDir, $legacyDir) | Where-Object { $_ } | ForEach-Object { $_.TrimEnd('\') + '\' }
    Get-Process tp6s -ErrorAction SilentlyContinue | Where-Object {
        $p = $_.Path; $p -and ($dirs | Where-Object { $p.StartsWith($_, [StringComparison]::OrdinalIgnoreCase) })
    } | ForEach-Object { Write-Log "stopping pid $($_.Id) $($_.Path)"; $_ | Stop-Process -Force }
    Start-Sleep -Milliseconds 700
}

try {
    switch ($Action) {
        'stop' {
            Stop-Tp6sService
        }
        'register' {
            $exe = Join-Path $AppDir 'tp6s.exe'
            # (not $action: PowerShell names are case-insensitive and $Action is the validated parameter)
            $taskAction = New-ScheduledTaskAction -Execute $exe -Argument 'serve' -WorkingDirectory $AppDir
            $trigger = New-ScheduledTaskTrigger -AtLogOn
            $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries `
                -ExecutionTimeLimit ([TimeSpan]::Zero) -RestartCount 999 -RestartInterval (New-TimeSpan -Minutes 1) `
                -MultipleInstances IgnoreNew
            # BUILTIN\Users: runs in the session of whoever signs in, without elevation
            $principal = New-ScheduledTaskPrincipal -GroupId 'S-1-5-32-545' -RunLevel Limited
            Register-ScheduledTask -TaskName $taskName -Action $taskAction -Trigger $trigger -Settings $settings `
                -Principal $principal -Description 'Local IPP print service for the TP6-S Bluetooth thermal printer' `
                -Force | Out-Null
            Write-Log "registered task -> $exe"

            # Remove a previous per-user script install, now replaced by this one
            if ((Test-Path -LiteralPath (Join-Path $legacyDir 'tp6s.exe')) -and
                -not $legacyDir.TrimEnd('\').Equals($AppDir.TrimEnd('\'), [StringComparison]::OrdinalIgnoreCase)) {
                Remove-Item -LiteralPath $legacyDir -Recurse -Force -ErrorAction SilentlyContinue
                Write-Log "removed legacy install $legacyDir"
            }
        }
        'printer' {
            $ok = $false
            for ($i = 0; $i -lt 40 -and -not $ok; $i++) {
                try { Invoke-WebRequest "http://127.0.0.1:$Port/" -UseBasicParsing -TimeoutSec 2 | Out-Null; $ok = $true }
                catch { Start-Sleep -Milliseconds 500 }
            }
            if (-not $ok) { Write-Log 'service did not answer'; exit 2 }

            $existing = Get-Printer -Name $PrinterName -ErrorAction SilentlyContinue
            if ($existing) {
                Write-Log "printer '$PrinterName' exists (port $($existing.PortName)); left as is"
            } else {
                Add-Printer -Name $PrinterName -IppURL "http://127.0.0.1:$Port/ipp/print"
                Write-Log "added printer '$PrinterName'"
            }
        }
        'uninstall' {
            if (Get-Printer -Name $PrinterName -ErrorAction SilentlyContinue) {
                Get-PrintJob -PrinterName $PrinterName -ErrorAction SilentlyContinue | Remove-PrintJob -ErrorAction SilentlyContinue
                Remove-Printer -Name $PrinterName
                Write-Log "removed printer '$PrinterName'"
            }
            Stop-Tp6sService
            if (Get-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue) {
                Unregister-ScheduledTask -TaskName $taskName -Confirm:$false
                Write-Log 'removed task'
            }
        }
    }
    exit 0
} catch {
    Write-Log "ERROR: $_"
    exit 1
}
