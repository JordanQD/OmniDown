# OmniDown Performance Benchmark Suite

Reusable, isolated Windows performance and memory benchmarking tools for **OmniDown** (WinUI 3 / .NET 10 + `aria2-next`), inspired by [Argus's performance methodology](https://github.com/Ray-lea/Argus/blob/main/docs-en/development/performance.md).

## Design Principles

- **Strict Isolation**: Every benchmark run creates temporary `sandbox-data/` and `sandbox-downloads/` directories using `OMNIDOWN_DATA_DIR` and `OMNIDOWN_INSTANCE_ID`, with dedicated loopback ports (`16890–16898`). User settings, tasks, and downloads are never touched.
- **Accurate Process-Tree Attribution**: Uses a Windows **Job Object** combined with Toolhelp32 process-tree walking and `K32GetProcessMemoryInfo` (`PROCESS_MEMORY_COUNTERS_EX2`) to separate:
  - `ui` (`OmniDown.exe`)
  - `engine` (`aria2-next.exe`)
  - `child` (e.g. `conhost.exe` or helpers)
  - `total` (sum of **Private Working Set** across all tree processes, avoiding double-counting shared pages)
- **Normalized CPU**: CPU usage is normalized by logical processor count (`Δ(Kernel + User) / (ΔWall × LogicalProcessors) × 100%`).
- **Opt-In Instrumentation**: Normal app launches have zero benchmark overhead; the localhost control server (`OMNIDOWN_BENCHMARK_PORT`) and memory policy overrides (`OMNIDOWN_BENCHMARK_MEMORY_POLICY`) activate only during benchmark runs.

## Quick Start

1. Build `Release x64`:
   ```powershell
   dotnet build OmniDown/OmniDown.csproj -c Release -p:Platform=x64 -p:RuntimeIdentifier=win-x64
   ```
2. Run the full suite (3 iterations per scenario, comparing Memory Policies A/B/C):
   ```powershell
   pwsh -NoProfile -File .\benchmarks\Run-OmniDownBenchmarks.ps1 -Iterations 3
   ```
3. Run 5 iterations including the 30-minute long-idle residency test:
   ```powershell
   pwsh -NoProfile -File .\benchmarks\Run-OmniDownBenchmarks.ps1 -Iterations 5 -IncludeLongIdle -LongIdleMinutes 30
   ```
4. Capture an independent WPR/WPA ETW trace for DWM frame pacing and GC pauses (Admin terminal):
   ```powershell
   pwsh -NoProfile -File .\benchmarks\Capture-WprTrace.ps1 -DurationSeconds 20
   ```

## Scenarios Covered

| Scenario | Description |
| --- | --- |
| `cold-start` | Process launch to first interactive WinUI frame (`Stopwatch` + `CompositionTarget.Rendering`) |
| `foreground-idle` | 30s warmup followed by 60s continuous sampling |
| `tray-residency` | Memory & resource progression at `t+0s, 3s, 10s, 30s, 60s` after hiding to tray across policies A (`default`), B (`no-trim`), C (`gc-only`) |
| `tray-restore` | Restore-to-interactive latency, Private WS rebound, and UI page fault delta per policy |
| `download-single` | Single 64 MB local HTTP download via `aria2-next` |
| `download-multi` | 4 concurrent 64 MB local HTTP downloads via `aria2-next` |
| `large-list-100` / `large-list-1000` | 100 & 1,000 synthetic tasks: memory delta, 60-step list scroll frame intervals (P50/P95/P99/Max, >16.67ms & >33.33ms), and 1s refresh CPU |
| `repeat-toggle` | 20 consecutive hide/show cycles per policy to detect memory, handle, or thread growth |
| `long-idle` | Optional 30-minute tray residency sampling (`-IncludeLongIdle`) |

## Outputs

Each run saves to `benchmarks/results/<timestamp>/`:
- `environment.json` — Hardware, OS build, display resolution, DPI, refresh rate
- `raw-samples.csv` — Full per-process and total time series
- `events.json` — Per-iteration startup, restore, download, scroll frame-time, and toggle-cycle details
- `summary.json` — Automated Median, P95, and Max statistics
- `summary.md` & `chart-*.svg` — Auto-generated summary report and vector charts
