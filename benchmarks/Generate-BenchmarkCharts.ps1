<#
.SYNOPSIS
    Generates clean SVG charts and a Markdown summary from a completed OmniDown benchmark run.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$ResultsDir
)

$ErrorActionPreference = "Stop"
$summaryPath = Join-Path $ResultsDir "summary.json"
$eventsPath = Join-Path $ResultsDir "events.json"
if (-not (Test-Path -LiteralPath $summaryPath)) {
    throw "summary.json not found in $ResultsDir"
}

$summary = Get-Content -Raw -LiteralPath $summaryPath | ConvertFrom-Json
$events = Get-Content -Raw -LiteralPath $eventsPath | ConvertFrom-Json

function Write-SvgFile {
    param([string]$Path, [string]$Content)
    Set-Content -LiteralPath $Path -Value $Content -Encoding utf8
}

# ── Chart 1: Memory Policy Comparison in Tray (0, 3, 10, 30, 60s) — PrivateWS vs PrivateCommit ──
if ($summary.trayPolicies) {
    $policies = @("default", "gc-only", "no-trim") | Where-Object { $summary.trayPolicies.PSObject.Properties.Name -contains $_ }
    $colors = @{ "default" = "#0078D4"; "gc-only" = "#107C10"; "no-trim" = "#D83B01" }
    $labels = @{ "default" = "Policy A: Default (GC+LOH+Trim)"; "gc-only" = "Policy C: GC+LOH Only (No Trim)"; "no-trim" = "Policy B: Normal GC Only" }
    $xs = @(0, 3, 10, 30, 60)

    $maxVal = 10.0
    foreach ($p in $policies) {
        foreach ($s in $xs) {
            $k = "t${s}s"
            $v1 = [double]$summary.trayPolicies.$p.checkpoints.$k.totalPrivWsMB.median
            $v2 = [double]$summary.trayPolicies.$p.checkpoints.$k.totalCommitMB.median
            if ($v1 -gt $maxVal) { $maxVal = $v1 }
            if ($v2 -gt $maxVal) { $maxVal = $v2 }
        }
    }
    $yMax = [Math]::Ceiling($maxVal / 20.0) * 20.0
    $w = 820; $h = 380; $padL = 65; $padR = 30; $padT = 55; $padB = 75
    $plotW = $w - $padL - $padR; $plotH = $h - $padT - $padB

    $sb = [System.Text.StringBuilder]::new()
    [void]$sb.AppendLine("<svg xmlns='http://www.w3.org/2000/svg' width='$w' height='$h' viewBox='0 0 $w $h' font-family='Segoe UI, sans-serif'>")
    [void]$sb.AppendLine("<rect width='$w' height='$h' fill='#ffffff' rx='8'/>")
    [void]$sb.AppendLine("<text x='20' y='28' font-size='16' font-weight='600' fill='#1b1b1b'>Tray Residency Memory by Policy (Solid: Private WS | Dashed: Private Commit, MB)</text>")

    # Grid lines
    for ($i = 0; $i -le 5; $i++) {
        $yv = $yMax * $i / 5.0
        $py = [Math]::Round($padT + $plotH - ($yv / $yMax) * $plotH, 1)
        [void]$sb.AppendLine("<line x1='$padL' y1='$py' x2='$($w - $padR)' y2='$py' stroke='#e5e7eb' stroke-width='1'/>")
        [void]$sb.AppendLine("<text x='$($padL - 8)' y='$($py + 4)' font-size='11' text-anchor='end' fill='#555'>$([int]$yv)</text>")
    }

    # X axis labels (evenly spaced by checkpoint index)
    for ($idx = 0; $idx -lt $xs.Count; $idx++) {
        $px = [Math]::Round($padL + ($idx / [double]($xs.Count - 1)) * $plotW, 1)
        [void]$sb.AppendLine("<text x='$px' y='$($padT + $plotH + 20)' font-size='11' text-anchor='middle' fill='#555'>t+$($xs[$idx])s</text>")
    }

    foreach ($p in $policies) {
        $col = $colors[$p]
        $wsPts = @(); $cmPts = @()
        for ($idx = 0; $idx -lt $xs.Count; $idx++) {
            $k = "t$($xs[$idx])s"
            $px = [Math]::Round($padL + ($idx / [double]($xs.Count - 1)) * $plotW, 1)
            $vWs = [double]$summary.trayPolicies.$p.checkpoints.$k.totalPrivWsMB.median
            $vCm = [double]$summary.trayPolicies.$p.checkpoints.$k.totalCommitMB.median
            $pyWs = [Math]::Round($padT + $plotH - ($vWs / $yMax) * $plotH, 1)
            $pyCm = [Math]::Round($padT + $plotH - ($vCm / $yMax) * $plotH, 1)
            $wsPts += "$px,$pyWs"
            $cmPts += "$px,$pyCm"
            [void]$sb.AppendLine("<circle cx='$px' cy='$pyWs' r='3.5' fill='$col'/>")
        }
        [void]$sb.AppendLine("<polyline fill='none' stroke='$col' stroke-width='2.5' points='$($wsPts -join ' ')'/>")
        [void]$sb.AppendLine("<polyline fill='none' stroke='$col' stroke-width='1.8' stroke-dasharray='5,4' opacity='0.75' points='$($cmPts -join ' ')'/>")
    }

    # Legend
    $lx = 24
    foreach ($p in $policies) {
        $col = $colors[$p]
        [void]$sb.AppendLine("<rect x='$lx' y='$($h - 32)' width='14' height='4' fill='$col'/>")
        [void]$sb.AppendLine("<text x='$($lx + 20)' y='$($h - 26)' font-size='11' fill='#333'>$($labels[$p])</text>")
        $lx += 260
    }
    [void]$sb.AppendLine("</svg>")
    Write-SvgFile -Path (Join-Path $ResultsDir "chart-memory-policies.svg") -Content $sb.ToString()
}

# ── Chart 2: Tray Restore Latency & Page Fault Delta by Policy ──
if ($summary.trayPolicies) {
    $policies = @("default", "gc-only", "no-trim") | Where-Object { $summary.trayPolicies.PSObject.Properties.Name -contains $_ }
    $colors = @{ "default" = "#0078D4"; "gc-only" = "#107C10"; "no-trim" = "#D83B01" }
    $w = 820; $h = 300
    $sb = [System.Text.StringBuilder]::new()
    [void]$sb.AppendLine("<svg xmlns='http://www.w3.org/2000/svg' width='$w' height='$h' viewBox='0 0 $w $h' font-family='Segoe UI, sans-serif'>")
    [void]$sb.AppendLine("<rect width='$w' height='$h' fill='#ffffff' rx='8'/>")
    [void]$sb.AppendLine("<text x='20' y='28' font-size='15' font-weight='600' fill='#1b1b1b'>Tray Restore Cost: Latency (ms) &amp; UI Page Fault Delta</text>")

    $maxMs = [Math]::Max(10.0, ($policies | ForEach-Object { [double]$summary.trayPolicies.$_.restore.restoreMs.median } | Measure-Object -Maximum).Maximum * 1.25)
    $maxPf = [Math]::Max(100.0, ($policies | ForEach-Object { [double]$summary.trayPolicies.$_.restore.uiPageFaultDelta.median } | Measure-Object -Maximum).Maximum * 1.25)

    # Left subplot: Restore Latency
    [void]$sb.AppendLine("<text x='200' y='54' font-size='12' font-weight='600' text-anchor='middle' fill='#444'>Restore Latency (Median ms)</text>")
    # Right subplot: Page Fault Delta
    [void]$sb.AppendLine("<text x='610' y='54' font-size='12' font-weight='600' text-anchor='middle' fill='#444'>UI Page Fault Delta on Restore (Median)</text>")

    $i = 0
    foreach ($p in $policies) {
        $col = $colors[$p]
        $ms = [double]$summary.trayPolicies.$p.restore.restoreMs.median
        $pf = [double]$summary.trayPolicies.$p.restore.uiPageFaultDelta.median
        $bh1 = [Math]::Round(($ms / $maxMs) * 170, 1)
        $bh2 = [Math]::Round(($pf / $maxPf) * 170, 1)
        $x1 = 75 + $i * 100
        $x2 = 485 + $i * 100
        [void]$sb.AppendLine("<rect x='$x1' y='$(245 - $bh1)' width='56' height='$bh1' fill='$col' rx='4'/>")
        [void]$sb.AppendLine("<text x='$($x1 + 28)' y='$(239 - $bh1)' font-size='11' text-anchor='middle' fill='#111'>$ms ms</text>")
        [void]$sb.AppendLine("<text x='$($x1 + 28)' y='265' font-size='11' text-anchor='middle' fill='#555'>$p</text>")

        [void]$sb.AppendLine("<rect x='$x2' y='$(245 - $bh2)' width='56' height='$bh2' fill='$col' rx='4'/>")
        [void]$sb.AppendLine("<text x='$($x2 + 28)' y='$(239 - $bh2)' font-size='11' text-anchor='middle' fill='#111'>$([int]$pf)</text>")
        [void]$sb.AppendLine("<text x='$($x2 + 28)' y='265' font-size='11' text-anchor='middle' fill='#555'>$p</text>")
        $i++
    }
    [void]$sb.AppendLine("</svg>")
    Write-SvgFile -Path (Join-Path $ResultsDir "chart-restore-and-faults.svg") -Content $sb.ToString()
}

# ── Chart 3: Process Breakdown (UI vs aria2-next Private Working Set across Scenarios) ──
$bars = @()
if ($summary.coldStart) { $bars += @{ Label = "Cold Start"; Ui = [double]$summary.coldStart.uiPrivWsMB.median; Eng = [double]$summary.coldStart.enginePrivWsMB.median } }
if ($summary.foregroundIdle) { $bars += @{ Label = "FG Idle"; Ui = [double]$summary.foregroundIdle.uiPrivWsMB.median; Eng = [double]$summary.foregroundIdle.enginePrivWsMB.median } }
if ($summary.trayPolicies -and $summary.trayPolicies.default) { $bars += @{ Label = "Tray (Default)"; Ui = [double]$summary.trayPolicies.default.checkpoints.t60s.uiPrivWsMB.median; Eng = [double]$summary.trayPolicies.default.checkpoints.t60s.enginePrivWsMB.median } }
if ($summary.trayPolicies -and $summary.trayPolicies.'no-trim') { $bars += @{ Label = "Tray (No-Trim)"; Ui = [double]$summary.trayPolicies.'no-trim'.checkpoints.t60s.uiPrivWsMB.median; Eng = [double]$summary.trayPolicies.'no-trim'.checkpoints.t60s.enginePrivWsMB.median } }
if ($summary.downloadSingle) { $bars += @{ Label = "DL 1x (Peak)"; Ui = [double]$summary.downloadSingle.uiPrivWsPeakMB.median; Eng = [double]$summary.downloadSingle.enginePrivWsPeakMB.median } }
if ($summary.downloadMulti) { $bars += @{ Label = "DL 4x (Peak)"; Ui = [double]$summary.downloadMulti.uiPrivWsPeakMB.median; Eng = [double]$summary.downloadMulti.enginePrivWsPeakMB.median } }

if ($bars.Count -gt 0) {
    $maxSum = [Math]::Max(20.0, ($bars | ForEach-Object { $_.Ui + $_.Eng } | Measure-Object -Maximum).Maximum * 1.2)
    $w = 820; $h = 320; $padL = 60; $padB = 60; $plotH = 190
    $sb = [System.Text.StringBuilder]::new()
    [void]$sb.AppendLine("<svg xmlns='http://www.w3.org/2000/svg' width='$w' height='$h' viewBox='0 0 $w $h' font-family='Segoe UI, sans-serif'>")
    [void]$sb.AppendLine("<rect width='$w' height='$h' fill='#ffffff' rx='8'/>")
    [void]$sb.AppendLine("<text x='20' y='28' font-size='15' font-weight='600' fill='#1b1b1b'>Private Working Set Breakdown: OmniDown UI vs aria2-next Engine (MB)</text>")

    $step = [Math]::Floor(($w - $padL - 30) / $bars.Count)
    for ($i = 0; $i -lt $bars.Count; $i++) {
        $b = $bars[$i]
        $x = $padL + $i * $step + 15
        $bw = [Math]::Min(64, $step - 28)
        $hUi = [Math]::Round(($b.Ui / $maxSum) * $plotH, 1)
        $hEng = [Math]::Round(($b.Eng / $maxSum) * $plotH, 1)
        $baseY = 245
        [void]$sb.AppendLine("<rect x='$x' y='$($baseY - $hUi)' width='$bw' height='$hUi' fill='#0078D4' rx='3'/>")
        [void]$sb.AppendLine("<rect x='$x' y='$($baseY - $hUi - $hEng)' width='$bw' height='$hEng' fill='#107C10' rx='3'/>")
        $tot = [Math]::Round($b.Ui + $b.Eng, 1)
        [void]$sb.AppendLine("<text x='$($x + $bw/2)' y='$($baseY - $hUi - $hEng - 6)' font-size='11' text-anchor='middle' fill='#111'>$tot MB</text>")
        [void]$sb.AppendLine("<text x='$($x + $bw/2)' y='$($baseY + 18)' font-size='11' text-anchor='middle' fill='#444'>$($b.Label)</text>")
    }
    [void]$sb.AppendLine("<rect x='24' y='288' width='14' height='10' fill='#0078D4'/><text x='44' y='297' font-size='11' fill='#333'>OmniDown UI (WinUI 3 / .NET 10)</text>")
    [void]$sb.AppendLine("<rect x='260' y='288' width='14' height='10' fill='#107C10'/><text x='280' y='297' font-size='11' fill='#333'>aria2-next Engine</text>")
    [void]$sb.AppendLine("</svg>")
    Write-SvgFile -Path (Join-Path $ResultsDir "chart-process-breakdown.svg") -Content $sb.ToString()
}

# ── Chart 4: Large List Scroll Frame Times (100 vs 1000 tasks) ──
if ($summary.largeList100 -and $summary.largeList1000) {
    $w = 820; $h = 310; $baseY = 240; $plotH = 175
    $vals = @(
        [double]$summary.largeList100.scrollP50FrameMs.median,
        [double]$summary.largeList100.scrollP95FrameMs.median,
        [double]$summary.largeList100.scrollMaxFrameMs.median,
        [double]$summary.largeList1000.scrollP50FrameMs.median,
        [double]$summary.largeList1000.scrollP95FrameMs.median,
        [double]$summary.largeList1000.scrollMaxFrameMs.median
    )
    $maxMs = [Math]::Max(35.0, ($vals | Measure-Object -Maximum).Maximum * 1.15)
    $sb = [System.Text.StringBuilder]::new()
    [void]$sb.AppendLine("<svg xmlns='http://www.w3.org/2000/svg' width='$w' height='$h' viewBox='0 0 $w $h' font-family='Segoe UI, sans-serif'>")
    [void]$sb.AppendLine("<rect width='$w' height='$h' fill='#ffffff' rx='8'/>")
    [void]$sb.AppendLine("<text x='20' y='28' font-size='15' font-weight='600' fill='#1b1b1b'>Task List Scroll Frame Times: 100 vs 1,000 Tasks (ms, lower is better)</text>")

    # 16.67ms (60 FPS) budget reference line
    $y60 = [Math]::Round($baseY - (16.67 / $maxMs) * $plotH, 1)
    [void]$sb.AppendLine("<line x1='55' y1='$y60' x2='790' y2='$y60' stroke='#107C10' stroke-width='1.5' stroke-dasharray='5,4'/>")
    [void]$sb.AppendLine("<text x='786' y='$($y60 - 4)' font-size='10' text-anchor='end' fill='#107C10'>16.67 ms (60 FPS budget)</text>")

    $items = @(
        @{ Label = "100 Tasks P50"; Val = $vals[0]; Col = "#0078D4" },
        @{ Label = "100 Tasks P95"; Val = $vals[1]; Col = "#2B88D8" },
        @{ Label = "100 Tasks Max"; Val = $vals[2]; Col = "#71AFE5" },
        @{ Label = "1000 Tasks P50"; Val = $vals[3]; Col = "#D83B01" },
        @{ Label = "1000 Tasks P95"; Val = $vals[4]; Col = "#EA4300" },
        @{ Label = "1000 Tasks Max"; Val = $vals[5]; Col = "#F1707B" }
    )
    for ($i = 0; $i -lt $items.Count; $i++) {
        $it = $items[$i]
        $x = 75 + $i * 118
        $bh = [Math]::Round(($it.Val / $maxMs) * $plotH, 1)
        [void]$sb.AppendLine("<rect x='$x' y='$($baseY - $bh)' width='64' height='$bh' fill='$($it.Col)' rx='4'/>")
        [void]$sb.AppendLine("<text x='$($x + 32)' y='$($baseY - $bh - 6)' font-size='11' text-anchor='middle' fill='#111'>$($it.Val) ms</text>")
        [void]$sb.AppendLine("<text x='$($x + 32)' y='$($baseY + 18)' font-size='11' text-anchor='middle' fill='#444'>$($it.Label)</text>")
    }
    [void]$sb.AppendLine("</svg>")
    Write-SvgFile -Path (Join-Path $ResultsDir "chart-scroll-frametimes.svg") -Content $sb.ToString()
}

# ── Chart 5: 20x Repeat Hide/Show Toggle Trend ──
if ($summary.repeatToggle -and $summary.repeatToggle.Count -gt 0) {
    $colors = @{ "default" = "#0078D4"; "gc-only" = "#107C10"; "no-trim" = "#D83B01" }
    $w = 820; $h = 330; $padL = 65; $padR = 30; $padT = 52; $padB = 65
    $plotW = $w - $padL - $padR; $plotH = $h - $padT - $padB
    $maxM = 160.0
    $sb = [System.Text.StringBuilder]::new()
    [void]$sb.AppendLine("<svg xmlns='http://www.w3.org/2000/svg' width='$w' height='$h' viewBox='0 0 $w $h' font-family='Segoe UI, sans-serif'>")
    [void]$sb.AppendLine("<rect width='$w' height='$h' fill='#ffffff' rx='8'/>")
    [void]$sb.AppendLine("<text x='20' y='28' font-size='15' font-weight='600' fill='#1b1b1b'>20x Hide/Show Stability (Solid: Private WS | Dashed: Private Commit, MB)</text>")

    for ($g = 0; $g -le 4; $g++) {
        $yv = $maxM * $g / 4.0
        $py = [Math]::Round($padT + $plotH - ($yv / $maxM) * $plotH, 1)
        [void]$sb.AppendLine("<line x1='$padL' y1='$py' x2='$($w - $padR)' y2='$py' stroke='#e5e7eb' stroke-width='1'/>")
        [void]$sb.AppendLine("<text x='$($padL - 8)' y='$($py + 4)' font-size='11' text-anchor='end' fill='#555'>$([int]$yv)</text>")
    }
    foreach ($entry in $summary.repeatToggle) {
        $p = $entry.policy
        $col = if ($colors.ContainsKey($p)) { $colors[$p] } else { "#555" }
        $wsPts = @(); $cmPts = @()
        foreach ($c in $entry.cycles) {
            $px = [Math]::Round($padL + (([double]$c.cycle - 1) / 19.0) * $plotW, 1)
            $pyW = [Math]::Round($padT + $plotH - ([Math]::Min($maxM, [double]$c.totalPrivWsMB) / $maxM) * $plotH, 1)
            $pyC = [Math]::Round($padT + $plotH - ([Math]::Min($maxM, [double]$c.totalCommitMB) / $maxM) * $plotH, 1)
            $wsPts += "$px,$pyW"
            $cmPts += "$px,$pyC"
        }
        [void]$sb.AppendLine("<polyline fill='none' stroke='$col' stroke-width='2.2' points='$($wsPts -join ' ')'/>")
        [void]$sb.AppendLine("<polyline fill='none' stroke='$col' stroke-width='1.5' stroke-dasharray='4,4' opacity='0.75' points='$($cmPts -join ' ')'/>")
    }
    [void]$sb.AppendLine("<text x='$($padL + $plotW/2)' y='$($padT + $plotH + 22)' font-size='11' text-anchor='middle' fill='#555'>Cycle 1 → Cycle 20</text>")
    [void]$sb.AppendLine("<rect x='24' y='$($h - 24)' width='14' height='4' fill='#0078D4'/><text x='44' y='$($h - 19)' font-size='11' fill='#333'>default (GC+LOH+Trim)</text>")
    [void]$sb.AppendLine("<rect x='230' y='$($h - 24)' width='14' height='4' fill='#107C10'/><text x='250' y='$($h - 19)' font-size='11' fill='#333'>gc-only (GC+LOH)</text>")
    [void]$sb.AppendLine("<rect x='420' y='$($h - 24)' width='14' height='4' fill='#D83B01'/><text x='440' y='$($h - 19)' font-size='11' fill='#333'>no-trim (Normal GC)</text>")
    [void]$sb.AppendLine("</svg>")
    Write-SvgFile -Path (Join-Path $ResultsDir "chart-repeat-toggle.svg") -Content $sb.ToString()
}

# ── Markdown Auto-Summary Report ──
$md = [System.Text.StringBuilder]::new()
[void]$md.AppendLine("# OmniDown Automated Benchmark Summary")
[void]$md.AppendLine("")
[void]$md.AppendLine("- **Timestamp (UTC)**: $($summary.environment.timestampUtc)")
[void]$md.AppendLine("- **CPU**: $($summary.environment.cpuName) ($($summary.environment.physicalCores)C / $($summary.environment.logicalProcessors)T)")
[void]$md.AppendLine("- **RAM**: $($summary.environment.totalRamGB) GB")
[void]$md.AppendLine("- **OS**: $($summary.environment.osCaption) (Build $($summary.environment.osBuild), $($summary.environment.osArchitecture))")
[void]$md.AppendLine("- **Display**: $($summary.environment.displayResolution) @ $($summary.environment.displayRefreshHz) Hz, DPI $($summary.environment.displayDpi)")
[void]$md.AppendLine("- **Build**: $($summary.environment.buildConfiguration) | Iterations: $($summary.environment.iterations)")
[void]$md.AppendLine("")
[void]$md.AppendLine("## Key Metrics (Median / P95 / Max)")
[void]$md.AppendLine("")
[void]$md.AppendLine("| Scenario | Primary Metric | Median | P95 | Max |")
[void]$md.AppendLine("| --- | --- | ---: | ---: | ---: |")
if ($summary.coldStart) {
    [void]$md.AppendLine("| Cold Start | Startup to Interactive (ms) | $($summary.coldStart.startupReadyMs.median) | $($summary.coldStart.startupReadyMs.p95) | $($summary.coldStart.startupReadyMs.max) |")
    [void]$md.AppendLine("| Cold Start | Total Private WS (MB) | $($summary.coldStart.totalPrivWsMB.median) | $($summary.coldStart.totalPrivWsMB.p95) | $($summary.coldStart.totalPrivWsMB.max) |")
}
if ($summary.foregroundIdle) {
    [void]$md.AppendLine("| Foreground Idle | Total Private WS (MB) | $($summary.foregroundIdle.totalPrivWsMB.median) | $($summary.foregroundIdle.totalPrivWsMB.p95) | $($summary.foregroundIdle.totalPrivWsMB.max) |")
    [void]$md.AppendLine("| Foreground Idle | Total Private Commit (MB) | $($summary.foregroundIdle.totalCommitMB.median) | $($summary.foregroundIdle.totalCommitMB.p95) | $($summary.foregroundIdle.totalCommitMB.max) |")
    [void]$md.AppendLine("| Foreground Idle | Normalized CPU (%) | $($summary.foregroundIdle.totalCpuPct.median) | $($summary.foregroundIdle.totalCpuPct.p95) | $($summary.foregroundIdle.totalCpuPct.max) |")
}
if ($summary.downloadSingle) {
    [void]$md.AppendLine("| Download 1x | Peak Total Private WS (MB) | $($summary.downloadSingle.totalPrivWsPeakMB.median) | $($summary.downloadSingle.totalPrivWsPeakMB.p95) | $($summary.downloadSingle.totalPrivWsPeakMB.max) |")
    [void]$md.AppendLine("| Download 1x | Peak Normalized CPU (%) | $($summary.downloadSingle.totalCpuPeakPct.median) | $($summary.downloadSingle.totalCpuPeakPct.p95) | $($summary.downloadSingle.totalCpuPeakPct.max) |")
}
if ($summary.downloadMulti) {
    [void]$md.AppendLine("| Download 4x | Peak Total Private WS (MB) | $($summary.downloadMulti.totalPrivWsPeakMB.median) | $($summary.downloadMulti.totalPrivWsPeakMB.p95) | $($summary.downloadMulti.totalPrivWsPeakMB.max) |")
    [void]$md.AppendLine("| Download 4x | Peak Normalized CPU (%) | $($summary.downloadMulti.totalCpuPeakPct.median) | $($summary.downloadMulti.totalCpuPeakPct.p95) | $($summary.downloadMulti.totalCpuPeakPct.max) |")
}
if ($summary.largeList100) {
    [void]$md.AppendLine("| Large List (100) | Scroll Frame P50 / P95 (ms) | $($summary.largeList100.scrollP50FrameMs.median) / $($summary.largeList100.scrollP95FrameMs.median) | $($summary.largeList100.scrollP95FrameMs.p95) | $($summary.largeList100.scrollMaxFrameMs.max) |")
}
if ($summary.largeList1000) {
    [void]$md.AppendLine("| Large List (1000) | Scroll Frame P50 / P95 (ms) | $($summary.largeList1000.scrollP50FrameMs.median) / $($summary.largeList1000.scrollP95FrameMs.median) | $($summary.largeList1000.scrollP95FrameMs.p95) | $($summary.largeList1000.scrollMaxFrameMs.max) |")
}
[void]$md.AppendLine("")
[void]$md.AppendLine("## Charts")
[void]$md.AppendLine("![Memory Policies](chart-memory-policies.svg)")
[void]$md.AppendLine("![Restore & Faults](chart-restore-and-faults.svg)")
[void]$md.AppendLine("![Process Breakdown](chart-process-breakdown.svg)")

Set-Content -LiteralPath (Join-Path $ResultsDir "summary.md") -Value $md.ToString() -Encoding utf8
Write-Host "Charts & summary generated in $ResultsDir" -ForegroundColor Green
