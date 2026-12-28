using Microsoft.UI.Xaml.Controls;
using OmniDown.Dialogs;
using OmniDown.Models;
using OmniDown.Services.Rpc;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using Windows.Globalization;

namespace OmniDown.Services.Preview;

internal sealed record PreviewNotificationSeed(
    string Message,
    InfoBarSeverity Severity,
    TimeSpan Age);

internal sealed class PreviewSimulationState
{
    public long BaseDownloadSpeed { get; set; }
    public long BaseUploadSpeed { get; set; }
    public double PhaseOffset { get; init; }
}

internal static class PreviewDataProvider
{
    internal static bool IsChineseUi()
    {
        try
        {
            string overrideLang = ApplicationLanguages.PrimaryLanguageOverride;
            if (!string.IsNullOrWhiteSpace(overrideLang))
            {
                return overrideLang.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
            }
        }
        catch
        {
        }

        return CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("zh", StringComparison.OrdinalIgnoreCase);
    }

    internal static (List<DownloadTask> Tasks, Dictionary<string, PreviewSimulationState> SimulationStates, List<PreviewNotificationSeed> Notifications) CreateDataset(string saveDirectory)
    {
        bool zh = IsChineseUi();
        string baseDir = string.IsNullOrWhiteSpace(saveDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads")
            : saveDirectory;
        DateTimeOffset now = DateTimeOffset.Now;

        List<DownloadTask> tasks = [];
        Dictionary<string, PreviewSimulationState> states = new(StringComparer.OrdinalIgnoreCase);

        void AddTask(DownloadTask task, long baseDown = 0, long baseUp = 0, double phase = 0)
        {
            tasks.Add(task);
            states[task.Gid] = new PreviewSimulationState
            {
                BaseDownloadSpeed = baseDown,
                BaseUploadSpeed = baseUp,
                PhaseOffset = phase
            };
        }

        // 1. High-speed multi-segment HTTP download (Apps / .exe)
        const long httpTotal = 1_420_000_000L; // ~1.32 GB
        const long httpDone = 965_600_000L;    // 68%
        string httpName = "WindowsAppSDK-2.7.2-Developer-Pack-x64.exe";
        string httpPath = Path.Combine(baseDir, httpName);
        AddTask(new DownloadTask
        {
            Gid = "prev000000000001",
            Name = httpName,
            SourceUri = "https://download.microsoft.com/download/winappsdk/2.7.2/WindowsAppSDK-2.7.2-Developer-Pack-x64.exe",
            SaveDirectory = baseDir,
            LocalFilePath = httpPath,
            Status = "Downloading",
            Progress = 68.0,
            CompletedLength = httpDone,
            TotalLength = httpTotal,
            DownloadSpeed = 38_400_000L,
            UploadSpeed = 0,
            IsPeerTransfer = false,
            IsAria2SessionAttached = false,
            DetailConnections = "16",
            DetailFiles = new Aria2FileStatus[]
            {
                new Aria2FileStatus
                {
                    Index = "1",
                    Path = httpPath,
                    Length = httpTotal.ToString(CultureInfo.InvariantCulture),
                    CompletedLength = httpDone.ToString(CultureInfo.InvariantCulture),
                    Selected = "true",
                    Uris = new Aria2UriStatus[]
                    {
                        new Aria2UriStatus { Uri = "https://download.microsoft.com/download/winappsdk/2.7.2/WindowsAppSDK-2.7.2-Developer-Pack-x64.exe", Status = "used" },
                        new Aria2UriStatus { Uri = "https://cdn-mirror.omnidown.app/winappsdk/2.7.2/WindowsAppSDK-2.7.2-Developer-Pack-x64.exe", Status = "used" },
                        new Aria2UriStatus { Uri = "https://edge-backup.omnidown.app/winappsdk/2.7.2/WindowsAppSDK-2.7.2-Developer-Pack-x64.exe", Status = "waiting" }
                    }
                }
            },
            CreatedAt = now.AddMinutes(-2)
        }, baseDown: 38_400_000L, phase: 0.4);

        // 2. BitTorrent multi-file active download (Folders / BT Peer Transfer, dual Up/Down speeds)
        const long btIsoTotal = 4_850_000_000L;
        const long btIsoDone = 2_134_000_000L;
        const long btSumTotal = 4_096L;
        const long btReadmeTotal = 12_288L;
        long btTotal = btIsoTotal + btSumTotal + btReadmeTotal;
        long btDone = btIsoDone + btSumTotal + btReadmeTotal;
        string btFolder = Path.Combine(baseDir, "ubuntu-25.04-desktop-amd64");
        AddTask(new DownloadTask
        {
            Gid = "prev000000000002",
            Name = "ubuntu-25.04-desktop-amd64",
            SourceUri = "magnet:?xt=urn:btih:9f4a8e2c7b1d60345e8a2c91f4d3b7e6a1c82d40&dn=ubuntu-25.04-desktop-amd64",
            SaveDirectory = baseDir,
            LocalFilePath = btFolder,
            Status = "Downloading",
            Progress = Math.Round(btDone * 100.0 / btTotal, 1),
            CompletedLength = btDone,
            TotalLength = btTotal,
            DownloadSpeed = 24_600_000L,
            UploadSpeed = 3_850_000L,
            IsPeerTransfer = true,
            IsBtRuntimeActive = true,
            BtUploadedBytes = 612_000_000L,
            BtPieceCount = 2425,
            IsAria2SessionAttached = false,
            DetailConnections = "42",
            BitTorrentDetails = new Aria2BtDetails(
                State: "downloading",
                FileSelectionState: "selected",
                Peers: "42",
                Seeds: "18",
                SeedingTime: "0",
                Availability: "100%",
                CurrentTracker: "udp://tracker.opentrackr.org:1337/announce",
                AnnounceList:
                [
                    ["udp://tracker.opentrackr.org:1337/announce"],
                    ["https://torrent.ubuntu.com/announce"],
                    ["udp://open.stealth.si:80/announce"]
                ],
                WebSeeds: ["https://releases.ubuntu.com/25.04/ubuntu-25.04-desktop-amd64.iso"]),
            DetailFiles = new Aria2FileStatus[]
            {
                new Aria2FileStatus
                {
                    Index = "1",
                    Path = Path.Combine(btFolder, "ubuntu-25.04-desktop-amd64.iso"),
                    Length = btIsoTotal.ToString(CultureInfo.InvariantCulture),
                    CompletedLength = btIsoDone.ToString(CultureInfo.InvariantCulture),
                    Selected = "true",
                    Priority = "high"
                },
                new Aria2FileStatus
                {
                    Index = "2",
                    Path = Path.Combine(btFolder, "SHA256SUMS"),
                    Length = btSumTotal.ToString(CultureInfo.InvariantCulture),
                    CompletedLength = btSumTotal.ToString(CultureInfo.InvariantCulture),
                    Selected = "true",
                    Priority = "normal"
                },
                new Aria2FileStatus
                {
                    Index = "3",
                    Path = Path.Combine(btFolder, "README.md"),
                    Length = btReadmeTotal.ToString(CultureInfo.InvariantCulture),
                    CompletedLength = btReadmeTotal.ToString(CultureInfo.InvariantCulture),
                    Selected = "true",
                    Priority = "normal"
                }
            },
            CreatedAt = now.AddMinutes(-5)
        }, baseDown: 24_600_000L, baseUp: 3_850_000L, phase: 1.7);

        // 3. HLS Live Stream Recording (Videos / .mp4, indeterminate progress, live HH:MM:SS duration, Finish recording button)
        string liveName = zh
            ? "Bilibili 直播录制 - Windows 11 Fluent 设计沙龙.mp4"
            : "Live Stream Capture - Fluent Design Workshop.mp4";
        string livePath = Path.Combine(baseDir, liveName);
        AddTask(new DownloadTask
        {
            Gid = "prev000000000003",
            Name = liveName,
            SourceUri = "https://live.bilibili.com/4750449",
            SaveDirectory = baseDir,
            LocalFilePath = livePath,
            Status = "Downloading",
            MediaIsLive = true,
            MediaState = "recording",
            MediaCompletedDurationMs = (24 * 60 + 18) * 1000L, // 00:24:18
            Progress = 0,
            CompletedLength = 1_340_000_000L,
            TotalLength = 0,
            DownloadSpeed = 1_850_000L,
            UploadSpeed = 0,
            IsPeerTransfer = false,
            IsAria2SessionAttached = false,
            DetailConnections = "4",
            MediaDetails = new DownloadMediaDetails(
                Protocol: "HLS",
                Format: "MP4",
                Tracks: new Aria2MediaTrack[]
                {
                    new Aria2MediaTrack { Id = "v0", Type = "video", Width = "1920", Height = "1080", FrameRate = "60", Codec = "avc1.64002a", Bandwidth = "6200000", Selected = "true" },
                    new Aria2MediaTrack { Id = "a0", Type = "audio", Language = zh ? "zh" : "en", Codec = "mp4a.40.2", Bandwidth = "192000", Selected = "true" }
                }),
            DetailFiles = new Aria2FileStatus[]
            {
                new Aria2FileStatus
                {
                    Index = "1",
                    Path = livePath,
                    Length = "0",
                    CompletedLength = "1340000000",
                    Selected = "true"
                }
            },
            CreatedAt = now.AddMinutes(-24)
        }, baseDown: 1_850_000L, phase: 2.8);

        // 4. DASH 4K HDR Media VOD Download (Videos / .mkv)
        const long vodTotal = 3_620_000_000L;
        const long vodDone = 2_932_200_000L; // 81%
        string vodName = "Blender-Open-Movie-4K-HDR-Demo.mkv";
        string vodPath = Path.Combine(baseDir, vodName);
        AddTask(new DownloadTask
        {
            Gid = "prev000000000004",
            Name = vodName,
            SourceUri = "https://studio.blender.org/streams/charge-4k-hdr/manifest.mpd",
            SaveDirectory = baseDir,
            LocalFilePath = vodPath,
            Status = "Downloading",
            Progress = 81.0,
            CompletedLength = vodDone,
            TotalLength = vodTotal,
            DownloadSpeed = 14_200_000L,
            UploadSpeed = 0,
            IsPeerTransfer = false,
            IsAria2SessionAttached = false,
            DetailConnections = "8",
            MediaDetails = new DownloadMediaDetails(
                Protocol: "DASH",
                Format: "MKV",
                Tracks: new Aria2MediaTrack[]
                {
                    new Aria2MediaTrack { Id = "v1", Type = "video", Width = "3840", Height = "2160", FrameRate = "60", Codec = "av01.0.12M.10", Bandwidth = "18500000", Selected = "true" },
                    new Aria2MediaTrack { Id = "a1", Type = "audio", Language = "en", Codec = "opus", Bandwidth = "256000", Selected = "true" }
                }),
            DetailFiles = new Aria2FileStatus[]
            {
                new Aria2FileStatus
                {
                    Index = "1",
                    Path = vodPath,
                    Length = vodTotal.ToString(CultureInfo.InvariantCulture),
                    CompletedLength = vodDone.ToString(CultureInfo.InvariantCulture),
                    Selected = "true"
                }
            },
            CreatedAt = now.AddMinutes(-11)
        }, baseDown: 14_200_000L, phase: 3.9);

        // 5. eD2k Sharing / Seeding (Archives / .7z, Status = Sharing, Peer transfer upload)
        const long ed2kTotal = 892_000_000L;
        string ed2kName = "OmniDown-OpenSource-Assets-Pack.7z";
        string ed2kPath = Path.Combine(baseDir, ed2kName);
        AddTask(new DownloadTask
        {
            Gid = "prev000000000005",
            Name = ed2kName,
            SourceUri = $"ed2k://|file|{ed2kName}|{ed2kTotal}|A8F19E3C4B72D6105C8E31F4A92B7D01|/",
            SaveDirectory = baseDir,
            LocalFilePath = ed2kPath,
            Status = "Sharing",
            Progress = 100.0,
            CompletedLength = ed2kTotal,
            TotalLength = ed2kTotal,
            DownloadSpeed = 0,
            UploadSpeed = 4_200_000L,
            IsPeerTransfer = true,
            IsBtSeeder = true,
            IsAria2SessionAttached = false,
            DetailConnections = "12",
            Ed2kInfo = new Ed2kTaskInfo
            {
                Ed2kLink = $"ed2k://|file|{ed2kName}|{ed2kTotal}|A8F19E3C4B72D6105C8E31F4A92B7D01|/",
                Hash = "A8F19E3C4B72D6105C8E31F4A92B7D01",
                Name = ed2kName,
                Length = ed2kTotal.ToString(CultureInfo.InvariantCulture),
                CompletedLength = ed2kTotal.ToString(CultureInfo.InvariantCulture),
                PartHashCount = "92",
                ServerCount = "6",
                ConnectedServerCount = "3"
            },
            DetailFiles = new Aria2FileStatus[]
            {
                new Aria2FileStatus
                {
                    Index = "1",
                    Path = ed2kPath,
                    Length = ed2kTotal.ToString(CultureInfo.InvariantCulture),
                    CompletedLength = ed2kTotal.ToString(CultureInfo.InvariantCulture),
                    Selected = "true"
                }
            },
            CreatedAt = now.AddMinutes(-38)
        }, baseUp: 4_200_000L, phase: 0.9);

        // 6. Paused Download (Archives / .zip, Caution yellow styling)
        const long pausedTotal = 428_000_000L;
        const long pausedDone = 265_360_000L; // 62%
        string pausedName = "FluentUI-System-Icons-v1.1.280.zip";
        string pausedPath = Path.Combine(baseDir, pausedName);
        AddTask(new DownloadTask
        {
            Gid = "prev000000000006",
            Name = pausedName,
            SourceUri = "https://github.com/microsoft/fluentui-system-icons/archive/refs/tags/1.1.280.zip",
            SaveDirectory = baseDir,
            LocalFilePath = pausedPath,
            Status = "Paused",
            Progress = 62.0,
            CompletedLength = pausedDone,
            TotalLength = pausedTotal,
            DownloadSpeed = 0,
            UploadSpeed = 0,
            IsPeerTransfer = false,
            IsAria2SessionAttached = false,
            DetailFiles = new Aria2FileStatus[]
            {
                new Aria2FileStatus
                {
                    Index = "1",
                    Path = pausedPath,
                    Length = pausedTotal.ToString(CultureInfo.InvariantCulture),
                    CompletedLength = pausedDone.ToString(CultureInfo.InvariantCulture),
                    Selected = "true",
                    Uris = new Aria2UriStatus[]
                    {
                        new Aria2UriStatus { Uri = "https://github.com/microsoft/fluentui-system-icons/archive/refs/tags/1.1.280.zip", Status = "waiting" }
                    }
                }
            },
            CreatedAt = now.AddMinutes(-19)
        }, baseDown: 18_500_000L, phase: 2.1);

        // 7. Media Pending Track Selection (Videos / .mp4, "Choose tracks" / "选择轨道" state)
        string trackPickName = zh
            ? "Microsoft Build 2026 主题演讲 (4K HDR).mp4"
            : "Microsoft Build 2026 Keynote (4K HDR).mp4";
        string trackPickPath = Path.Combine(baseDir, trackPickName);
        AddTask(new DownloadTask
        {
            Gid = "prev000000000007",
            Name = trackPickName,
            SourceUri = "https://media.microsoft.com/build2026/keynote/master.m3u8",
            SaveDirectory = baseDir,
            LocalFilePath = trackPickPath,
            Status = "Paused",
            MediaSelectionPending = true,
            MediaState = "paused",
            Progress = 0,
            CompletedLength = 0,
            TotalLength = 2_150_000_000L,
            DownloadSpeed = 0,
            UploadSpeed = 0,
            IsPeerTransfer = false,
            IsAria2SessionAttached = false,
            MediaDetails = new DownloadMediaDetails(
                Protocol: "HLS",
                Format: "MP4",
                Tracks: new Aria2MediaTrack[]
                {
                    new Aria2MediaTrack { Id = "v2160", Type = "video", Width = "3840", Height = "2160", FrameRate = "60", Codec = "hev1.1.6.L153", Bandwidth = "16000000", Selected = "true" },
                    new Aria2MediaTrack { Id = "v1080", Type = "video", Width = "1920", Height = "1080", FrameRate = "60", Codec = "avc1.64002a", Bandwidth = "6500000", Selected = "false" },
                    new Aria2MediaTrack { Id = "a-en", Type = "audio", Language = "en", Codec = "mp4a.40.2", Bandwidth = "192000", Selected = "true" },
                    new Aria2MediaTrack { Id = "a-zh", Type = "audio", Language = "zh", Codec = "mp4a.40.2", Bandwidth = "192000", Selected = "false" }
                }),
            CreatedAt = now.AddMinutes(-14)
        }, baseDown: 22_000_000L, phase: 4.5);

        // 8. Waiting / Queued Task (Audio / .flac)
        const long waitingTotal = 684_000_000L;
        string waitingName = "Ambient-Focus-Sessions-24bit-FLAC.flac";
        string waitingPath = Path.Combine(baseDir, waitingName);
        AddTask(new DownloadTask
        {
            Gid = "prev000000000008",
            Name = waitingName,
            SourceUri = "https://cdn.omnidown.app/samples/Ambient-Focus-Sessions-24bit-FLAC.flac",
            SaveDirectory = baseDir,
            LocalFilePath = waitingPath,
            Status = "Waiting",
            Progress = 0,
            CompletedLength = 0,
            TotalLength = waitingTotal,
            DownloadSpeed = 0,
            UploadSpeed = 0,
            IsPeerTransfer = false,
            IsAria2SessionAttached = false,
            DetailFiles = new Aria2FileStatus[]
            {
                new Aria2FileStatus
                {
                    Index = "1",
                    Path = waitingPath,
                    Length = waitingTotal.ToString(CultureInfo.InvariantCulture),
                    CompletedLength = "0",
                    Selected = "true",
                    Uris = new Aria2UriStatus[]
                    {
                        new Aria2UriStatus { Uri = "https://cdn.omnidown.app/samples/Ambient-Focus-Sessions-24bit-FLAC.flac", Status = "waiting" }
                    }
                }
            },
            CreatedAt = now.AddMinutes(-8)
        }, baseDown: 16_000_000L, phase: 1.2);

        // 9. Completed — Image (Images / .png, Success green styling)
        const long imgTotal = 48_600_000L;
        string imgName = "Fluent-Wallpaper-Collection-4K.png";
        string imgPath = Path.Combine(baseDir, imgName);
        AddTask(new DownloadTask
        {
            Gid = "prev000000000009",
            Name = imgName,
            SourceUri = "https://assets.omnidown.app/wallpapers/Fluent-Wallpaper-Collection-4K.png",
            SaveDirectory = baseDir,
            LocalFilePath = imgPath,
            Status = "Completed",
            Progress = 100.0,
            CompletedLength = imgTotal,
            TotalLength = imgTotal,
            DownloadSpeed = 0,
            UploadSpeed = 0,
            IsPeerTransfer = false,
            IsAria2SessionAttached = false,
            DetailFiles = new Aria2FileStatus[]
            {
                new Aria2FileStatus
                {
                    Index = "1",
                    Path = imgPath,
                    Length = imgTotal.ToString(CultureInfo.InvariantCulture),
                    CompletedLength = imgTotal.ToString(CultureInfo.InvariantCulture),
                    Selected = "true"
                }
            },
            CreatedAt = now.AddMinutes(-46)
        });

        // 10. Completed — Document (Documents / .pdf)
        const long pdfTotal = 18_400_000L;
        string pdfName = zh
            ? "WinUI 3 与 Fluent Design 设计规范.pdf"
            : "WinUI 3 Fluent Design Guidelines.pdf";
        string pdfPath = Path.Combine(baseDir, pdfName);
        AddTask(new DownloadTask
        {
            Gid = "prev000000000010",
            Name = pdfName,
            SourceUri = "https://learn.microsoft.com/windows/apps/design/winui3-fluent-guidelines.pdf",
            SaveDirectory = baseDir,
            LocalFilePath = pdfPath,
            Status = "Completed",
            Progress = 100.0,
            CompletedLength = pdfTotal,
            TotalLength = pdfTotal,
            DownloadSpeed = 0,
            UploadSpeed = 0,
            IsPeerTransfer = false,
            IsAria2SessionAttached = false,
            DetailFiles = new Aria2FileStatus[]
            {
                new Aria2FileStatus
                {
                    Index = "1",
                    Path = pdfPath,
                    Length = pdfTotal.ToString(CultureInfo.InvariantCulture),
                    CompletedLength = pdfTotal.ToString(CultureInfo.InvariantCulture),
                    Selected = "true"
                }
            },
            CreatedAt = now.AddHours(-1)
        });

        // 11. Completed — App Installer (Apps / .msix)
        const long msixTotal = 74_200_000L;
        string msixName = "OmniDown-0.3.2-x64.msix";
        string msixPath = Path.Combine(baseDir, msixName);
        AddTask(new DownloadTask
        {
            Gid = "prev000000000011",
            Name = msixName,
            SourceUri = "https://github.com/JordanQD/OmniDown/releases/download/v0.3.2/OmniDown-0.3.2-x64.msix",
            SaveDirectory = baseDir,
            LocalFilePath = msixPath,
            Status = "Completed",
            Progress = 100.0,
            CompletedLength = msixTotal,
            TotalLength = msixTotal,
            DownloadSpeed = 0,
            UploadSpeed = 0,
            IsPeerTransfer = false,
            IsAria2SessionAttached = false,
            DetailFiles = new Aria2FileStatus[]
            {
                new Aria2FileStatus
                {
                    Index = "1",
                    Path = msixPath,
                    Length = msixTotal.ToString(CultureInfo.InvariantCulture),
                    CompletedLength = msixTotal.ToString(CultureInfo.InvariantCulture),
                    Selected = "true"
                }
            },
            CreatedAt = now.AddHours(-2)
        });

        // 12. Error / Recoverable Task (Other / .bin, Critical red styling, Recover action)
        const long errTotal = 1_120_000_000L;
        const long errDone = 414_400_000L; // 37%
        string errName = "nightly-build-20261228-symbols.bin";
        string errPath = Path.Combine(baseDir, errName);
        AddTask(new DownloadTask
        {
            Gid = "prev000000000012",
            Name = errName,
            SourceUri = "https://artifacts.example.org/nightly/20261228/symbols.bin",
            SaveDirectory = baseDir,
            LocalFilePath = errPath,
            Status = "Error",
            ErrorCode = "2",
            ErrorMessage = zh ? "连接超时，点击恢复重试。" : "Connection timed out. Click Recover to retry.",
            Progress = 37.0,
            CompletedLength = errDone,
            TotalLength = errTotal,
            DownloadSpeed = 0,
            UploadSpeed = 0,
            IsPeerTransfer = false,
            IsAria2SessionAttached = false,
            DetailFiles = new Aria2FileStatus[]
            {
                new Aria2FileStatus
                {
                    Index = "1",
                    Path = errPath,
                    Length = errTotal.ToString(CultureInfo.InvariantCulture),
                    CompletedLength = errDone.ToString(CultureInfo.InvariantCulture),
                    Selected = "true",
                    Uris = new Aria2UriStatus[]
                    {
                        new Aria2UriStatus { Uri = "https://artifacts.example.org/nightly/20261228/symbols.bin", Status = "waiting" }
                    }
                }
            },
            CreatedAt = now.AddMinutes(-32)
        }, baseDown: 19_200_000L, phase: 5.1);

        List<PreviewNotificationSeed> notifications = zh
            ?
            [
                new("已完成下载：OmniDown-0.3.2-x64.msix", InfoBarSeverity.Success, TimeSpan.FromMinutes(3)),
                new("已通过浏览器扩展接管流媒体录制任务", InfoBarSeverity.Informational, TimeSpan.FromMinutes(24)),
                new("nightly-build-20261228-symbols.bin 连接超时，可一键恢复", InfoBarSeverity.Warning, TimeSpan.FromMinutes(31))
            ]
            :
            [
                new("Download completed: OmniDown-0.3.2-x64.msix", InfoBarSeverity.Success, TimeSpan.FromMinutes(3)),
                new("Browser extension handed off live media recording task", InfoBarSeverity.Informational, TimeSpan.FromMinutes(24)),
                new("nightly-build-20261228-symbols.bin timed out; ready to recover", InfoBarSeverity.Warning, TimeSpan.FromMinutes(31))
            ];

        return (tasks, states, notifications);
    }

    internal static (long GlobalDownloadSpeed, long GlobalUploadSpeed) TickSimulation(
        ObservableCollection<DownloadTask> tasks,
        Dictionary<string, PreviewSimulationState> states,
        int tickCount,
        long downloadLimitBytesPerSecond,
        long uploadLimitBytesPerSecond)
    {
        long totalDown = 0;
        long totalUp = 0;

        foreach (DownloadTask task in tasks)
        {
            if (!states.TryGetValue(task.Gid, out PreviewSimulationState? state))
            {
                continue;
            }

            if (task.Status.Equals("Downloading", StringComparison.OrdinalIgnoreCase))
            {
                double wave = 1.0 + 0.12 * Math.Sin(tickCount * 0.45 + state.PhaseOffset)
                                  + 0.05 * Math.Cos(tickCount * 1.15 + state.PhaseOffset * 1.7);
                long baseDown = state.BaseDownloadSpeed > 0 ? state.BaseDownloadSpeed : 12_500_000L;
                long downSpeed = Math.Max(256_000L, (long)(baseDown * wave));

                if (task.MediaIsLive)
                {
                    if (string.Equals(task.MediaState, "recording", StringComparison.OrdinalIgnoreCase))
                    {
                        task.DownloadSpeed = downSpeed;
                        task.CompletedLength += downSpeed;
                        task.MediaCompletedDurationMs += 1000;
                        totalDown += downSpeed;
                    }
                    else
                    {
                        task.DownloadSpeed = 0;
                    }
                }
                else
                {
                    task.DownloadSpeed = downSpeed;
                    long nextCompleted = task.CompletedLength + downSpeed;
                    if (task.TotalLength > 0 && nextCompleted >= task.TotalLength)
                    {
                        task.CompletedLength = task.TotalLength;
                        task.Progress = 100.0;
                        task.DownloadSpeed = 0;
                        if (task.IsPeerTransfer)
                        {
                            task.Status = "Sharing";
                            task.IsBtSeeder = true;
                        }
                        else
                        {
                            task.UploadSpeed = 0;
                            task.Status = "Completed";
                        }
                    }
                    else
                    {
                        task.CompletedLength = nextCompleted;
                        if (task.TotalLength > 0)
                        {
                            task.Progress = Math.Clamp(nextCompleted * 100.0 / task.TotalLength, 0, 99.9);
                        }

                        totalDown += downSpeed;
                    }
                }

                if (task.IsPeerTransfer && state.BaseUploadSpeed > 0 &&
                    task.Status.Equals("Downloading", StringComparison.OrdinalIgnoreCase))
                {
                    double upWave = 1.0 + 0.16 * Math.Cos(tickCount * 0.6 + state.PhaseOffset);
                    long upSpeed = Math.Max(128_000L, (long)(state.BaseUploadSpeed * upWave));
                    task.UploadSpeed = upSpeed;
                    task.BtUploadedBytes += upSpeed;
                    totalUp += upSpeed;
                }
            }
            else if (task.Status.Equals("Sharing", StringComparison.OrdinalIgnoreCase))
            {
                double upWave = 1.0 + 0.15 * Math.Sin(tickCount * 0.5 + state.PhaseOffset);
                long baseUp = state.BaseUploadSpeed > 0 ? state.BaseUploadSpeed : 3_200_000L;
                long upSpeed = Math.Max(128_000L, (long)(baseUp * upWave));
                task.DownloadSpeed = 0;
                task.UploadSpeed = upSpeed;
                task.BtUploadedBytes += upSpeed;
                totalUp += upSpeed;
            }
            else
            {
                if (task.DownloadSpeed != 0) task.DownloadSpeed = 0;
                if (task.UploadSpeed != 0) task.UploadSpeed = 0;
            }
        }

        if (downloadLimitBytesPerSecond > 0 && totalDown > downloadLimitBytesPerSecond)
        {
            double ratio = (double)downloadLimitBytesPerSecond / totalDown;
            totalDown = 0;
            foreach (DownloadTask task in tasks)
            {
                if (task.DownloadSpeed > 0)
                {
                    long capped = Math.Max(64_000L, (long)(task.DownloadSpeed * ratio));
                    task.DownloadSpeed = capped;
                    totalDown += capped;
                }
            }
        }

        if (uploadLimitBytesPerSecond > 0 && totalUp > uploadLimitBytesPerSecond)
        {
            double ratio = (double)uploadLimitBytesPerSecond / totalUp;
            totalUp = 0;
            foreach (DownloadTask task in tasks)
            {
                if (task.UploadSpeed > 0)
                {
                    long capped = Math.Max(32_000L, (long)(task.UploadSpeed * ratio));
                    task.UploadSpeed = capped;
                    totalUp += capped;
                }
            }
        }

        return (totalDown, totalUp);
    }

    internal static Aria2MediaStatus CreatePreviewMediaStatus(string source, string protocol)
    {
        bool isLive = source.Contains("live", StringComparison.OrdinalIgnoreCase);
        bool zh = IsChineseUi();
        return new Aria2MediaStatus
        {
            Protocol = protocol.ToUpperInvariant(),
            State = "awaiting-selection",
            Live = isLive ? "true" : "false",
            Duration = isLive ? "0" : "5420000",
            Tracks = new Aria2MediaTrack[]
            {
                new Aria2MediaTrack { Id = "v2160", Type = "video", Width = "3840", Height = "2160", FrameRate = "60", Codec = "hev1.1.6.L153", Bandwidth = "18500000", Selected = "true" },
                new Aria2MediaTrack { Id = "v1080", Type = "video", Width = "1920", Height = "1080", FrameRate = "60", Codec = "avc1.64002a", Bandwidth = "6800000", Selected = "false" },
                new Aria2MediaTrack { Id = "v720", Type = "video", Width = "1280", Height = "720", FrameRate = "30", Codec = "avc1.4d401f", Bandwidth = "2800000", Selected = "false" },
                new Aria2MediaTrack { Id = "a-main", Type = "audio", Language = zh ? "zh" : "en", Codec = "mp4a.40.2", Bandwidth = "256000", Selected = "true" },
                new Aria2MediaTrack { Id = "a-alt", Type = "audio", Language = zh ? "en" : "zh", Codec = "mp4a.40.2", Bandwidth = "192000", Selected = "false" },
                new Aria2MediaTrack { Id = "s-zh", Type = "subtitle", Language = "zh-Hans", Codec = "webvtt", Selected = zh ? "true" : "false" },
                new Aria2MediaTrack { Id = "s-en", Type = "subtitle", Language = "en", Codec = "webvtt", Selected = zh ? "false" : "true" }
            }
        };
    }

    internal static NewDownloadTorrentSelection CreatePreviewTorrentSelection()
    {
        TorrentFileEntry[] files =
        [
            new TorrentFileEntry { Index = 1, Path = "Godot_v4.4-stable_win64.exe.zip", Length = 118_500_000L, IsSelected = true },
            new TorrentFileEntry { Index = 2, Path = "Godot_v4.4-stable_export_templates.tpz", Length = 886_400_000L, IsSelected = true },
            new TorrentFileEntry { Index = 3, Path = "Demos/3D-Platformer-Showcase-Project.zip", Length = 448_200_000L, IsSelected = true },
            new TorrentFileEntry { Index = 4, Path = "Docs/Godot-4.4-Offline-Documentation.pdf", Length = 39_800_000L, IsSelected = false },
            new TorrentFileEntry { Index = 5, Path = "SHA512SUMS.txt", Length = 4_096L, IsSelected = true }
        ];

        TorrentMetadata metadata = new("Godot_v4.4-stable_FullPack", files);
        return new NewDownloadTorrentSelection(
            Path: @"C:\Users\Public\Downloads\Godot_v4.4-stable_FullPack.torrent",
            DisplayName: "Godot_v4.4-stable_FullPack.torrent",
            Bytes: [0x64, 0x38, 0x3A, 0x61, 0x6E, 0x6E, 0x6F, 0x75, 0x6E, 0x63, 0x65, 0x30, 0x3A, 0x65],
            Metadata: metadata);
    }

    internal static (DownloadTask Task, PreviewSimulationState State) CreatePreviewTaskFromTorrent(
        NewDownloadTorrentSelection torrent,
        IReadOnlyList<int> selectedIndexes,
        string saveDirectory)
    {
        string gid = $"prev{Guid.NewGuid():N}"[..16];
        string baseDir = string.IsNullOrWhiteSpace(saveDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads")
            : saveDirectory;
        HashSet<int> selectedSet = selectedIndexes.Count == 0
            ? torrent.Metadata.Files.Select(f => f.Index).ToHashSet()
            : selectedIndexes.ToHashSet();

        long totalSelected = torrent.Metadata.Files
            .Where(f => selectedSet.Contains(f.Index))
            .Sum(f => f.Length);
        if (totalSelected <= 0)
        {
            totalSelected = 512_000_000L;
        }

        string folderPath = Path.Combine(baseDir, torrent.Metadata.Name);
        Aria2FileStatus[] detailFiles = torrent.Metadata.Files
            .Select(f => new Aria2FileStatus
            {
                Index = f.Index.ToString(CultureInfo.InvariantCulture),
                Path = Path.Combine(folderPath, f.Path),
                Length = f.Length.ToString(CultureInfo.InvariantCulture),
                CompletedLength = "0",
                Selected = selectedSet.Contains(f.Index) ? "true" : "false",
                Priority = selectedSet.Contains(f.Index) ? "normal" : "off"
            })
            .ToArray();

        DownloadTask task = new()
        {
            Gid = gid,
            Name = torrent.Metadata.Name,
            SourceUri = $"magnet:?xt=urn:btih:{Guid.NewGuid():N}&dn={Uri.EscapeDataString(torrent.Metadata.Name)}",
            SaveDirectory = baseDir,
            LocalFilePath = folderPath,
            Status = "Downloading",
            Progress = 0.5,
            CompletedLength = Math.Min(totalSelected / 100, 4_000_000L),
            TotalLength = totalSelected,
            DownloadSpeed = 26_800_000L,
            UploadSpeed = 2_400_000L,
            IsPeerTransfer = true,
            IsBtRuntimeActive = true,
            BtPieceCount = 1280,
            IsAria2SessionAttached = false,
            DetailConnections = "28",
            BitTorrentDetails = new Aria2BtDetails(
                State: "downloading",
                FileSelectionState: "selected",
                Peers: "28",
                Seeds: "14",
                SeedingTime: "0",
                Availability: "100%",
                CurrentTracker: "udp://tracker.opentrackr.org:1337/announce",
                AnnounceList:
                [
                    ["udp://tracker.opentrackr.org:1337/announce"],
                    ["udp://open.stealth.si:80/announce"]
                ],
                WebSeeds: []),
            DetailFiles = detailFiles,
            CreatedAt = DateTimeOffset.Now
        };

        return (task, new PreviewSimulationState
        {
            BaseDownloadSpeed = 26_800_000L,
            BaseUploadSpeed = 2_400_000L,
            PhaseOffset = Random.Shared.NextDouble() * 6.0
        });
    }

    internal static (DownloadTask Task, PreviewSimulationState State) CreatePreviewTaskFromLink(
        string sourceUri,
        string requestedName,
        string saveDirectory,
        int splitCount,
        Aria2MediaStatus? mediaStatus = null,
        string? mediaFormat = null)
    {
        string gid = $"prev{Guid.NewGuid():N}"[..16];
        string baseDir = string.IsNullOrWhiteSpace(saveDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads")
            : saveDirectory;

        bool isMagnet = sourceUri.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase);
        bool isEd2k = sourceUri.StartsWith("ed2k://", StringComparison.OrdinalIgnoreCase);
        bool isMedia = mediaStatus is not null;
        bool isLive = mediaStatus?.IsLive == true;

        string name = !string.IsNullOrWhiteSpace(requestedName)
            ? requestedName.Trim()
            : InferPreviewTaskName(sourceUri, isMedia, isLive, mediaFormat);

        if (isMedia && !string.IsNullOrWhiteSpace(mediaFormat))
        {
            string ext = "." + mediaFormat.Trim().TrimStart('.').ToLowerInvariant();
            if (!name.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
            {
                name = Path.ChangeExtension(name, ext);
            }
        }

        string filePath = Path.Combine(baseDir, name);
        long totalLength = isLive ? 0 : InferPreviewFileSize(name, isMagnet, isEd2k, isMedia);
        long baseDown = isLive ? 2_100_000L : isMagnet ? 21_500_000L : isMedia ? 16_400_000L : 32_600_000L;
        long baseUp = (isMagnet || isEd2k) ? 2_800_000L : 0;

        DownloadTask task = new()
        {
            Gid = gid,
            Name = name,
            SourceUri = sourceUri,
            SaveDirectory = baseDir,
            LocalFilePath = filePath,
            Status = "Downloading",
            Progress = isLive ? 0 : 1.0,
            CompletedLength = isLive ? 2_400_000L : totalLength / 100,
            TotalLength = totalLength,
            DownloadSpeed = baseDown,
            UploadSpeed = baseUp,
            IsPeerTransfer = isMagnet || isEd2k,
            IsBtRuntimeActive = isMagnet,
            MediaIsLive = isLive,
            MediaState = isLive ? "recording" : (isMedia ? "downloading" : string.Empty),
            MediaCompletedDurationMs = isLive ? 1000L : 0,
            IsAria2SessionAttached = false,
            DetailConnections = Math.Clamp(splitCount, 1, 64).ToString(CultureInfo.InvariantCulture),
            MediaDetails = mediaStatus is not null
                ? new DownloadMediaDetails(
                    Protocol: string.IsNullOrWhiteSpace(mediaStatus.Protocol) ? "HLS" : mediaStatus.Protocol,
                    Format: string.IsNullOrWhiteSpace(mediaFormat) ? "MP4" : mediaFormat.ToUpperInvariant(),
                    Tracks: mediaStatus.Tracks)
                : null,
            DetailFiles = new Aria2FileStatus[]
            {
                new Aria2FileStatus
                {
                    Index = "1",
                    Path = filePath,
                    Length = totalLength.ToString(CultureInfo.InvariantCulture),
                    CompletedLength = (isLive ? 2_400_000L : totalLength / 100).ToString(CultureInfo.InvariantCulture),
                    Selected = "true",
                    Uris = isMagnet || isEd2k
                        ? Array.Empty<Aria2UriStatus>()
                        : new Aria2UriStatus[] { new Aria2UriStatus { Uri = sourceUri, Status = "used" } }
                }
            },
            CreatedAt = DateTimeOffset.Now
        };

        return (task, new PreviewSimulationState
        {
            BaseDownloadSpeed = baseDown,
            BaseUploadSpeed = baseUp,
            PhaseOffset = Random.Shared.NextDouble() * 6.0
        });
    }

    private static string InferPreviewTaskName(string sourceUri, bool isMedia, bool isLive, string? mediaFormat)
    {
        if (sourceUri.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase))
        {
            int dnIdx = sourceUri.IndexOf("dn=", StringComparison.OrdinalIgnoreCase);
            if (dnIdx >= 0)
            {
                string raw = sourceUri[(dnIdx + 3)..];
                int amp = raw.IndexOf('&');
                if (amp >= 0) raw = raw[..amp];
                string decoded = Uri.UnescapeDataString(raw.Replace('+', ' ')).Trim();
                if (!string.IsNullOrWhiteSpace(decoded)) return decoded;
            }

            return "Magnet-Package-Preview";
        }

        if (sourceUri.StartsWith("ed2k://", StringComparison.OrdinalIgnoreCase))
        {
            string[] parts = sourceUri.Split('|');
            if (parts.Length >= 3 && !string.IsNullOrWhiteSpace(parts[2]))
            {
                return Uri.UnescapeDataString(parts[2]);
            }

            return "eD2k-Archive-Preview.7z";
        }

        if (Uri.TryCreate(sourceUri, UriKind.Absolute, out Uri? uri))
        {
            string seg = Path.GetFileName(Uri.UnescapeDataString(uri.AbsolutePath));
            if (isMedia)
            {
                string ext = "." + (string.IsNullOrWhiteSpace(mediaFormat) ? "mp4" : mediaFormat.Trim().TrimStart('.').ToLowerInvariant());
                if (isLive)
                {
                    return (IsChineseUi() ? "直播录制 - " : "Live Capture - ") +
                           (string.IsNullOrWhiteSpace(seg) ? "Stream" : Path.GetFileNameWithoutExtension(seg)) + ext;
                }

                string stem = string.IsNullOrWhiteSpace(seg) || seg.Equals("master.m3u8", StringComparison.OrdinalIgnoreCase) || seg.Equals("manifest.mpd", StringComparison.OrdinalIgnoreCase)
                    ? (IsChineseUi() ? "流媒体视频演示 (4K)" : "Streaming Media Demo (4K)")
                    : Path.GetFileNameWithoutExtension(seg);
                return stem + ext;
            }

            if (!string.IsNullOrWhiteSpace(seg) && seg.Contains('.'))
            {
                return seg;
            }
        }

        return isMedia ? "Media-Stream-Preview.mp4" : "OmniDown-Preview-Download.zip";
    }

    private static long InferPreviewFileSize(string name, bool isMagnet, bool isEd2k, bool isMedia)
    {
        if (isMagnet) return 2_680_000_000L;
        if (isEd2k) return 940_000_000L;
        if (isMedia) return 1_850_000_000L;

        return Path.GetExtension(name).ToLowerInvariant() switch
        {
            ".iso" or ".img" => 4_250_000_000L,
            ".mp4" or ".mkv" or ".mov" => 1_620_000_000L,
            ".exe" or ".msi" or ".msix" => 365_000_000L,
            ".zip" or ".7z" or ".rar" or ".tar" or ".gz" => 640_000_000L,
            ".flac" or ".wav" => 480_000_000L,
            ".pdf" or ".docx" => 42_000_000L,
            ".png" or ".jpg" or ".webp" => 24_000_000L,
            _ => 520_000_000L
        };
    }
}
