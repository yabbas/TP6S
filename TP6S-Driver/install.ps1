#Requires -RunAsAdministrator
<#
.SYNOPSIS
    Installs the TP6-S Windows printer.

.DESCRIPTION
    1. Copies the TP6-S printer service to %LOCALAPPDATA%\Programs\TP6S
    2. Registers a scheduled task that starts the service (hidden) when you sign in, and starts it now
    3. Adds a Windows printer called "TP6-S" that uses Windows' built-in IPP class driver
       (no third-party driver files are installed)

    Pair the TP6-S in Settings > Bluetooth & devices first.
    Run from an elevated PowerShell:   powershell -ExecutionPolicy Bypass -File .\install.ps1

.PARAMETER PrinterName
    Name for the Windows printer. Default "TP6-S".
.PARAMETER Port
    Local TCP port for the service (127.0.0.1 only). Default 8631.
.PARAMETER TestPage
    Print a test page after installing.
#>
param(
    [string]$PrinterName = "TP6-S",
    [int]$Port = 8631,
    [switch]$TestPage
)
$ErrorActionPreference = "Stop"

$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$src = Join-Path $here "bin"
if (-not (Test-Path (Join-Path $src "tp6s.exe"))) { throw "bin\tp6s.exe not found next to install.ps1" }

$runtime = & dotnet --list-runtimes 2>$null | Select-String "Microsoft.WindowsDesktop.App (\d+)\." |
    ForEach-Object { [int]$_.Matches[0].Groups[1].Value } | Where-Object { $_ -ge 8 }
if (-not $runtime) {
    throw "The .NET Desktop Runtime 8 or newer is required: https://dotnet.microsoft.com/download/dotnet/8.0 (Desktop Runtime x64)"
}

$dest = Join-Path $env:LOCALAPPDATA "Programs\TP6S"
$exe = Join-Path $dest "tp6s.exe"
$taskName = "TP6-S printer service"

Write-Host "Stopping any running TP6-S service..."
Get-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue | Stop-ScheduledTask -ErrorAction SilentlyContinue
Get-Process tp6s -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe } | Stop-Process -Force
Start-Sleep -Milliseconds 500

Write-Host "Copying files to $dest"
New-Item -ItemType Directory -Force $dest | Out-Null
Copy-Item (Join-Path $src "*") $dest -Recurse -Force

# Settings (kept across reinstalls)
$cfgDir = Join-Path $env:LOCALAPPDATA "TP6S"
$cfgPath = Join-Path $cfgDir "config.json"
New-Item -ItemType Directory -Force $cfgDir | Out-Null
if (Test-Path $cfgPath) {
    $cfg = Get-Content $cfgPath -Raw | ConvertFrom-Json
    $cfg | Add-Member -NotePropertyName IppPort -NotePropertyValue $Port -Force
    $cfg | ConvertTo-Json | Set-Content $cfgPath -Encoding UTF8
} else {
    @{ IppPort = $Port } | ConvertTo-Json | Set-Content $cfgPath -Encoding UTF8
}

# Check the printer is paired
$paired = & $exe devices 2>$null | Out-String
if ($paired -notmatch "TP6-S") {
    Write-Warning "No paired Bluetooth device named 'TP6-S' was found. Pair it in Settings > Bluetooth & devices (it can be done later)."
}

Write-Host "Registering the sign-in task '$taskName'"
$user = "$env:USERDOMAIN\$env:USERNAME"
$action = New-ScheduledTaskAction -Execute $exe -Argument "serve" -WorkingDirectory $dest
$trigger = New-ScheduledTaskTrigger -AtLogOn -User $user
$settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit ([TimeSpan]::Zero) `
    -RestartCount 999 -RestartInterval (New-TimeSpan -Minutes 1) -MultipleInstances IgnoreNew
$principal = New-ScheduledTaskPrincipal -UserId $user -LogonType Interactive -RunLevel Limited
Register-ScheduledTask -TaskName $taskName -Action $action -Trigger $trigger -Settings $settings -Principal $principal `
    -Description "Local IPP print service for the TP6-S Bluetooth thermal printer" -Force | Out-Null
Start-ScheduledTask -TaskName $taskName

# Wait for the service
$url = "http://127.0.0.1:$Port/ipp/print"
$ok = $false
for ($i = 0; $i -lt 20 -and -not $ok; $i++) {
    Start-Sleep -Milliseconds 500
    try { Invoke-WebRequest "http://127.0.0.1:$Port/" -UseBasicParsing -TimeoutSec 2 | Out-Null; $ok = $true } catch { }
}
if (-not $ok) { throw "The TP6-S service did not start. See $cfgDir\tp6s.log" }

$existing = Get-Printer -Name $PrinterName -ErrorAction SilentlyContinue
if ($existing) {
    Write-Host "Printer '$PrinterName' already exists (driver: $($existing.DriverName)); leaving it as is."
} else {
    Write-Host "Adding printer '$PrinterName' -> $url"
    Add-Printer -Name $PrinterName -IppURL $url
}

if ($TestPage) {
    Write-Host "Printing a test page..."
    & $exe test-page | Out-Host
}

Write-Host ""
Write-Host "Done. Print to '$PrinterName' from any app." -ForegroundColor Green
Write-Host "Status page:  http://127.0.0.1:$Port/"
Write-Host "Settings:     $cfgPath"
Write-Host "Log:          $cfgDir\tp6s.log"
