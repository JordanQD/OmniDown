<#
.SYNOPSIS
    Captures a Windows Performance Recorder (WPR) ETW trace for deep UI frame-time,
    DWM presentation, XAML layout, and .NET GC analysis in Windows Performance Analyzer (WPA).
    Requires Administrator privileges.

.EXAMPLE
    pwsh -NoProfile -File .\benchmarks\Capture-WprTrace.ps1 -DurationSeconds 20 -OutputPath .\benchmarks\results\ui-trace.etl
#>
[CmdletBinding()]
param(
    [ValidateRange(5, 300)]
    [int]$DurationSeconds = 20,

    [string]$OutputPath = ""
)

$ErrorActionPreference = "Stop"

$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$principal = New-Object Security.Principal.WindowsPrincipal($identity)
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw "WPR ETW capture requires an elevated (Administrator) PowerShell session."
}

if ([string]::IsNullOrWhiteSpace($OutputPath)) {
    $ts = Get-Date -Format "yyyyMMdd-HHmmss"
    $OutputPath = Join-Path $PSScriptRoot "results\wpr-$ts.etl"
}
$outDir = Split-Path -Parent $OutputPath
if ($outDir) { New-Item -ItemType Directory -Force -Path $outDir | Out-Null }

Write-Host "Starting WPR capture (GeneralProfile + DotNET + GPU/DWM) for ${DurationSeconds}s..." -ForegroundColor Cyan
& wpr.exe -start GeneralProfile -start DotNET -start GPU -filemode
if ($LASTEXITCODE -ne 0) {
    throw "wpr.exe -start failed with exit code $LASTEXITCODE"
}

try {
    Start-Sleep -Seconds $DurationSeconds
} finally {
    Write-Host "Stopping WPR and saving trace to $OutputPath..." -ForegroundColor Yellow
    & wpr.exe -stop $OutputPath "OmniDown UI & Memory Benchmark Trace"
}

if (Test-Path -LiteralPath $OutputPath) {
    $lenMB = [Math]::Round((Get-Item $OutputPath).Length / 1MB, 2)
    Write-Host "Trace saved: $OutputPath ($lenMB MB). Open with wpa.exe to inspect DWM/UI frame cadence and GC pauses." -ForegroundColor Green
}
