<#
.SYNOPSIS
    Builds dist\TP6S-Printer-Setup-<version>.exe
.DESCRIPTION
    1. Publishes src\TP6S.csproj as a self-contained, compressed single-file win-x64 exe into installer\payload
       (no .NET install is needed on the target PC)
    2. Runs the self-test against tests\vectors
    3. Compiles installer\TP6S.iss with Inno Setup 6
#>
param([string]$Iscc)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$payload = Join-Path $PSScriptRoot 'payload'

[xml]$proj = Get-Content (Join-Path $root 'src\TP6S.csproj')
$version = ($proj.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ } | Select-Object -First 1)
if (-not $version) { $version = '1.0.0' }

if (-not $Iscc) {
    $Iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
              "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
              "$env:ProgramFiles\Inno Setup 6\ISCC.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
}
if (-not $Iscc) { throw 'Inno Setup 6 not found (winget install JRSoftware.InnoSetup), or pass -Iscc <path to ISCC.exe>' }

Write-Host "Publishing tp6s $version (self-contained win-x64)..."
if (Test-Path $payload) { Remove-Item -LiteralPath $payload -Recurse -Force }
# nuget.org is named explicitly: the runtime packs for a self-contained build come from there
dotnet publish (Join-Path $root 'src\TP6S.csproj') -c Release -r win-x64 --self-contained `
    --source https://api.nuget.org/v3/index.json `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true `
    -p:DebugType=none -o $payload
if ($LASTEXITCODE) { throw 'dotnet publish failed' }

Write-Host 'Self-test...'
$p = Start-Process (Join-Path $payload 'tp6s.exe') -ArgumentList 'selftest', "`"$(Join-Path $root 'tests\vectors')`"" `
    -Wait -PassThru -NoNewWindow
if ($p.ExitCode) { throw 'self-test failed' }

Write-Host 'Compiling installer...'
& $Iscc "/DAppVersion=$version" (Join-Path $PSScriptRoot 'TP6S.iss')
if ($LASTEXITCODE) { throw 'ISCC failed' }
Get-Item (Join-Path $root "dist\TP6S-Printer-Setup-$version.exe")
