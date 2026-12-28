<#
.SYNOPSIS
    Automated performance & memory benchmark harness for OmniDown (WinUI 3 + aria2-next).
    Uses completely isolated data/download directories and Windows Job Object + process-tree sampling.
    Never modifies user settings, tasks, or downloads.

.EXAMPLE
    pwsh -NoProfile -File .\benchmarks\Run-OmniDownBenchmarks.ps1 -Iterations 3
    pwsh -NoProfile -File .\benchmarks\Run-OmniDownBenchmarks.ps1 -Iterations 5 -IncludeLongIdle
#>
[CmdletBinding()]
param(
    [ValidateRange(1, 10)]
    [int]$Iterations = 3,

    [string[]]$Scenarios = @(
        "cold-start",
        "foreground-idle",
        "tray-residency",
        "tray-restore",
        "download-single",
        "download-multi",
        "large-list-100",
        "large-list-1000",
        "repeat-toggle"
    ),

    [string[]]$MemoryPolicies = @("default", "no-trim", "gc-only"),

    [switch]$IncludeLongIdle,
    [int]$LongIdleMinutes = 30,

    [int]$ForegroundWarmupSeconds = 30,
    [int]$ForegroundSampleSeconds = 60,
    [int]$DownloadPayloadMB = 64,

    [string]$AppExePath = "",
    [string]$EngineExePath = "",
    [string]$OutputRoot = ""
)

$ErrorActionPreference = "Stop"
$scriptDir = $PSScriptRoot
$repoRoot = Split-Path -Parent $scriptDir

. (Join-Path $scriptDir "ProcessTreeSampler.ps1")

# ── Local HTTP fixed-payload test server (zero disk overhead) ──
if (-not ('OmniDown.Bench.LocalTestHttpServer' -as [type])) {
    $httpServerCode = @'
#nullable enable
using System;
using System.Net;
using System.Threading;
using System.Threading.Tasks;

namespace OmniDown.Bench
{
    public sealed class LocalTestHttpServer : IDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly long _payloadBytes;
        private readonly CancellationTokenSource _cts = new();
        private readonly byte[] _chunk = new byte[256 * 1024];

        public LocalTestHttpServer(int port, long payloadBytes)
        {
            _payloadBytes = payloadBytes;
            for (int i = 0; i < _chunk.Length; i++) _chunk[i] = (byte)(i & 0xFF);
            _listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        }

        public void Start()
        {
            _listener.Start();
            _ = Task.Run(AcceptLoopAsync);
        }

        private async Task AcceptLoopAsync()
        {
            while (!_cts.IsCancellationRequested && _listener.IsListening)
            {
                HttpListenerContext ctx;
                try { ctx = await _listener.GetContextAsync().WaitAsync(_cts.Token); }
                catch { break; }
                _ = Task.Run(() => ServeAsync(ctx));
            }
        }

        private async Task ServeAsync(HttpListenerContext ctx)
        {
            try
            {
                var req = ctx.Request;
                var resp = ctx.Response;
                long start = 0;
                long end = _payloadBytes - 1;
                string? range = req.Headers["Range"];
                if (!string.IsNullOrWhiteSpace(range) && range.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
                {
                    string[] parts = range.Substring(6).Split('-');
                    if (long.TryParse(parts[0], out long s)) start = Math.Clamp(s, 0, _payloadBytes - 1);
                    if (parts.Length > 1 && long.TryParse(parts[1], out long e)) end = Math.Clamp(e, start, _payloadBytes - 1);
                    resp.StatusCode = 206;
                    resp.Headers["Content-Range"] = $"bytes {start}-{end}/{_payloadBytes}";
                }
                else
                {
                    resp.StatusCode = 200;
                }

                long length = (end - start) + 1;
                resp.Headers["Accept-Ranges"] = "bytes";
                resp.ContentType = "application/octet-stream";
                resp.ContentLength64 = length;

                if (string.Equals(req.HttpMethod, "HEAD", StringComparison.OrdinalIgnoreCase))
                {
                    resp.Close();
                    return;
                }

                long remaining = length;
                while (remaining > 0 && !_cts.IsCancellationRequested)
                {
                    int toWrite = (int)Math.Min(remaining, _chunk.Length);
                    await resp.OutputStream.WriteAsync(_chunk, 0, toWrite, _cts.Token);
                    remaining -= toWrite;
                }
                resp.Close();
            }
            catch
            {
                try { ctx.Response.Abort(); } catch { }
            }
        }

        public void Dispose()
        {
            try { _cts.Cancel(); _listener.Stop(); _listener.Close(); } catch { }
            _cts.Dispose();
        }
    }
}
'@
    Add-Type -TypeDefinition $httpServerCode -Language CSharp
}

function Resolve-AppExe {
    param([string]$Requested)
    if ($Requested -and (Test-Path -LiteralPath $Requested)) {
        return (Resolve-Path -LiteralPath $Requested).Path
    }
    $candidate = Join-Path $repoRoot "OmniDown\bin\x64\Release\net10.0-windows10.0.19041.0\win-x64\OmniDown.exe"
    if (Test-Path -LiteralPath $candidate) { return $candidate }
    throw "Release x64 OmniDown.exe not found at $candidate. Run: dotnet build OmniDown/OmniDown.csproj -c Release -p:Platform=x64 -p:RuntimeIdentifier=win-x64"
}

function Resolve-EngineExe {
    param([string]$Requested)
    if ($Requested -and (Test-Path -LiteralPath $Requested)) {
        return (Resolve-Path -LiteralPath $Requested).Path
    }
    $candidates = @(
        (Join-Path $repoRoot "OmniDown\Engines\aria2\win-x64\aria2-next.exe")
    )
    $pkg = Get-AppxPackage -Name "4a0e4208-8be1-4e00-90d0-404bf41c73d8" -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($pkg) {
        $candidates += (Join-Path $pkg.InstallLocation "Engines\aria2\win-x64\aria2-next.exe")
        $candidates += (Join-Path $env:LOCALAPPDATA "Packages\$($pkg.PackageFamilyName)\LocalState\engines\aria2\win-x64\aria2-next.exe")
    }
    foreach ($c in $candidates) {
        if ($c -and (Test-Path -LiteralPath $c)) { return $c }
    }
    return ""
}

function Get-EnvironmentMetadata {
    param([string]$AppExe, [string]$EngineExe)
    $cpu = Get-CimInstance Win32_Processor | Select-Object -First 1
    $os = Get-CimInstance Win32_OperatingSystem
    $cs = Get-CimInstance Win32_ComputerSystem
    $vc = Get-CimInstance Win32_VideoController | Where-Object { $_.CurrentHorizontalResolution -gt 0 } | Select-Object -First 1
    if (-not $vc) { $vc = Get-CimInstance Win32_VideoController | Select-Object -First 1 }

    $dpi = 96
    try {
        Add-Type -AssemblyName System.Windows.Forms
        $g = [System.Drawing.Graphics]::FromHwnd([IntPtr]::Zero)
        $dpi = [int]$g.DpiX
        $g.Dispose()
    } catch { }

    return [ordered]@{
        timestampUtc         = (Get-Date).ToUniversalTime().ToString("o")
        machineName          = $env:COMPUTERNAME
        osCaption            = $os.Caption
        osVersion            = $os.Version
        osBuild              = $os.BuildNumber
        osArchitecture       = $os.OSArchitecture
        cpuName              = $cpu.Name.Trim()
        physicalCores        = [int]$cpu.NumberOfCores
        logicalProcessors    = [int]$cpu.NumberOfLogicalProcessors
        totalRamGB           = [Math]::Round($cs.TotalPhysicalMemory / 1GB, 2)
        displayResolution    = "$($vc.CurrentHorizontalResolution)x$($vc.CurrentVerticalResolution)"
        displayRefreshHz     = [int]$vc.CurrentRefreshRate
        displayDpi           = $dpi
        windowTargetSize     = "1280x800"
        buildConfiguration   = "Release-x64"
        appExePath           = $AppExe
        engineExePath        = $EngineExe
        iterations           = $Iterations
        memoryPolicies       = $MemoryPolicies
    }
}

function Initialize-IsolatedDataDir {
    param(
        [string]$DataDir,
        [string]$DownloadDir,
        [string]$EnginePath,
        [int]$RpcPort,
        [int]$ExtApiPort
    )
    if (Test-Path -LiteralPath $DataDir) { Remove-Item -LiteralPath $DataDir -Recurse -Force }
    if (Test-Path -LiteralPath $DownloadDir) { Remove-Item -LiteralPath $DownloadDir -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $DataDir, $DownloadDir | Out-Null

    $general = @{
        Theme = "Default"
        RestoreWindowPlacement = $true
        WindowX = 120
        WindowY = 80
        WindowWidth = 1280
        WindowHeight = 800
        SystemNotificationsEnabled = $false
        DownloadStartNotificationsEnabled = $false
        DownloadCompleteNotificationsEnabled = $false
        SilentStartOnBoot = $false
        ResumeDownloadsOnLaunch = $false
        AutoClearCompletedOnExit = $true
    }
    $closeBehavior = @{ MinimizeToTrayOnClose = $true }
    $download = @{
        DownloadDirectory = $DownloadDir
        MaxConcurrentDownloads = 5
        SplitCount = 8
        MaxConnectionPerServer = 8
        ContinueDownloads = $true
    }
    $advanced = @{
        EngineType = 1
        Aria2Path = $EnginePath
        RpcPort = $RpcPort
        RpcSecret = "omnidown-bench-secret"
        ExtensionApiPort = $ExtApiPort
        ExtensionApiSecret = "omnidown-bench-ext"
        LogLevel = "Warning"
        ProtocolMagnetEnabled = $false
        ProtocolEd2kEnabled = $false
        ProtocolThunderEnabled = $false
        ProtocolOmniDownEnabled = $false
        ClipboardDetectionEnabled = $false
    }
    $updateSettings = @{
        autoDownloadUpdates = $false
        showUpdateNotifications = $false
        lastUpdateCheckUnixSeconds = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
    }

    $general | ConvertTo-Json | Set-Content (Join-Path $DataDir "general-settings.json") -Encoding utf8
    $closeBehavior | ConvertTo-Json | Set-Content (Join-Path $DataDir "close-behavior.json") -Encoding utf8
    $download | ConvertTo-Json | Set-Content (Join-Path $DataDir "download-settings.json") -Encoding utf8
    $advanced | ConvertTo-Json | Set-Content (Join-Path $DataDir "advanced-settings.json") -Encoding utf8
    $updateSettings | ConvertTo-Json | Set-Content (Join-Path $DataDir "update-settings.json") -Encoding utf8
}

function Start-IsolatedApp {
    param(
        [string]$AppExe,
        [string]$DataDir,
        [string]$InstanceId,
        [int]$BenchPort,
        [string]$MemoryPolicy
    )

    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $AppExe
    $psi.WorkingDirectory = Split-Path -Parent $AppExe
    $psi.UseShellExecute = $false
    $psi.EnvironmentVariables["OMNIDOWN_DATA_DIR"] = $DataDir
    $psi.EnvironmentVariables["OMNIDOWN_INSTANCE_ID"] = $InstanceId
    $psi.EnvironmentVariables["OMNIDOWN_BENCHMARK_PORT"] = "$BenchPort"
    $psi.EnvironmentVariables["OMNIDOWN_BENCHMARK_MEMORY_POLICY"] = $MemoryPolicy

    $hJob = [OmniDown.Bench.NativeSampler]::CreateTrackingJob()
    $proc = [System.Diagnostics.Process]::Start($psi)
    if ($null -eq $proc) {
        [OmniDown.Bench.NativeSampler]::CloseTrackingJob($hJob, $false)
        throw "Failed to start $AppExe"
    }
    [void][OmniDown.Bench.NativeSampler]::AssignToJob($hJob, $proc.Id)

    # Wait for /bench/health ready
    $deadline = (Get-Date).AddSeconds(30)
    $health = $null
    while ((Get-Date) -lt $deadline) {
        if ($proc.HasExited) {
            [OmniDown.Bench.NativeSampler]::CloseTrackingJob($hJob, $true)
            throw "OmniDown exited prematurely during startup (exit code $($proc.ExitCode))."
        }
        try {
            $h = Invoke-RestMethod -Uri "http://127.0.0.1:$BenchPort/bench/health" -TimeoutSec 2
            if ($h -and $h.ready) {
                $health = $h
                break
            }
        } catch { }
        Start-Sleep -Milliseconds 100
    }

    if ($null -eq $health) {
        try { $proc.Kill() } catch { }
        [OmniDown.Bench.NativeSampler]::CloseTrackingJob($hJob, $true)
        throw "Timed out waiting for OmniDown benchmark endpoint on port $BenchPort."
    }

    return [PSCustomObject]@{
        Process    = $proc
        JobHandle  = $hJob
        BenchPort  = $BenchPort
        Health     = $health
    }
}

function Stop-IsolatedApp {
    param($Handle)
    if ($null -eq $Handle) { return }
    try {
        Invoke-RestMethod -Uri "http://127.0.0.1:$($Handle.BenchPort)/bench/exit" -Method Post -TimeoutSec 3 | Out-Null
    } catch { }
    try {
        if (-not $Handle.Process.WaitForExit(8000)) {
            $Handle.Process.Kill()
        }
    } catch { }
    [OmniDown.Bench.NativeSampler]::CloseTrackingJob($Handle.JobHandle, $true)
    Start-Sleep -Milliseconds 500
}

function Measure-ProcessTreePoint {
    param(
        $Handle,
        [hashtable]$PrevCpuByPid,
        [datetime]$PrevTimestamp,
        [int]$LogicalProcessors
    )

    $now = [DateTime]::UtcNow
    $health = $null
    try {
        $health = Invoke-RestMethod -Uri "http://127.0.0.1:$($Handle.BenchPort)/bench/health" -TimeoutSec 2
    } catch { }
    $enginePid = if ($health -and $health.aria2Pid) { [int]$health.aria2Pid } else { 0 }

    $procs = [OmniDown.Bench.NativeSampler]::SampleProcessTree($Handle.Process.Id, $Handle.JobHandle, $enginePid)
    $elapsedSec = if ($PrevTimestamp -ne [DateTime]::MinValue) { ($now - $PrevTimestamp).TotalSeconds } else { 0.0 }

    $rows = @()
    $totPrivWs = 0.0; $totPrivBytes = 0.0; $totWs = 0.0; $totCpu = 0.0
    $totPf = 0L; $totRead = 0L; $totWrite = 0L; $totHandles = 0; $totThreads = 0

    foreach ($p in $procs) {
        $cpuPct = 0.0
        if ($elapsedSec -gt 0.05 -and $PrevCpuByPid.ContainsKey($p.Pid)) {
            $delta100Ns = $p.CpuTime100Ns - $PrevCpuByPid[$p.Pid]
            if ($delta100Ns -ge 0) {
                $cpuSec = $delta100Ns / 10000000.0
                $cpuPct = [Math]::Round(($cpuSec / ($elapsedSec * $LogicalProcessors)) * 100.0, 3)
            }
        }
        $PrevCpuByPid[$p.Pid] = $p.CpuTime100Ns

        $rows += [PSCustomObject]@{
            TimestampUtc        = $now.ToString("o")
            Role                = $p.Role
            ProcessName         = $p.Name
            Pid                 = $p.Pid
            PrivateWorkingSetMB = $p.PrivateWorkingSetMB
            PrivateBytesMB      = $p.PrivateBytesMB
            WorkingSetMB        = $p.WorkingSetMB
            CpuPercent          = $cpuPct
            PageFaultCount      = $p.PageFaultCount
            ReadBytes           = $p.ReadBytes
            WriteBytes          = $p.WriteBytes
            HandleCount         = $p.HandleCount
            ThreadCount         = $p.ThreadCount
        }

        $totPrivWs += $p.PrivateWorkingSetMB
        $totPrivBytes += $p.PrivateBytesMB
        $totWs += $p.WorkingSetMB
        $totCpu += $cpuPct
        $totPf += $p.PageFaultCount
        $totRead += $p.ReadBytes
        $totWrite += $p.WriteBytes
        $totHandles += $p.HandleCount
        $totThreads += $p.ThreadCount
    }

    $totalRow = [PSCustomObject]@{
        TimestampUtc        = $now.ToString("o")
        Role                = "total"
        ProcessName         = "OmniDown+Tree"
        Pid                 = 0
        PrivateWorkingSetMB = [Math]::Round($totPrivWs, 3)
        PrivateBytesMB      = [Math]::Round($totPrivBytes, 3)
        WorkingSetMB        = [Math]::Round($totWs, 3)
        CpuPercent          = [Math]::Round($totCpu, 3)
        PageFaultCount      = $totPf
        ReadBytes           = $totRead
        WriteBytes          = $totWrite
        HandleCount         = $totHandles
        ThreadCount         = $totThreads
    }

    return [PSCustomObject]@{
        Timestamp = $now
        Processes = $rows
        Total     = $totalRow
        Health    = $health
    }
}

function Get-Stats {
    param([double[]]$Values)
    if ($null -eq $Values -or $Values.Count -eq 0) {
        return [ordered]@{ count = 0; median = 0; p95 = 0; max = 0; mean = 0; min = 0 }
    }
    $sorted = $Values | Sort-Object
    $n = $sorted.Count
    $median = if ($n % 2 -eq 1) { $sorted[[int][Math]::Floor($n / 2)] } else { ($sorted[$n / 2 - 1] + $sorted[$n / 2]) / 2.0 }
    $p95Idx = [Math]::Min($n - 1, [int][Math]::Ceiling(0.95 * $n) - 1)
    $mean = ($sorted | Measure-Object -Average).Average
    return [ordered]@{
        count  = $n
        min    = [Math]::Round($sorted[0], 2)
        median = [Math]::Round($median, 2)
        mean   = [Math]::Round($mean, 2)
        p95    = [Math]::Round($sorted[$p95Idx], 2)
        max    = [Math]::Round($sorted[$n - 1], 2)
    }
}

# ── Setup run directory ──
$appExe = Resolve-AppExe -Requested $AppExePath
$engineExe = Resolve-EngineExe -Requested $EngineExePath
$runId = Get-Date -Format "yyyyMMdd-HHmmss"
if ([string]::IsNullOrWhiteSpace($OutputRoot)) {
    $OutputRoot = Join-Path $scriptDir "results\$runId"
}
New-Item -ItemType Directory -Force -Path $OutputRoot | Out-Null

$envMeta = Get-EnvironmentMetadata -AppExe $appExe -EngineExe $engineExe
$logicalProcs = $envMeta.logicalProcessors
$envMeta | ConvertTo-Json -Depth 5 | Set-Content (Join-Path $OutputRoot "environment.json") -Encoding utf8

Write-Host "=== OmniDown Performance Benchmark Suite ===" -ForegroundColor Cyan
Write-Host "App:    $appExe"
Write-Host "Engine: $engineExe"
Write-Host "CPU:    $($envMeta.cpuName) ($($envMeta.physicalCores)C/$logicalProcs T) | RAM: $($envMeta.totalRamGB) GB | Display: $($envMeta.displayResolution)@$($envMeta.displayRefreshHz)Hz DPI=$($envMeta.displayDpi)"
Write-Host "Output: $OutputRoot"

$allRawSamples = [System.Collections.Generic.List[object]]::new()
$events = [ordered]@{
    coldStart        = @()
    foregroundIdle   = @()
    trayResidency    = @()
    trayRestore      = @()
    downloadSingle   = @()
    downloadMulti    = @()
    largeList100     = @()
    largeList1000    = @()
    repeatToggle     = @()
    longIdle         = @()
}

$benchPort = 16895
$rpcPort = 16891
$extApiPort = 16890
$httpPort = 16898
$sandboxData = Join-Path $OutputRoot "sandbox-data"
$sandboxDownloads = Join-Path $OutputRoot "sandbox-downloads"

function Record-Sample {
    param([string]$Scenario, [string]$Policy, [int]$Iteration, [string]$Phase, [double]$ElapsedSec, $SampleResult)
    foreach ($r in ($SampleResult.Processes + @($SampleResult.Total))) {
        $allRawSamples.Add([PSCustomObject]@{
            Scenario            = $Scenario
            Policy              = $Policy
            Iteration           = $Iteration
            Phase               = $Phase
            ElapsedSec          = [Math]::Round($ElapsedSec, 2)
            TimestampUtc        = $r.TimestampUtc
            Role                = $r.Role
            ProcessName         = $r.ProcessName
            Pid                 = $r.Pid
            PrivateWorkingSetMB = $r.PrivateWorkingSetMB
            PrivateBytesMB      = $r.PrivateBytesMB
            WorkingSetMB        = $r.WorkingSetMB
            CpuPercent          = $r.CpuPercent
            PageFaultCount      = $r.PageFaultCount
            ReadBytes           = $r.ReadBytes
            WriteBytes          = $r.WriteBytes
            HandleCount         = $r.HandleCount
            ThreadCount         = $r.ThreadCount
        })
    }
}

# ── Scenario 1: Cold Start ──
if ($Scenarios -contains "cold-start") {
    Write-Host "`n[Scenario] cold-start ($Iterations iterations)" -ForegroundColor Yellow
    for ($i = 1; $i -le $Iterations; $i++) {
        Initialize-IsolatedDataDir -DataDir $sandboxData -DownloadDir $sandboxDownloads -EnginePath $engineExe -RpcPort $rpcPort -ExtApiPort $extApiPort
        $h = Start-IsolatedApp -AppExe $appExe -DataDir $sandboxData -InstanceId "bench-cs-$i" -BenchPort $benchPort -MemoryPolicy "default"
        try {
            Start-Sleep -Seconds 2
            $cpuMap = @{}
            $snap = Measure-ProcessTreePoint -Handle $h -PrevCpuByPid $cpuMap -PrevTimestamp ([DateTime]::MinValue) -LogicalProcessors $logicalProcs
            Record-Sample -Scenario "cold-start" -Policy "default" -Iteration $i -Phase "ready" -ElapsedSec 0 -SampleResult $snap
            $uiRow = $snap.Processes | Where-Object { $_.Role -eq "ui" } | Select-Object -First 1
            $engRow = $snap.Processes | Where-Object { $_.Role -eq "engine" } | Select-Object -First 1
            $events.coldStart += [ordered]@{
                iteration         = $i
                startupReadyMs    = $h.Health.startupReadyMs
                totalPrivWsMB     = $snap.Total.PrivateWorkingSetMB
                totalPrivBytesMB  = $snap.Total.PrivateBytesMB
                uiPrivWsMB        = if ($uiRow) { $uiRow.PrivateWorkingSetMB } else { 0 }
                enginePrivWsMB    = if ($engRow) { $engRow.PrivateWorkingSetMB } else { 0 }
                totalThreads      = $snap.Total.ThreadCount
                totalHandles      = $snap.Total.HandleCount
            }
            Write-Host ("  iter {0}: startup={1}ms | Total PrivWS={2}MB (UI={3}MB, Engine={4}MB) | Commit={5}MB" -f $i, $h.Health.startupReadyMs, $snap.Total.PrivateWorkingSetMB, ($uiRow.PrivateWorkingSetMB), ($engRow.PrivateWorkingSetMB), $snap.Total.PrivateBytesMB)
        } finally {
            Stop-IsolatedApp -Handle $h
        }
    }
}

# ── Scenario 2: Foreground Idle (30s warmup + 60s sampling) ──
if ($Scenarios -contains "foreground-idle") {
    Write-Host "`n[Scenario] foreground-idle ($Iterations iterations: ${ForegroundWarmupSeconds}s warmup + ${ForegroundSampleSeconds}s sample)" -ForegroundColor Yellow
    for ($i = 1; $i -le $Iterations; $i++) {
        Initialize-IsolatedDataDir -DataDir $sandboxData -DownloadDir $sandboxDownloads -EnginePath $engineExe -RpcPort $rpcPort -ExtApiPort $extApiPort
        $h = Start-IsolatedApp -AppExe $appExe -DataDir $sandboxData -InstanceId "bench-fg-$i" -BenchPort $benchPort -MemoryPolicy "default"
        try {
            Start-Sleep -Seconds $ForegroundWarmupSeconds
            $cpuMap = @{}
            $prevTs = [DateTime]::MinValue
            $t0 = [DateTime]::UtcNow
            $privWsSamples = @(); $privBytesSamples = @(); $cpuSamples = @(); $uiWsSamples = @(); $engWsSamples = @()

            $init = Measure-ProcessTreePoint -Handle $h -PrevCpuByPid $cpuMap -PrevTimestamp $prevTs -LogicalProcessors $logicalProcs
            $prevTs = $init.Timestamp
            $steps = [Math]::Max(1, [int]($ForegroundSampleSeconds / 2))
            for ($s = 1; $s -le $steps; $s++) {
                Start-Sleep -Seconds 2
                $snap = Measure-ProcessTreePoint -Handle $h -PrevCpuByPid $cpuMap -PrevTimestamp $prevTs -LogicalProcessors $logicalProcs
                $prevTs = $snap.Timestamp
                $elapsed = ($snap.Timestamp - $t0).TotalSeconds
                Record-Sample -Scenario "foreground-idle" -Policy "default" -Iteration $i -Phase "sample" -ElapsedSec $elapsed -SampleResult $snap
                $privWsSamples += $snap.Total.PrivateWorkingSetMB
                $privBytesSamples += $snap.Total.PrivateBytesMB
                $cpuSamples += $snap.Total.CpuPercent
                $ui = $snap.Processes | Where-Object { $_.Role -eq "ui" } | Select-Object -First 1
                $eng = $snap.Processes | Where-Object { $_.Role -eq "engine" } | Select-Object -First 1
                if ($ui) { $uiWsSamples += $ui.PrivateWorkingSetMB }
                if ($eng) { $engWsSamples += $eng.PrivateWorkingSetMB }
            }
            $iterStats = [ordered]@{
                iteration     = $i
                totalPrivWs   = Get-Stats $privWsSamples
                totalCommit   = Get-Stats $privBytesSamples
                totalCpuPct   = Get-Stats $cpuSamples
                uiPrivWs      = Get-Stats $uiWsSamples
                enginePrivWs  = Get-Stats $engWsSamples
            }
            $events.foregroundIdle += $iterStats
            Write-Host ("  iter {0}: Total PrivWS med={1}MB | Commit med={2}MB | CPU med={3}% (UI={4}MB, Engine={5}MB)" -f $i, $iterStats.totalPrivWs.median, $iterStats.totalCommit.median, $iterStats.totalCpuPct.median, $iterStats.uiPrivWs.median, $iterStats.enginePrivWs.median)
        } finally {
            Stop-IsolatedApp -Handle $h
        }
    }
}

# ── Scenarios 3 & 4: Tray Residency (0, 3, 10, 30, 60s) & Tray Restore across Policies A/B/C ──
if (($Scenarios -contains "tray-residency") -or ($Scenarios -contains "tray-restore")) {
    Write-Host "`n[Scenario] tray-residency & tray-restore (Policies: $($MemoryPolicies -join ', '), $Iterations iterations each)" -ForegroundColor Yellow
    $checkpoints = @(0, 3, 10, 30, 60)
    foreach ($policy in $MemoryPolicies) {
        Write-Host "  -- Policy: $policy --" -ForegroundColor Cyan
        for ($i = 1; $i -le $Iterations; $i++) {
            Initialize-IsolatedDataDir -DataDir $sandboxData -DownloadDir $sandboxDownloads -EnginePath $engineExe -RpcPort $rpcPort -ExtApiPort $extApiPort
            $h = Start-IsolatedApp -AppExe $appExe -DataDir $sandboxData -InstanceId "bench-tray-$policy-$i" -BenchPort $benchPort -MemoryPolicy $policy
            try {
                Start-Sleep -Seconds 5
                $cpuMap = @{}
                $preHide = Measure-ProcessTreePoint -Handle $h -PrevCpuByPid $cpuMap -PrevTimestamp ([DateTime]::MinValue) -LogicalProcessors $logicalProcs
                $prevTs = $preHide.Timestamp
                Record-Sample -Scenario "tray-residency" -Policy $policy -Iteration $i -Phase "pre-hide" -ElapsedSec -1 -SampleResult $preHide

                Invoke-RestMethod -Uri "http://127.0.0.1:$benchPort/bench/hide" -Method Post | Out-Null
                $hideStart = [DateTime]::UtcNow

                $cpData = [ordered]@{}
                $lastSec = 0
                foreach ($sec in $checkpoints) {
                    $wait = $sec - $lastSec
                    if ($wait -gt 0) { Start-Sleep -Seconds $wait }
                    $lastSec = $sec
                    $snap = Measure-ProcessTreePoint -Handle $h -PrevCpuByPid $cpuMap -PrevTimestamp $prevTs -LogicalProcessors $logicalProcs
                    $prevTs = $snap.Timestamp
                    Record-Sample -Scenario "tray-residency" -Policy $policy -Iteration $i -Phase "t+${sec}s" -ElapsedSec $sec -SampleResult $snap
                    $ui = $snap.Processes | Where-Object { $_.Role -eq "ui" } | Select-Object -First 1
                    $eng = $snap.Processes | Where-Object { $_.Role -eq "engine" } | Select-Object -First 1
                    $cpData["t${sec}s"] = [ordered]@{
                        totalPrivWsMB    = $snap.Total.PrivateWorkingSetMB
                        totalCommitMB    = $snap.Total.PrivateBytesMB
                        totalWsMB        = $snap.Total.WorkingSetMB
                        uiPrivWsMB       = if ($ui) { $ui.PrivateWorkingSetMB } else { 0 }
                        uiCommitMB       = if ($ui) { $ui.PrivateBytesMB } else { 0 }
                        enginePrivWsMB   = if ($eng) { $eng.PrivateWorkingSetMB } else { 0 }
                        totalCpuPct      = $snap.Total.CpuPercent
                        uiPageFaults     = if ($ui) { $ui.PageFaultCount } else { 0 }
                        totalHandles     = $snap.Total.HandleCount
                        totalThreads     = $snap.Total.ThreadCount
                    }
                }
                $events.trayResidency += [ordered]@{
                    policy      = $policy
                    iteration   = $i
                    preHide     = [ordered]@{
                        totalPrivWsMB = $preHide.Total.PrivateWorkingSetMB
                        totalCommitMB = $preHide.Total.PrivateBytesMB
                    }
                    checkpoints = $cpData
                }

                # Tray Restore measurement
                $preRestoreUiPf = $cpData["t60s"].uiPageFaults
                $preRestoreWs = $cpData["t60s"].totalPrivWsMB
                $restoreResp = Invoke-RestMethod -Uri "http://127.0.0.1:$benchPort/bench/show" -Method Post
                Start-Sleep -Milliseconds 500
                $postRestore = Measure-ProcessTreePoint -Handle $h -PrevCpuByPid $cpuMap -PrevTimestamp $prevTs -LogicalProcessors $logicalProcs
                Record-Sample -Scenario "tray-restore" -Policy $policy -Iteration $i -Phase "post-restore" -ElapsedSec 0.5 -SampleResult $postRestore
                $postUi = $postRestore.Processes | Where-Object { $_.Role -eq "ui" } | Select-Object -First 1
                $pfDelta = if ($postUi) { $postUi.PageFaultCount - $preRestoreUiPf } else { 0 }
                $wsRebound = [Math]::Round($postRestore.Total.PrivateWorkingSetMB - $preRestoreWs, 2)

                $events.trayRestore += [ordered]@{
                    policy           = $policy
                    iteration        = $i
                    restoreMs        = $restoreResp.restoreMs
                    preRestoreWsMB   = $preRestoreWs
                    postRestoreWsMB  = $postRestore.Total.PrivateWorkingSetMB
                    wsReboundMB      = $wsRebound
                    postCommitMB     = $postRestore.Total.PrivateBytesMB
                    uiPageFaultDelta = $pfDelta
                    postCpuPct       = $postRestore.Total.CpuPercent
                }
                Write-Host ("    iter {0}: t0={1}MB -> t3={2}MB -> t60={3}MB (Commit={4}MB) | restore={5}ms, rebound=+{6}MB, PF_delta={7}" -f $i, $cpData.t0s.totalPrivWsMB, $cpData.t3s.totalPrivWsMB, $cpData.t60s.totalPrivWsMB, $cpData.t60s.totalCommitMB, $restoreResp.restoreMs, $wsRebound, $pfDelta)
            } finally {
                Stop-IsolatedApp -Handle $h
            }
        }
    }
}

# ── Scenarios 5: Download Single & Multi (local HTTP server) ──
if (($Scenarios -contains "download-single") -or ($Scenarios -contains "download-multi")) {
    if ([string]::IsNullOrWhiteSpace($engineExe)) {
        Write-Warning "Skipping download scenarios because aria2-next.exe was not found."
    } else {
        $payloadBytes = [long]$DownloadPayloadMB * 1024L * 1024L
        $httpServer = New-Object OmniDown.Bench.LocalTestHttpServer($httpPort, $payloadBytes)
        $httpServer.Start()
        try {
            foreach ($dlScenario in @(@{ Name = "download-single"; Count = 1; Bucket = "downloadSingle" }, @{ Name = "download-multi"; Count = 4; Bucket = "downloadMulti" })) {
                if ($Scenarios -notcontains $dlScenario.Name) { continue }
                Write-Host "`n[Scenario] $($dlScenario.Name) ($($dlScenario.Count)x ${DownloadPayloadMB}MB local HTTP, $Iterations iterations)" -ForegroundColor Yellow
                for ($i = 1; $i -le $Iterations; $i++) {
                    Initialize-IsolatedDataDir -DataDir $sandboxData -DownloadDir $sandboxDownloads -EnginePath $engineExe -RpcPort $rpcPort -ExtApiPort $extApiPort
                    $h = Start-IsolatedApp -AppExe $appExe -DataDir $sandboxData -InstanceId "bench-$($dlScenario.Name)-$i" -BenchPort $benchPort -MemoryPolicy "default"
                    try {
                        Start-Sleep -Seconds 3
                        $cpuMap = @{}
                        $init = Measure-ProcessTreePoint -Handle $h -PrevCpuByPid $cpuMap -PrevTimestamp ([DateTime]::MinValue) -LogicalProcessors $logicalProcs
                        $prevTs = $init.Timestamp
                        $t0 = [DateTime]::UtcNow

                        $dlUrl = [Uri]::EscapeDataString("http://127.0.0.1:$httpPort/test-$($dlScenario.Name).bin")
                        Invoke-RestMethod -Uri "http://127.0.0.1:$benchPort/bench/download?url=$dlUrl&count=$($dlScenario.Count)" -Method Post | Out-Null

                        $totalWs = @(); $uiWs = @(); $engWs = @(); $totalCpu = @(); $uiCpu = @(); $engCpu = @()
                        $deadline = (Get-Date).AddSeconds(45)
                        while ((Get-Date) -lt $deadline) {
                            Start-Sleep -Milliseconds 500
                            $snap = Measure-ProcessTreePoint -Handle $h -PrevCpuByPid $cpuMap -PrevTimestamp $prevTs -LogicalProcessors $logicalProcs
                            $prevTs = $snap.Timestamp
                            $elapsed = ($snap.Timestamp - $t0).TotalSeconds
                            Record-Sample -Scenario $dlScenario.Name -Policy "default" -Iteration $i -Phase "downloading" -ElapsedSec $elapsed -SampleResult $snap
                            $totalWs += $snap.Total.PrivateWorkingSetMB
                            $totalCpu += $snap.Total.CpuPercent
                            $ui = $snap.Processes | Where-Object { $_.Role -eq "ui" } | Select-Object -First 1
                            $eng = $snap.Processes | Where-Object { $_.Role -eq "engine" } | Select-Object -First 1
                            if ($ui) { $uiWs += $ui.PrivateWorkingSetMB; $uiCpu += $ui.CpuPercent }
                            if ($eng) { $engWs += $eng.PrivateWorkingSetMB; $engCpu += $eng.CpuPercent }

                            $files = Get-ChildItem -LiteralPath $sandboxDownloads -File -ErrorAction SilentlyContinue | Where-Object { $_.Extension -ne ".aria2" -and $_.Length -ge $payloadBytes }
                            if ($files.Count -ge $dlScenario.Count) {
                                break
                            }
                        }
                        $durSec = [Math]::Round(([DateTime]::UtcNow - $t0).TotalSeconds, 2)
                        $res = [ordered]@{
                            iteration       = $i
                            taskCount       = $dlScenario.Count
                            durationSec     = $durSec
                            totalPrivWs     = Get-Stats $totalWs
                            uiPrivWs        = Get-Stats $uiWs
                            enginePrivWs    = Get-Stats $engWs
                            totalCpuPct     = Get-Stats $totalCpu
                            uiCpuPct        = Get-Stats $uiCpu
                            engineCpuPct    = Get-Stats $engCpu
                        }
                        $events[$dlScenario.Bucket] += $res
                        Write-Host ("  iter {0}: dur={1}s | Total PrivWS peak={2}MB (UI={3}MB, Engine={4}MB) | CPU peak={5}% (UI={6}%, Engine={7}%)" -f $i, $durSec, $res.totalPrivWs.max, $res.uiPrivWs.max, $res.enginePrivWs.max, $res.totalCpuPct.max, $res.uiCpuPct.max, $res.engineCpuPct.max)
                    } finally {
                        Stop-IsolatedApp -Handle $h
                    }
                }
            }
        } finally {
            $httpServer.Dispose()
        }
    }
}

# ── Scenario 6: Large Task List (100 & 1000 synthetic tasks + scrolling frame times) ──
foreach ($listCase in @(@{ Name = "large-list-100"; Count = 100; Bucket = "largeList100" }, @{ Name = "large-list-1000"; Count = 1000; Bucket = "largeList1000" })) {
    if ($Scenarios -notcontains $listCase.Name) { continue }
    Write-Host "`n[Scenario] $($listCase.Name) ($($listCase.Count) synthetic tasks, $Iterations iterations)" -ForegroundColor Yellow
    for ($i = 1; $i -le $Iterations; $i++) {
        Initialize-IsolatedDataDir -DataDir $sandboxData -DownloadDir $sandboxDownloads -EnginePath $engineExe -RpcPort $rpcPort -ExtApiPort $extApiPort
        $h = Start-IsolatedApp -AppExe $appExe -DataDir $sandboxData -InstanceId "bench-$($listCase.Name)-$i" -BenchPort $benchPort -MemoryPolicy "default"
        try {
            Start-Sleep -Seconds 3
            $cpuMap = @{}
            $before = Measure-ProcessTreePoint -Handle $h -PrevCpuByPid $cpuMap -PrevTimestamp ([DateTime]::MinValue) -LogicalProcessors $logicalProcs
            $prevTs = $before.Timestamp
            Record-Sample -Scenario $listCase.Name -Policy "default" -Iteration $i -Phase "before-seed" -ElapsedSec 0 -SampleResult $before

            Invoke-RestMethod -Uri "http://127.0.0.1:$benchPort/bench/seed?count=$($listCase.Count)" -Method Post | Out-Null
            Start-Sleep -Seconds 2
            $afterSeed = Measure-ProcessTreePoint -Handle $h -PrevCpuByPid $cpuMap -PrevTimestamp $prevTs -LogicalProcessors $logicalProcs
            $prevTs = $afterSeed.Timestamp
            Record-Sample -Scenario $listCase.Name -Policy "default" -Iteration $i -Phase "after-seed" -ElapsedSec 2 -SampleResult $afterSeed

            $scroll = Invoke-RestMethod -Uri "http://127.0.0.1:$benchPort/bench/scroll?steps=60" -Method Post -TimeoutSec 30
            $afterScroll = Measure-ProcessTreePoint -Handle $h -PrevCpuByPid $cpuMap -PrevTimestamp $prevTs -LogicalProcessors $logicalProcs
            $prevTs = $afterScroll.Timestamp
            Record-Sample -Scenario $listCase.Name -Policy "default" -Iteration $i -Phase "after-scroll" -ElapsedSec 5 -SampleResult $afterScroll

            # Observe 10s of background 1s refresh with N tasks visible
            $refreshCpu = @()
            for ($r = 1; $r -le 5; $r++) {
                Start-Sleep -Seconds 2
                $snap = Measure-ProcessTreePoint -Handle $h -PrevCpuByPid $cpuMap -PrevTimestamp $prevTs -LogicalProcessors $logicalProcs
                $prevTs = $snap.Timestamp
                Record-Sample -Scenario $listCase.Name -Policy "default" -Iteration $i -Phase "refresh" -ElapsedSec (5 + $r * 2) -SampleResult $snap
                $refreshCpu += $snap.Total.CpuPercent
            }

            $res = [ordered]@{
                iteration          = $i
                taskCount          = $listCase.Count
                beforePrivWsMB     = $before.Total.PrivateWorkingSetMB
                afterSeedPrivWsMB  = $afterSeed.Total.PrivateWorkingSetMB
                afterScrollPrivWsMB = $afterScroll.Total.PrivateWorkingSetMB
                afterScrollCommitMB = $afterScroll.Total.PrivateBytesMB
                memDeltaMB         = [Math]::Round($afterScroll.Total.PrivateWorkingSetMB - $before.Total.PrivateWorkingSetMB, 2)
                scrollP50FrameMs   = $scroll.p50FrameMs
                scrollP95FrameMs   = $scroll.p95FrameMs
                scrollP99FrameMs   = $scroll.p99FrameMs
                scrollMaxFrameMs   = $scroll.maxFrameMs
                framesRecorded     = $scroll.framesRecorded
                framesOver16Ms     = $scroll.framesOver16Ms
                framesOver33Ms     = $scroll.framesOver33Ms
                refreshCpuPct      = Get-Stats $refreshCpu
            }
            $events[$listCase.Bucket] += $res
            Write-Host ("  iter {0}: PrivWS {1}->{2}MB (+{3}MB) | Scroll P50={4}ms P95={5}ms Max={6}ms (>16ms={7}/{8}) | Refresh CPU med={9}%" -f $i, $res.beforePrivWsMB, $res.afterScrollPrivWsMB, $res.memDeltaMB, $res.scrollP50FrameMs, $res.scrollP95FrameMs, $res.scrollMaxFrameMs, $res.framesOver16Ms, $res.framesRecorded, $res.refreshCpuPct.median)
        } finally {
            Stop-IsolatedApp -Handle $h
        }
    }
}

# ── Scenario 7: Repeat 20x Hide/Show Toggle (Leak & Growth Detection) ──
if ($Scenarios -contains "repeat-toggle") {
    Write-Host "`n[Scenario] repeat-toggle (20 consecutive hide/show cycles per policy)" -ForegroundColor Yellow
    foreach ($policy in $MemoryPolicies) {
        Initialize-IsolatedDataDir -DataDir $sandboxData -DownloadDir $sandboxDownloads -EnginePath $engineExe -RpcPort $rpcPort -ExtApiPort $extApiPort
        $h = Start-IsolatedApp -AppExe $appExe -DataDir $sandboxData -InstanceId "bench-rep-$policy" -BenchPort $benchPort -MemoryPolicy $policy
        try {
            Start-Sleep -Seconds 4
            $cpuMap = @{}
            $base = Measure-ProcessTreePoint -Handle $h -PrevCpuByPid $cpuMap -PrevTimestamp ([DateTime]::MinValue) -LogicalProcessors $logicalProcs
            $prevTs = $base.Timestamp
            Record-Sample -Scenario "repeat-toggle" -Policy $policy -Iteration 1 -Phase "cycle-0" -ElapsedSec 0 -SampleResult $base

            $cycles = @()
            for ($c = 1; $c -le 20; $c++) {
                Invoke-RestMethod -Uri "http://127.0.0.1:$benchPort/bench/hide" -Method Post | Out-Null
                # Wait 3.2s so delayed trim (2.5s) actually fires in default & gc-only policies
                Start-Sleep -Milliseconds 3200
                $showResp = Invoke-RestMethod -Uri "http://127.0.0.1:$benchPort/bench/show" -Method Post
                Start-Sleep -Milliseconds 300
                $snap = Measure-ProcessTreePoint -Handle $h -PrevCpuByPid $cpuMap -PrevTimestamp $prevTs -LogicalProcessors $logicalProcs
                $prevTs = $snap.Timestamp
                Record-Sample -Scenario "repeat-toggle" -Policy $policy -Iteration 1 -Phase "cycle-$c" -ElapsedSec ($c * 3.5) -SampleResult $snap
                $ui = $snap.Processes | Where-Object { $_.Role -eq "ui" } | Select-Object -First 1
                $cycles += [ordered]@{
                    cycle        = $c
                    restoreMs    = $showResp.restoreMs
                    totalPrivWsMB = $snap.Total.PrivateWorkingSetMB
                    totalCommitMB = $snap.Total.PrivateBytesMB
                    uiHandles    = if ($ui) { $ui.HandleCount } else { 0 }
                    uiThreads    = if ($ui) { $ui.ThreadCount } else { 0 }
                }
            }

            $first = $cycles[0]; $last = $cycles[-1]
            $events.repeatToggle += [ordered]@{
                policy              = $policy
                baselinePrivWsMB    = $base.Total.PrivateWorkingSetMB
                cycle1PrivWsMB      = $first.totalPrivWsMB
                cycle20PrivWsMB     = $last.totalPrivWsMB
                privWsDriftMB       = [Math]::Round($last.totalPrivWsMB - $first.totalPrivWsMB, 2)
                commitDriftMB       = [Math]::Round($last.totalCommitMB - $first.totalCommitMB, 2)
                handleDrift         = $last.uiHandles - $first.uiHandles
                threadDrift         = $last.uiThreads - $first.uiThreads
                restoreMsStats      = Get-Stats ($cycles | ForEach-Object { [double]$_.restoreMs })
                cycles              = $cycles
            }
            Write-Host ("  policy={0}: PrivWS c1={1}MB -> c20={2}MB (drift={3}MB) | Commit drift={4}MB | Handles drift={5} | Threads drift={6} | Restore med={7}ms" -f $policy, $first.totalPrivWsMB, $last.totalPrivWsMB, ($last.totalPrivWsMB - $first.totalPrivWsMB), ($last.totalCommitMB - $first.totalCommitMB), ($last.uiHandles - $first.uiHandles), ($last.uiThreads - $first.uiThreads), (Get-Stats ($cycles | ForEach-Object { [double]$_.restoreMs })).median)
        } finally {
            Stop-IsolatedApp -Handle $h
        }
    }
}

# ── Scenario 8: Long Idle (30 min, optional via -IncludeLongIdle) ──
if ($IncludeLongIdle) {
    Write-Host "`n[Scenario] long-idle (${LongIdleMinutes} minutes)" -ForegroundColor Yellow
    Initialize-IsolatedDataDir -DataDir $sandboxData -DownloadDir $sandboxDownloads -EnginePath $engineExe -RpcPort $rpcPort -ExtApiPort $extApiPort
    $h = Start-IsolatedApp -AppExe $appExe -DataDir $sandboxData -InstanceId "bench-longidle" -BenchPort $benchPort -MemoryPolicy "default"
    try {
        Start-Sleep -Seconds 5
        Invoke-RestMethod -Uri "http://127.0.0.1:$benchPort/bench/hide" -Method Post | Out-Null
        $cpuMap = @{}
        $init = Measure-ProcessTreePoint -Handle $h -PrevCpuByPid $cpuMap -PrevTimestamp ([DateTime]::MinValue) -LogicalProcessors $logicalProcs
        $prevTs = $init.Timestamp
        $t0 = [DateTime]::UtcNow
        $totalSeconds = $LongIdleMinutes * 60
        for ($elapsed = 30; $elapsed -le $totalSeconds; $elapsed += 30) {
            Start-Sleep -Seconds 30
            $snap = Measure-ProcessTreePoint -Handle $h -PrevCpuByPid $cpuMap -PrevTimestamp $prevTs -LogicalProcessors $logicalProcs
            $prevTs = $snap.Timestamp
            Record-Sample -Scenario "long-idle" -Policy "default" -Iteration 1 -Phase "tray-idle" -ElapsedSec $elapsed -SampleResult $snap
            $events.longIdle += [ordered]@{
                elapsedSec    = $elapsed
                totalPrivWsMB = $snap.Total.PrivateWorkingSetMB
                totalCommitMB = $snap.Total.PrivateBytesMB
                totalCpuPct   = $snap.Total.CpuPercent
                totalHandles  = $snap.Total.HandleCount
                totalThreads  = $snap.Total.ThreadCount
            }
        }
    } finally {
        Stop-IsolatedApp -Handle $h
    }
}

# Cleanup temporary download payloads (keep only benchmark CSV/JSON/SVG artifacts)
if (Test-Path -LiteralPath $sandboxDownloads) { Remove-Item -LiteralPath $sandboxDownloads -Recurse -Force -ErrorAction SilentlyContinue }
if (Test-Path -LiteralPath $sandboxData) { Remove-Item -LiteralPath $sandboxData -Recurse -Force -ErrorAction SilentlyContinue }

# ── Export Raw CSV & Events JSON ──
$rawCsvPath = Join-Path $OutputRoot "raw-samples.csv"
$allRawSamples | Export-Csv -LiteralPath $rawCsvPath -Encoding utf8

$eventsJsonPath = Join-Path $OutputRoot "events.json"
$events | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath $eventsJsonPath -Encoding utf8

# ── Build Automated Summary JSON ──
$summary = [ordered]@{
    environment = $envMeta
    coldStart = if ($events.coldStart.Count -gt 0) {
        [ordered]@{
            startupReadyMs   = Get-Stats ($events.coldStart | ForEach-Object { [double]$_.startupReadyMs })
            totalPrivWsMB    = Get-Stats ($events.coldStart | ForEach-Object { [double]$_.totalPrivWsMB })
            totalPrivBytesMB = Get-Stats ($events.coldStart | ForEach-Object { [double]$_.totalPrivBytesMB })
            uiPrivWsMB       = Get-Stats ($events.coldStart | ForEach-Object { [double]$_.uiPrivWsMB })
            enginePrivWsMB   = Get-Stats ($events.coldStart | ForEach-Object { [double]$_.enginePrivWsMB })
        }
    } else { $null }
    foregroundIdle = if ($events.foregroundIdle.Count -gt 0) {
        [ordered]@{
            totalPrivWsMB = Get-Stats ($events.foregroundIdle | ForEach-Object { [double]$_.totalPrivWs.median })
            totalCommitMB = Get-Stats ($events.foregroundIdle | ForEach-Object { [double]$_.totalCommit.median })
            totalCpuPct   = Get-Stats ($events.foregroundIdle | ForEach-Object { [double]$_.totalCpuPct.median })
            uiPrivWsMB    = Get-Stats ($events.foregroundIdle | ForEach-Object { [double]$_.uiPrivWs.median })
            enginePrivWsMB = Get-Stats ($events.foregroundIdle | ForEach-Object { [double]$_.enginePrivWs.median })
        }
    } else { $null }
    trayPolicies = [ordered]@{}
    downloadSingle = if ($events.downloadSingle.Count -gt 0) {
        [ordered]@{
            durationSec    = Get-Stats ($events.downloadSingle | ForEach-Object { [double]$_.durationSec })
            totalPrivWsPeakMB = Get-Stats ($events.downloadSingle | ForEach-Object { [double]$_.totalPrivWs.max })
            uiPrivWsPeakMB    = Get-Stats ($events.downloadSingle | ForEach-Object { [double]$_.uiPrivWs.max })
            enginePrivWsPeakMB = Get-Stats ($events.downloadSingle | ForEach-Object { [double]$_.enginePrivWs.max })
            totalCpuPeakPct   = Get-Stats ($events.downloadSingle | ForEach-Object { [double]$_.totalCpuPct.max })
            uiCpuPeakPct      = Get-Stats ($events.downloadSingle | ForEach-Object { [double]$_.uiCpuPct.max })
            engineCpuPeakPct  = Get-Stats ($events.downloadSingle | ForEach-Object { [double]$_.engineCpuPct.max })
        }
    } else { $null }
    downloadMulti = if ($events.downloadMulti.Count -gt 0) {
        [ordered]@{
            durationSec    = Get-Stats ($events.downloadMulti | ForEach-Object { [double]$_.durationSec })
            totalPrivWsPeakMB = Get-Stats ($events.downloadMulti | ForEach-Object { [double]$_.totalPrivWs.max })
            uiPrivWsPeakMB    = Get-Stats ($events.downloadMulti | ForEach-Object { [double]$_.uiPrivWs.max })
            enginePrivWsPeakMB = Get-Stats ($events.downloadMulti | ForEach-Object { [double]$_.enginePrivWs.max })
            totalCpuPeakPct   = Get-Stats ($events.downloadMulti | ForEach-Object { [double]$_.totalCpuPct.max })
            uiCpuPeakPct      = Get-Stats ($events.downloadMulti | ForEach-Object { [double]$_.uiCpuPct.max })
            engineCpuPeakPct  = Get-Stats ($events.downloadMulti | ForEach-Object { [double]$_.engineCpuPct.max })
        }
    } else { $null }
    largeList100 = if ($events.largeList100.Count -gt 0) {
        [ordered]@{
            afterScrollPrivWsMB = Get-Stats ($events.largeList100 | ForEach-Object { [double]$_.afterScrollPrivWsMB })
            afterScrollCommitMB = Get-Stats ($events.largeList100 | ForEach-Object { [double]$_.afterScrollCommitMB })
            memDeltaMB          = Get-Stats ($events.largeList100 | ForEach-Object { [double]$_.memDeltaMB })
            scrollP50FrameMs    = Get-Stats ($events.largeList100 | ForEach-Object { [double]$_.scrollP50FrameMs })
            scrollP95FrameMs    = Get-Stats ($events.largeList100 | ForEach-Object { [double]$_.scrollP95FrameMs })
            scrollMaxFrameMs    = Get-Stats ($events.largeList100 | ForEach-Object { [double]$_.scrollMaxFrameMs })
            refreshCpuPct       = Get-Stats ($events.largeList100 | ForEach-Object { [double]$_.refreshCpuPct.median })
        }
    } else { $null }
    largeList1000 = if ($events.largeList1000.Count -gt 0) {
        [ordered]@{
            afterScrollPrivWsMB = Get-Stats ($events.largeList1000 | ForEach-Object { [double]$_.afterScrollPrivWsMB })
            afterScrollCommitMB = Get-Stats ($events.largeList1000 | ForEach-Object { [double]$_.afterScrollCommitMB })
            memDeltaMB          = Get-Stats ($events.largeList1000 | ForEach-Object { [double]$_.memDeltaMB })
            scrollP50FrameMs    = Get-Stats ($events.largeList1000 | ForEach-Object { [double]$_.scrollP50FrameMs })
            scrollP95FrameMs    = Get-Stats ($events.largeList1000 | ForEach-Object { [double]$_.scrollP95FrameMs })
            scrollMaxFrameMs    = Get-Stats ($events.largeList1000 | ForEach-Object { [double]$_.scrollMaxFrameMs })
            refreshCpuPct       = Get-Stats ($events.largeList1000 | ForEach-Object { [double]$_.refreshCpuPct.median })
        }
    } else { $null }
    repeatToggle = $events.repeatToggle
    longIdleExecuted = [bool]$IncludeLongIdle
}

foreach ($policy in $MemoryPolicies) {
    $resItems = $events.trayResidency | Where-Object { $_.policy -eq $policy }
    $rstItems = $events.trayRestore | Where-Object { $_.policy -eq $policy }
    if ($resItems.Count -gt 0 -or $rstItems.Count -gt 0) {
        $cpSummary = [ordered]@{}
        foreach ($sec in @(0, 3, 10, 30, 60)) {
            $k = "t${sec}s"
            $cpSummary[$k] = [ordered]@{
                totalPrivWsMB = Get-Stats ($resItems | ForEach-Object { [double]$_.checkpoints[$k].totalPrivWsMB })
                totalCommitMB = Get-Stats ($resItems | ForEach-Object { [double]$_.checkpoints[$k].totalCommitMB })
                uiPrivWsMB    = Get-Stats ($resItems | ForEach-Object { [double]$_.checkpoints[$k].uiPrivWsMB })
                enginePrivWsMB = Get-Stats ($resItems | ForEach-Object { [double]$_.checkpoints[$k].enginePrivWsMB })
            }
        }
        $summary.trayPolicies[$policy] = [ordered]@{
            checkpoints = $cpSummary
            restore = [ordered]@{
                restoreMs        = Get-Stats ($rstItems | ForEach-Object { [double]$_.restoreMs })
                wsReboundMB      = Get-Stats ($rstItems | ForEach-Object { [double]$_.wsReboundMB })
                uiPageFaultDelta = Get-Stats ($rstItems | ForEach-Object { [double]$_.uiPageFaultDelta })
            }
        }
    }
}

$summaryJsonPath = Join-Path $OutputRoot "summary.json"
$summary | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath $summaryJsonPath -Encoding utf8

Write-Host "`nBenchmark complete!" -ForegroundColor Green
Write-Host "  Raw CSV:      $rawCsvPath"
Write-Host "  Events JSON:  $eventsJsonPath"
Write-Host "  Summary JSON: $summaryJsonPath"

$chartScript = Join-Path $scriptDir "Generate-BenchmarkCharts.ps1"
if (Test-Path -LiteralPath $chartScript) {
    & $chartScript -ResultsDir $OutputRoot
}
