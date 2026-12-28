using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using OmniDown.Models;
using OmniDown.Services.Benchmark;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;

namespace OmniDown;

public sealed partial class MainWindow
{
    private BenchmarkControlServer? _benchmarkServer;
    private double _startupReadyMs;
    private double _lastRestoreMs;
    private bool _isBenchmarkFirstFrameReady;

    internal static string ResolveBenchmarkMemoryPolicy()
    {
        string? raw = Environment.GetEnvironmentVariable("OMNIDOWN_BENCHMARK_MEMORY_POLICY");
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "default";
        }

        return raw.Trim().ToLowerInvariant() switch
        {
            "no-trim" => "no-trim",
            "gc-only" => "gc-only",
            _ => "default"
        };
    }

    private void InitializeBenchmarkServerIfEnabled()
    {
        if (!BenchmarkControlServer.TryGetConfiguredPort(out int port))
        {
            return;
        }

        _ = TrackFirstFrameReadyAsync();

        _benchmarkServer = new BenchmarkControlServer(
            port,
            DispatcherQueue,
            GetBenchmarkHealthSnapshot,
            HideForBenchmarkAsync,
            ShowAndMeasureRestoreAsync,
            SeedSyntheticTasksAsync,
            ScrollTaskListAndMeasureFramesAsync,
            StartBenchmarkDownloadsAsync,
            RequestExit);
        _benchmarkServer.Start();
    }

    private void DisposeBenchmarkServer()
    {
        _benchmarkServer?.Dispose();
        _benchmarkServer = null;
    }

    private async Task TrackFirstFrameReadyAsync()
    {
        await WaitForNextRenderAsync();
        await WaitForNextRenderAsync();
        long now = Stopwatch.GetTimestamp();
        long start = Program.ProcessStartTimestamp > 0 ? Program.ProcessStartTimestamp : now;
        _startupReadyMs = (now - start) * 1000.0 / Stopwatch.Frequency;
        _isBenchmarkFirstFrameReady = true;
    }

    private BenchmarkHealthSnapshot GetBenchmarkHealthSnapshot()
    {
        return new BenchmarkHealthSnapshot(
            Ready: _isBenchmarkFirstFrameReady,
            WindowVisible: !_isHiddenToTray,
            WindowHandle: _windowHandle,
            ProcessId: Environment.ProcessId,
            Aria2Pid: _aria2EngineHost.ProcessId,
            Aria2Running: _aria2EngineHost.IsRunning,
            TaskCount: Tasks.Count,
            VisibleTaskCount: _visibleTasks.Count,
            StartupReadyMs: Math.Round(_startupReadyMs, 2),
            LastRestoreMs: Math.Round(_lastRestoreMs, 2),
            MemoryPolicy: ResolveBenchmarkMemoryPolicy());
    }

    private Task HideForBenchmarkAsync()
    {
        HideToTray();
        return Task.CompletedTask;
    }

    private async Task<double> ShowAndMeasureRestoreAsync()
    {
        long start = Stopwatch.GetTimestamp();
        ShowFromTray();
        await WaitForNextRenderAsync();
        await WaitForNextRenderAsync();
        long end = Stopwatch.GetTimestamp();
        _lastRestoreMs = (end - start) * 1000.0 / Stopwatch.Frequency;
        return Math.Round(_lastRestoreMs, 2);
    }

    private async Task<int> SeedSyntheticTasksAsync(int count)
    {
        count = Math.Clamp(count, 0, 10000);
        Tasks.Clear();
        DateTimeOffset now = DateTimeOffset.Now;
        string[] statuses = ["Downloading", "Paused", "Waiting", "Completed", "Error"];

        for (int i = 0; i < count; i++)
        {
            string status = statuses[i % statuses.Length];
            long total = 512L * 1024 * 1024 + (i % 16) * 64L * 1024 * 1024;
            double progress = status switch
            {
                "Completed" => 100.0,
                "Waiting" => 0.0,
                _ => (i * 17) % 97 + 1
            };
            long completed = (long)(total * progress / 100.0);
            bool isPeer = i % 4 == 0;

            Tasks.Add(new DownloadTask
            {
                Gid = $"bench{i:x11}",
                Name = $"benchmark-dataset-{i:D4}-{(isPeer ? "ubuntu-iso.torrent" : "archive.bin")}",
                SourceUri = $"http://127.0.0.1/bench/file-{i:D4}.bin",
                SaveDirectory = _settingsPageViewModel.DownloadSettings.DownloadDirectory,
                LocalFilePath = string.Empty,
                Status = status,
                Progress = progress,
                CompletedLength = completed,
                TotalLength = total,
                DownloadSpeed = status == "Downloading" ? (1024 * 1024 * (1 + (i % 8))) : 0,
                UploadSpeed = (status == "Downloading" && isPeer) ? (256 * 1024 * (1 + (i % 4))) : 0,
                IsPeerTransfer = isPeer,
                IsAria2SessionAttached = false,
                CreatedAt = now.AddSeconds(-i)
            });
        }

        ApplyTaskFilter(_currentTaskFilter);
        UpdateDashboard();
        UpdateStatusBar();
        await WaitForNextRenderAsync();
        return Tasks.Count;
    }

    private async Task<BenchmarkScrollMetrics> ScrollTaskListAndMeasureFramesAsync(int steps)
    {
        steps = Math.Clamp(steps, 10, 300);
        ScrollViewer? scrollViewer = FindDescendantScrollViewer(_downloadsPage?.TasksListView);
        if (scrollViewer is null)
        {
            return new BenchmarkScrollMetrics(steps, 0, 0, 0, 0, 0, 0, 0, 0, 0, []);
        }

        scrollViewer.ChangeView(null, 0, null, disableAnimation: true);
        await WaitForNextRenderAsync();

        List<double> intervals = new(steps + 16);
        long lastFrameTs = Stopwatch.GetTimestamp();
        long startTs = lastFrameTs;

        void OnRendering(object? sender, object e)
        {
            long now = Stopwatch.GetTimestamp();
            double deltaMs = (now - lastFrameTs) * 1000.0 / Stopwatch.Frequency;
            lastFrameTs = now;
            if (deltaMs > 0.1 && deltaMs < 5000)
            {
                intervals.Add(Math.Round(deltaMs, 3));
            }
        }

        CompositionTarget.Rendering += OnRendering;
        try
        {
            double maxOffset = Math.Max(scrollViewer.ScrollableHeight, 1);
            for (int step = 1; step <= steps; step++)
            {
                double fraction = step <= steps / 2
                    ? (double)step / (steps / 2.0)
                    : 1.0 - (double)(step - steps / 2) / Math.Max(1.0, steps - steps / 2.0);
                scrollViewer.ChangeView(null, maxOffset * Math.Clamp(fraction, 0, 1), null, disableAnimation: true);
                await WaitForNextRenderAsync();
            }
        }
        finally
        {
            CompositionTarget.Rendering -= OnRendering;
        }

        double totalMs = (Stopwatch.GetTimestamp() - startTs) * 1000.0 / Stopwatch.Frequency;
        if (intervals.Count == 0)
        {
            return new BenchmarkScrollMetrics(steps, 0, Math.Round(totalMs, 2), 0, 0, 0, 0, 0, 0, 0, []);
        }

        double[] sorted = intervals.OrderBy(v => v).ToArray();
        double mean = sorted.Average();
        double p50 = Percentile(sorted, 0.50);
        double p95 = Percentile(sorted, 0.95);
        double p99 = Percentile(sorted, 0.99);
        double max = sorted[^1];
        int over16 = sorted.Count(v => v > 16.67);
        int over33 = sorted.Count(v => v > 33.33);

        return new BenchmarkScrollMetrics(
            Steps: steps,
            FramesRecorded: intervals.Count,
            TotalDurationMs: Math.Round(totalMs, 2),
            MeanFrameMs: Math.Round(mean, 2),
            P50FrameMs: Math.Round(p50, 2),
            P95FrameMs: Math.Round(p95, 2),
            P99FrameMs: Math.Round(p99, 2),
            MaxFrameMs: Math.Round(max, 2),
            FramesOver16Ms: over16,
            FramesOver33Ms: over33,
            FrameIntervalsMs: intervals.ToArray());
    }

    private async Task<string[]> StartBenchmarkDownloadsAsync(string url, int count)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            throw new ArgumentException("Download URL is required.", nameof(url));
        }

        count = Math.Clamp(count, 1, 16);
        if (!_aria2EngineHost.IsRunning)
        {
            await EnsureAria2StartedAsync();
        }

        List<string> gids = new(count);
        string saveDir = _settingsPageViewModel.DownloadSettings.DownloadDirectory;
        int splits = _settingsPageViewModel.DownloadSettings.SplitCount;
        for (int i = 0; i < count; i++)
        {
            string filename = $"bench-dl-{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}-{i}.bin";
            DownloadTask task = await _downloadCoordinator.AddDownloadAsync(url, filename, saveDir, splits);
            gids.Add(task.Gid);
        }

        ApplyTaskFilter(_currentTaskFilter);
        UpdateDashboard();
        return gids.ToArray();
    }

    private static ScrollViewer? FindDescendantScrollViewer(DependencyObject? root)
    {
        if (root is null)
        {
            return null;
        }

        if (root is ScrollViewer sv)
        {
            return sv;
        }

        int childCount = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < childCount; i++)
        {
            ScrollViewer? found = FindDescendantScrollViewer(VisualTreeHelper.GetChild(root, i));
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }

    private static double Percentile(double[] sorted, double p)
    {
        if (sorted.Length == 0)
        {
            return 0;
        }

        double idx = (sorted.Length - 1) * p;
        int lo = (int)Math.Floor(idx);
        int hi = (int)Math.Ceiling(idx);
        if (lo == hi)
        {
            return sorted[lo];
        }

        return sorted[lo] + (sorted[hi] - sorted[lo]) * (idx - lo);
    }
}
