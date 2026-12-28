# OmniDown A/B 性能优化验收对比报告（Baseline v0.3.1 vs Optimized）

## 1. 优化内容摘要
- **P0-1 任务列表模板与绑定重构**：
  - [DownloadsPage.xaml](../OmniDown/Pages/DownloadsPage.xaml)：`ListView.ItemTemplate` 移除外层 `<UserControl>` 与 `<VisualStateManager>`，全部 12+ 个绑定迁移为编译期 `x:Bind`（`x:DataType="models:DownloadTask"`），设置 `ItemsStackPanel CacheLength="1.0"`。
  - [DownloadTask.cs](../OmniDown/Models/DownloadTask.cs)：新增 `IsHovered` 属性直接驱动图标/复选框透明度、复用静态单位数组与 `TransparentBrush`、按主题缓存资源 Brush（主题切换时自动失效）。
  - [Strings.cs](../OmniDown/Services/Localization/Strings.cs)：进程级 `ConcurrentDictionary` 缓存本地化查询，消除热路径跨 WinRT COM 查表。
- **P0-2 消除 $O(N^2)$ 集合同步与全表重复扫描**：
  - [MainWindow.SearchAndHelpers.xaml.cs](../OmniDown/MainWindow.SearchAndHelpers.xaml.cs)：`SyncVisibleTasks` 重写为 $O(N)$（带零分配 `ReferenceEquals` 快速路径），移除每秒清空重填 `_downloadsViewModel.AllTasks`；移除 `UpdateTaskSelectionGlyphVisibility` 容器遍历。
  - [MainWindow.TaskStatus.xaml.cs](../OmniDown/MainWindow.TaskStatus.xaml.cs)：`ApplyTaskFilter` 仅在列表变化时调用 `RestoreSelection`；`UpdateDashboard()` 合并为单次遍历且按值去重更新。
- **P1-1 / P1-2 / P1-3 轮询、缓存与启动优化**：
  - [Aria2RpcClient.cs](../OmniDown/Services/Rpc/Aria2RpcClient.cs) & [DownloadCoordinator.cs](../OmniDown/Services/Downloads/DownloadCoordinator.cs)：`RefreshAsync()` 改用 `system.multicall` 将每秒 4 次串行 JSON-RPC 合并为 1 次 HTTP 往返（带自动降级回退）；`SaveTaskCache()` 复用静态 `JsonSerializerOptions` 并改为 300ms 异步防抖原子写盘（退出时同步 `FlushTaskCache()`）。
  - [AppRuntimeHost.cs](../OmniDown/Services/Host/AppRuntimeHost.cs)：`ProtocolAssociationService.Synchronize` 移至后台异步执行，不阻塞冷启动首帧。
- **P2 托盘内存回收策略（方案 1）**：
  - [MainWindow.TaskStatus.xaml.cs](../OmniDown/MainWindow.TaskStatus.xaml.cs)：隐藏 2.5s 后执行温和非阻塞 GC；连续驻留托盘满 **30 秒**后再执行一次 `TrimWorkingSet()`。

---

## 2. 实测 A/B 对比（同设备 `Intel Core Ultra X7 358H`，Release x64，3 轮独立重复中位数）

| 测试场景与指标 | Baseline v0.3.1 | Optimized | 变化幅度 |
| --- | ---: | ---: | ---: |
| **冷启动至可交互 (ms)** | `1,333.91 ms` | **`1,178.80 ms`** | **-11.6%** (-155 ms) |
| **前台空闲 CPU (归一化 %)** | `0.10%` | **`0.10%`** | 持平（极低） |
| **单任务下载 UI 峰值 CPU (%)** | `4.47%` | **`3.04%`** | **-32.0%** |
| **100 任务滚动后内存增量 (PrivWS)** | `+90.93 MB` (总 197.9 MB) | **`+46.75 MB`** (总 153.0 MB) | **-48.6%** (-44.2 MB) |
| **100 任务滚动 P95 帧时间 (ms)** | `30.80 ms` | **`26.54 ms`** | **-13.8%** |
| **1,000 任务滚动后内存增量 (PrivWS)** | `+136.75 MB` (总 243.1 MB) | **`+56.78 MB`** (总 163.1 MB) | **-58.5%** (-80.0 MB) |
| **1,000 任务滚动 P50 帧时间 (ms)** | `83.10 ms` (~12 FPS) | **`22.97 ms`** (~44 FPS) | **-72.4%（3.6× 提速）** |
| **1,000 任务滚动 P95 帧时间 (ms)** | `107.58 ms` | **`33.03 ms`** | **-69.3%（3.3× 提速）** |
| **1,000 任务滚动 Max 帧时间 (ms)** | `146.21 ms` | **`53.66 ms`** | **-63.3%** |
| **1,000 任务后台 1s 刷新 CPU (%)** | `0.58%` | **`0.29%`** | **-50.0%** |
| **托盘恢复耗时 (t+60s, ms)** | `55.34 ms` | **`49.58 ms`** | **-10.4%** |
| **托盘恢复 UI 页面错误增量** | `9,562` | **`3,229`** | **-66.2%** |
| **20 次隐藏/恢复循环中位数 (ms)** | `44.95 ms` | **`39.40 ms`** | **-12.3%** |
| **20 次循环 Commit / 句柄 / 线程漂移** | `-2.18 MB / +17 / -4` | **`-6.45 MB / -4 / -6`** | 零泄漏、更稳定 |

> 原始对比数据：
> - Baseline：[results/baseline-v0.3.1/summary.json](results/baseline-v0.3.1/summary.json)
> - Optimized（主套件）：[results/optimized-v0.3.2/summary.json](results/optimized-v0.3.2/summary.json)
> - Optimized（大列表 `CacheLength=1.0` + Brush 缓存）：[results/optimized-v0.3.2-list100/summary.json](results/optimized-v0.3.2-list100/summary.json) & [results/optimized-v0.3.2-list1000/summary.json](results/optimized-v0.3.2-list1000/summary.json)
