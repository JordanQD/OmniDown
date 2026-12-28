# OmniDown 性能基准测试与内存优化评估报告（Baseline v0.3.1）

> **核心结论先行**：
> 1. **下载内核（`aria2-next 3.1.5`）极其轻量，不是性能瓶颈**：空闲仅占 `3.06 MB` Private Working Set，4 并发 64 MB 满速本地下载峰值也仅 `4.5–10.0 MB`。
> 2. **真正的头号性能瓶颈在应用层的任务列表实现（而非 WinUI 3 框架本身）**：100 条任务即导致内存暴涨 `+90.9 MB` 且 70%+ 滚动帧超时（P50 `18.45 ms`）；1,000 条任务内存暴涨 `+136.8 MB`，滚动帧时间恶化至 **P50 `83.10 ms`（~12 FPS）、P95 `107.58 ms`、100% 掉帧**。根因是 `ListView.ItemTemplate` 内嵌 `<UserControl>` + 12+ 个运行时反射 `{Binding}` + 每秒无条件全量 LINQ 过滤/刷新。
> 3. **Working Set Trim（策略 A）并未减少实际分配内存**：三种内存回收策略的 `t+60s` **Private Commit 完全一致（`129.5–130.8 MB`）**。`SetProcessWorkingSetSizeEx(-1, -1)` 仅把约 `75 MB` 物理页移出 Working Set，代价是恢复窗口时 UI 进程产生 **3.3 倍页面错误（9,562 vs 2,850）** 且恢复中位数略慢约 `5–10 ms`；在连续 20 次开关循环中，三种策略均未出现内存/线程泄漏。

---

## 1. 测试环境与方法论

- **硬件与系统**：`Intel Core Ultra X7 358H`（16C/16T）、`31.52 GB RAM`、Windows 11 专业版（Build `26300`，64 位）、主屏 `3072×1920 @ 60 Hz`、DPI `96`
- **构建与隔离**：`Release x64`（`.NET 10` + `WindowsAppSDK 2.7.2`），固定窗口尺寸 `1280×800`，通过 `OMNIDOWN_DATA_DIR` 与 `OMNIDOWN_INSTANCE_ID` 完全隔离配置与临时下载目录（端口 `16890–16898`），零干扰用户数据。
- **采集口径**：使用 Windows Job Object + 进程树归属识别（[ProcessTreeSampler.ps1](ProcessTreeSampler.ps1)），通过 `K32GetProcessMemoryInfo`（`PROCESS_MEMORY_COUNTERS_EX2`）分别统计 `OmniDown.exe`（UI）、`aria2-next.exe`（Engine）与其他子进程，整体物理内存取各进程 **Private Working Set 之和**（避免重复计算共享内存），CPU 按 16 个逻辑处理器归一化。
- **原始数据**：[results/baseline-v0.3.1/raw-samples.csv](results/baseline-v0.3.1/raw-samples.csv)（192 KB 完整时间序列）、[events.json](results/baseline-v0.3.1/events.json)、[summary.json](results/baseline-v0.3.1/summary.json)。
- **尚未执行的测试项**：
  - **30 分钟长驻留测试（`long-idle`）**：本次会话未执行（脚本已就绪，可通过 `pwsh -NoProfile -File .\benchmarks\Run-OmniDownBenchmarks.ps1 -IncludeLongIdle -LongIdleMinutes 30` 独立运行）。
  - **WPR/WPA ETW 独立 DWM 帧分析**：本次未以管理员提权录制 `.etl`（脚本已就绪：[Capture-WprTrace.ps1](Capture-WprTrace.ps1)）。
  - **竞品对照（Ghost Downloader / Motrix）**：当前环境未安装上述竞品可执行文件，未执行对照，不编造数据。

---

## 2. 现有代码静态审计发现

在运行基准前对代码库进行了静态排查，定位出以下关键热点：

1. **任务列表模板过重且全量使用反射绑定（[DownloadsPage.xaml](../OmniDown/Pages/DownloadsPage.xaml#L780-L920)）**
   - `_tasksListView` 的 `DataTemplate` 每行包裹 `<UserControl Loaded="TaskItem_Loaded">` + `VisualStateManager` + 12+ 个 `{Binding ...}` 运行时反射绑定 + 每行独立 `ProgressBar`。大量数据下容器创建、回收与绑定求值开销巨大。
2. **每秒无条件全量重算与串行 RPC（[DownloadCoordinator.cs](../OmniDown/Services/Downloads/DownloadCoordinator.cs#L278-L315)、[MainWindow.TaskStatus.xaml.cs](../OmniDown/MainWindow.TaskStatus.xaml.cs#L31-L55)）**
   - `RefreshAsync()` 每次串行发起 4 次独立 HTTP JSON-RPC（`tellActive` → `tellWaiting` → `tellStopped` → `getGlobalStat`），未使用 `system.multicall` 批处理。
   - `Host_SnapshotUpdated` 每秒无条件执行 `ApplyTaskFilter`（全量 LINQ 过滤 + 排序 + `ToList()` + `SyncVisibleTasks`）与 `UpdateDashboard()`（5 次 `Tasks.Count(...)` 全表扫描 + 5 次 `Strings.Get(...)` 资源查表）。
   - `SaveTaskCache()` 每次调用均 `new JsonSerializerOptions { WriteIndented = true }` 并同步写盘。
3. **启动路径同步初始化偏多（[AppRuntimeHost.cs](../OmniDown/Services/Host/AppRuntimeHost.cs#L110-L195)）**
   - 启动时同步加载 8 份 JSON 配置 + `tasks.json`，同步执行 `ProtocolAssociationService.Synchronize`（写注册表），并提前构造完整 `DownloadsPage` 视觉树。
4. **托盘回收机制（[MainWindow.TaskStatus.xaml.cs](../OmniDown/MainWindow.TaskStatus.xaml.cs#L341-L378)）**
   - 隐藏 2.5 秒后执行 2× 阻塞式 Aggressive GC + LOH 压缩 + `SetProcessWorkingSetSizeEx(-1, -1)`。

---

## 3. 全场景实测基准数据（3 轮独立重复）

### 3.1 总览表（中位数 / P95 / 峰值）

| 场景 | 关键指标 | 中位数 (Median) | P95 | 峰值 (Max) |
| --- | --- | ---: | ---: | ---: |
| **冷启动** (`cold-start`) | 启动至首帧可交互 (ms) | **1,333.91** | 1,345.33 | 1,345.33 |
| **冷启动** (`cold-start`) | 整体 Private WS / Commit (MB) | **102.12** / **134.33** | 107.00 / 141.15 | 107.00 / 141.15 |
| **前台空闲** (30s 预热 + 60s 采样) | 整体 Private WS / Commit (MB) | **102.19** / **137.44** | 102.34 / 138.08 | 102.34 / 138.08 |
| **前台空闲** | 归一化 CPU 占用率 (%) | **0.10%** | 0.12% | 0.12% |
| **单任务下载** (1×64 MB 本地 HTTP) | 峰值 Private WS (MB) / 耗时 (s) | **110.31** / 0.60 s | 110.37 | 110.37 |
| **单任务下载** | 峰值归一化 CPU (%) | **7.07%** (UI 4.47% + Engine 2.41%) | 7.12% | 7.12% |
| **多任务下载** (4×64 MB 本地 HTTP) | 峰值 Private WS (MB) / 耗时 (s) | **114.60** / 0.70 s | 118.71 | 118.71 |
| **多任务下载** | 峰值归一化 CPU (%) | **10.52%** (UI 3.55% + Engine 6.98%) | 13.12% | 13.12% |
| **大量任务 (100 条)** | 滚动后 Private WS / 增量 (MB) | **197.94** (**+90.93**) | 198.23 | 198.23 |
| **大量任务 (100 条)** | 列表滚动帧时间 P50 / P95 / Max (ms) | **18.45** / **30.80** / **66.56** | 42.04 | 84.35 |
| **大量任务 (1,000 条)** | 滚动后 Private WS / 增量 (MB) | **243.09** (**+136.75**) | 249.09 | 249.09 |
| **大量任务 (1,000 条)** | 列表滚动帧时间 P50 / P95 / Max (ms) | **83.10** / **107.58** / **146.21** | 109.80 | 146.68 |
| **大量任务 (1,000 条)** | 后台 1s 刷新 CPU (%) | **0.58%** | 0.82% | 0.82% |

### 3.2 UI 进程 vs `aria2-next` 下载内核独立拆解

![UI vs Engine Private Working Set](results/baseline-v0.3.1/chart-process-breakdown.svg)

| 场景 | OmniDown UI Private WS | `aria2-next` Private WS | UI 占比 | 说明 |
| --- | ---: | ---: | ---: | --- |
| 冷启动 | 97.75 MB | 3.15 MB | 96.9% | WinUI 3 + .NET 10 自包含运行时基线 |
| 前台空闲 | 96.25 MB | 3.06 MB | 96.9% | 空闲 CPU 仅 0.10%，无明显空转 |
| 托盘驻留 (默认策略 t+60s) | 15.08 MB | 3.05 MB | 83.2% | UI 页被 Trim 移出 Working Set |
| 托盘驻留 (禁用 Trim t+60s) | 90.42 MB | 3.12 MB | 96.7% | UI 保持常驻，Commit 几乎不变 |
| 4×64 MB 并发下载峰值 | 106.65 MB | 4.59–9.98 MB | ~92% | 本地 ~365 MB/s 满速下载下引擎仍极轻 |

### 3.3 列表滚动流畅度分析（100 vs 1,000 条任务）

![Scroll Frame Times](results/baseline-v0.3.1/chart-scroll-frametimes.svg)

- 60 Hz 屏幕单帧预算为 `16.67 ms`。
- **100 条任务**：60 步滚动中 **42–46 帧超过 `16.67 ms`**（P50 `18.45 ms`，P95 `30.80 ms`），Private Commit 飙升至 `238 MB`（净增 ~100 MB）。
- **1,000 条任务**：60 步滚动 **60/60 帧全部超过 `16.67 ms`**，P50 高达 **`83.10 ms`（约 12 FPS）**，Max 达 **`146.68 ms`**，Private Commit 达 `286 MB`。
- **判定**：这是当前最直接影响真实用户体感的瓶颈，且**根因在模板与数据绑定实现**（`UserControl` 包装 + 反射 `{Binding}` + 每行复杂视觉树），而非 WinUI 3 虚拟化能力上限。

---

## 4. 内存回收策略对比验证（A vs B vs C）

![Tray Memory Policies](results/baseline-v0.3.1/chart-memory-policies.svg)
![Restore Latency and Page Faults](results/baseline-v0.3.1/chart-restore-and-faults.svg)
![20x Repeat Toggle Trend](results/baseline-v0.3.1/chart-repeat-toggle.svg)

### 4.1 托盘驻留（0 / 3 / 10 / 30 / 60s）与恢复代价对比（中位数）

| 策略 | t+0s PrivWS | t+3s PrivWS | t+10s PrivWS | t+30s PrivWS | t+60s PrivWS | **t+60s Commit** | 恢复耗时 | 恢复内存回升 | **UI 页错增量** |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| **A: `default`**（GC+LOH+Trim） | 107.48 MB | **9.54 MB** | 12.40 MB | 17.50 MB | **20.91 MB** | **129.82 MB** | 55.34 ms | +8.68 MB | **9,562** |
| **B: `no-trim`**（仅正常 GC） | 107.38 MB | 105.27 MB | 95.18 MB | 95.98 MB | 96.29 MB | **130.79 MB** | 48.41 ms | +0.57 MB | **2,850** |
| **C: `gc-only`**（仅 GC+LOH） | 107.54 MB | 101.58 MB | 96.04 MB | 94.88 MB | 95.67 MB | **129.54 MB** | **44.89 ms** | +0.80 MB | **2,930** |

### 4.2 连续 20 次隐藏/恢复循环（泄漏与稳定性验证）

| 策略 | Cycle 1 → 20 PrivWS 漂移 | Commit 漂移 | 句柄漂移 | 线程漂移 | 20 次恢复中位数 / P95 |
| --- | ---: | ---: | ---: | ---: | ---: |
| **A: `default`** | 24.09 → 25.88 MB (`+1.79 MB`) | `-2.18 MB` | `+17` | `-4` | 44.95 ms / 50.87 ms |
| **B: `no-trim`** | 102.43 → 103.07 MB (`+0.64 MB`) | `+1.15 MB` | `-11` | `-6` | 40.88 ms / 47.78 ms |
| **C: `gc-only`** | 101.43 → 97.80 MB (`-3.63 MB`) | `-3.87 MB` | `-11` | `-6` | **40.27 ms** / 48.21 ms |

### 4.3 针对策略评估的明确回答
1. **托盘内存下降是否伴随 Private Commit 下降？** **否**。三种策略在 `t+60s` 的 Private Commit 都在 `129.5–130.8 MB`（差距 `< 1.3 MB`），说明 `TrimWorkingSet()` 没有减少任何虚拟/提交内存分配。
2. **是否只是把内存页移出 Working Set？** **是**。策略 A 在 `t+3s` 把 UI Private WS 压到 `3.6 MB`（合计 `9.5 MB`），随后每 10 秒后台轮询逐渐把热页重新拉回至 `20.9 MB`；页面并未真正释放，只是转移到了 Windows Standby/Modified 列表。
3. **是否增加恢复窗口时的页面错误、CPU 或耗时？** **是，页面错误增加 3.3 倍（9,562 vs 2,850），恢复耗时中位数增加约 4–10 ms**。在 32 GB 空闲内存的 NVMe 机器上多为软页错（体感差距小），但在 8/16 GB 内存紧张发生硬页错时会导致明显恢复卡顿。
4. **重复 20 次开关是否存在持续增长？** **不存在**。三组 Commit 漂移均在 `±4 MB` 以内且线程数收敛，无对象或窗口句柄泄漏。
5. **策略建议（当前尚未修改默认策略）**：从工程真实收益看，**策略 C（轻度 `GC.Collect` / 回收托管堆）或策略 B（交由 OS 与 .NET GC 自主管理）** 比激进 `TrimWorkingSet()` 更健康；若希望兼顾低内存压力，可在未来考虑仅在长时隐藏（如 >5 分钟）或内存压力高时才触发温和回收，而不是隐藏 2.5 秒就强制全量换出 Working Set。

---

## 5. 按收益、难度与风险排序的优化清单

| 优先级 | 优化项 | 根因定位 | 预期收益 | 实现难度 | 风险 |
| :---: | --- | --- | --- | :---: | :---: |
| **P0** | **任务列表 `DataTemplate` 迁移至编译期 `x:Bind` 并移除外层 `<UserControl>` 包装** | [DownloadsPage.xaml](../OmniDown/Pages/DownloadsPage.xaml#L780-L920) 每行 12+ 反射 `{Binding}` + `UserControl` + `VisualStateManager` | **极高**：100/1000 任务内存增量预计下降 **50–70%**，1000 条滚动 P50 帧时间有望从 `83 ms` 压至 `< 16.67 ms`（恢复 60 FPS） | 中 | 低 |
| **P0** | **消除 `Host_SnapshotUpdated` 的每秒无条件全量过滤与 `UpdateDashboard` 重复遍历** | [MainWindow.TaskStatus.xaml.cs](../OmniDown/MainWindow.TaskStatus.xaml.cs#L31-L55) 每秒对全量 `Tasks` 执行 LINQ 过滤/排序/5×Count + 5×资源查找 | **高**：1000 条任务刷新 CPU 与 GC 分配显著下降，仅在任务集合/筛选条件/排序键变化时重排，Dashboard 改为单次遍历并缓存本地化标签 | 低 | 低 |
| **P1** | **使用 `aria2.system.multicall` 合并每秒 4 次串行 JSON-RPC 请求** | [DownloadCoordinator.cs](../OmniDown/Services/Downloads/DownloadCoordinator.cs#L282-L304) 串行发 4 次 HTTP 请求 | **中**：单次轮询网络/序列化开销减至 1/4，降低前台与后台轮询 CPU 及套接字分配 | 低 | 低 |
| **P1** | **缓存 `SaveTaskCache` 的 `JsonSerializerOptions` 并改为异步防抖写盘** | [DownloadCoordinator.cs](../OmniDown/Services/Downloads/DownloadCoordinator.cs#L1553) 每次 `new JsonSerializerOptions` + 同步 `File.WriteAllText` | **中**：避免任务频繁变更时的 UI 线程磁盘 I/O 阻塞与反射元数据重复构建 | 低 | 极低 |
| **P1** | **启动路径异步化（延迟协议注册表同步、并行配置加载、按需构建非首屏面板）** | [AppRuntimeHost.cs](../OmniDown/Services/Host/AppRuntimeHost.cs#L190-L215) 启动同步写注册表与 8 份串行文件读取 | **中**：冷启动时间有望从 `1,334 ms` 降至 `< 950 ms` | 中 | 低 |
| **P2** | **调整托盘内存回收策略（移除或延后激进 `TrimWorkingSet`，改为温和 GC）** | [MainWindow.TaskStatus.xaml.cs](../OmniDown/MainWindow.TaskStatus.xaml.cs#L341-L378) 隐藏 2.5s 即全量换出 Working Set，导致恢复页错 3.3× | **中（体验向）**：恢复页错降低 ~70%，避免低内存机器硬页错卡顿；注意任务管理器显示数字会回归真实 Commit（~95 MB） | 极低 | 低 |
| **P3** | **使用 WPR/WPA 深入分析冷启动前 1.3s 中 XAML 解析与 .NET JIT/R2R 占比** | `benchmarks/Capture-WprTrace.ps1` | **探索性**：为下一阶段启动优化提供精准函数级火焰图依据 | 低 | 极低 |

---

## 6. 回归测试复现命令

```powershell
# 1. 构建 Release x64
dotnet build OmniDown/OmniDown.csproj -c Release -p:Platform=x64 -p:RuntimeIdentifier=win-x64

# 2. 运行标准 3 轮全场景基准（自动产出 CSV/JSON/SVG 图表）
pwsh -NoProfile -File .\benchmarks\Run-OmniDownBenchmarks.ps1 -Iterations 3

# 3. 运行 5 轮 + 30 分钟长驻留基准
pwsh -NoProfile -File .\benchmarks\Run-OmniDownBenchmarks.ps1 -Iterations 5 -IncludeLongIdle -LongIdleMinutes 30

# 4. 独立录制 WPR ETW（管理员终端）
pwsh -NoProfile -File .\benchmarks\Capture-WprTrace.ps1 -DurationSeconds 20
```
