# OmniDown Automated Benchmark Summary

- **Timestamp (UTC)**: 12/28/2026 02:04:18
- **CPU**: Intel(R) Core(TM) Ultra X7 358H (16C / 16T)
- **RAM**: 31.52 GB
- **OS**: Microsoft Windows 11 专业版 (Build 26300, 64 位)
- **Display**: 3072x1920 @ 60 Hz, DPI 96
- **Build**: Release-x64 | Iterations: 3

## Key Metrics (Median / P95 / Max)

| Scenario | Primary Metric | Median | P95 | Max |
| --- | --- | ---: | ---: | ---: |
| Cold Start | Startup to Interactive (ms) | 1333.91 | 1345.33 | 1345.33 |
| Cold Start | Total Private WS (MB) | 102.12 | 107 | 107 |
| Foreground Idle | Total Private WS (MB) | 102.19 | 102.34 | 102.34 |
| Foreground Idle | Total Private Commit (MB) | 137.44 | 138.08 | 138.08 |
| Foreground Idle | Normalized CPU (%) | 0.1 | 0.12 | 0.12 |
| Download 1x | Peak Total Private WS (MB) | 110.31 | 110.37 | 110.37 |
| Download 1x | Peak Normalized CPU (%) | 7.07 | 7.12 | 7.12 |
| Download 4x | Peak Total Private WS (MB) | 114.6 | 118.71 | 118.71 |
| Download 4x | Peak Normalized CPU (%) | 10.52 | 13.12 | 13.12 |
| Large List (100) | Scroll Frame P50 / P95 (ms) | 18.45 / 30.8 | 42.04 | 84.35 |
| Large List (1000) | Scroll Frame P50 / P95 (ms) | 83.1 / 107.58 | 109.8 | 146.68 |

## Charts
![Memory Policies](chart-memory-policies.svg)
![Restore & Faults](chart-restore-and-faults.svg)
![Process Breakdown](chart-process-breakdown.svg)

