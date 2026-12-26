#Requires -RunAsAdministrator
<#
.SYNOPSIS
    Removes the TP6-S Windows printer, its sign-in task and program files.
.PARAMETER PrinterName
    Name of the Windows printer to remove. Default "TP6-S".
.PARAMETER KeepSettings
    Keep %LOCALAPPDATA%\TP6S (config.json and the log).
#>
param(
    [string]$PrinterName = "TP6-S",
    [switch]$KeepSettings
)
$ErrorActionPreference = "Continue"
$dest = Join-Path $env:LOCALAPPDATA "Programs\TP6S"
$exe = Join-Path $dest "tp6s.exe"
$taskName = "TP6-S printer service"

if (Get-Printer -Name $PrinterName -ErrorAction SilentlyContinue) {
    Get-PrintJob -PrinterName $PrinterName -ErrorAction SilentlyContinue | Remove-PrintJob -ErrorAction SilentlyContinue
    Remove-Printer -Name $PrinterName
    Write-Host "Removed printer '$PrinterName'"
}
if (Get-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue) {
    Stop-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue
    Unregister-ScheduledTask -TaskName $taskName -Confirm:$false
    Write-Host "Removed task '$taskName'"
}
Get-Process tp6s -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe } | Stop-Process -Force
Start-Sleep -Milliseconds 500
if (Test-Path $dest) { Remove-Item $dest -Recurse -Force; Write-Host "Removed $dest" }
if (-not $KeepSettings -and (Test-Path "$env:LOCALAPPDATA\TP6S")) {
    Remove-Item "$env:LOCALAPPDATA\TP6S" -Recurse -Force; Write-Host "Removed settings and log"
}
Write-Host "TP6-S printer uninstalled."
