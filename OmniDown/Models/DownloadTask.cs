namespace OmniDown.Models;

using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using OmniDown.Services.Localization;
using OmniDown.Services.Rpc;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;

internal sealed record DownloadMediaDetails(string Protocol, string Format, IReadOnlyList<Aria2MediaTrack> Tracks)
{
    internal static string GetOutputFormat(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".mp4" => "MP4",
        ".mkv" => "MKV",
        ".vtt" => "VTT",
        _ => string.Empty
    };
}

public sealed class DownloadTask : INotifyPropertyChanged
{
    internal IReadOnlyList<Aria2FileStatus> DetailFiles { get; set; } = [];
    internal string DetailConnections { get; set; } = string.Empty;
    internal IReadOnlyList<Aria2FileStatus>? ArchivedFiles { get; set; }
    internal Aria2BtDetails? BitTorrentDetails { get; set; }
    internal bool IsBtRuntimeActive { get; set; }
    internal bool IsBtSeeder { get; set; }
    internal long BtUploadedBytes { get; set; }
    internal int BtPieceCount { get; set; }
    internal DownloadMediaDetails? MediaDetails { get; set; }

    private static readonly SolidColorBrush DefaultNameBrush = new(Colors.Black);
    private static readonly SolidColorBrush DefaultProgressBrush = new(Colors.DodgerBlue);
    private static readonly SolidColorBrush SuccessBrush = new(Colors.ForestGreen);
    private static readonly SolidColorBrush CautionBrush = new(Colors.Goldenrod);
    private static readonly SolidColorBrush CriticalBrush = new(Colors.Firebrick);
    private static readonly SolidColorBrush TransparentBrush = new(Colors.Transparent);
    private static readonly string[] SpeedUnits = ["B/s", "KB/s", "MB/s", "GB/s"];
    private static readonly string[] SizeUnits = ["B", "KB", "MB", "GB", "TB"];

    private string _gid = string.Empty;
    private string _name = string.Empty;
    private string _sourceUri = string.Empty;
    private string _saveDirectory = string.Empty;
    private string _localFilePath = string.Empty;
    private string _status = "Waiting";
    private double _progress;
    private long _completedLength;
    private long _totalLength;
    private long _downloadSpeed;
    private long _uploadSpeed;
    private string _errorCode = string.Empty;
    private string _errorMessage = string.Empty;
    private string _mediaState = string.Empty;
    private string _mediaError = string.Empty;
    private bool _mediaSelectionPending;
    private bool _mediaIsLive;
    private long _mediaCompletedDurationMs;
    private bool _isPeerTransfer;
    private bool _isMetadataTransfer;
    private bool _isAria2SessionAttached;
    private Ed2kTaskInfo? _ed2kInfo;
    private DateTimeOffset _createdAt = DateTimeOffset.Now;
    private bool _isSelected;
    private bool _isHovered;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Gid
    {
        get => _gid;
        set => SetProperty(ref _gid, value);
    }

    public string Name
    {
        get => _name;
        set => SetProperty(ref _name, value);
    }

    public string SourceUri
    {
        get => _sourceUri;
        set
        {
            if (SetProperty(ref _sourceUri, value))
            {
                OnPropertyChanged(nameof(IsEd2kTransfer));
            }
        }
    }

    public string SaveDirectory
    {
        get => _saveDirectory;
        set => SetProperty(ref _saveDirectory, value);
    }

    public string LocalFilePath
    {
        get => _localFilePath;
        set => SetProperty(ref _localFilePath, value);
    }

    public string Status
    {
        get => _status;
        set
        {
            if (SetProperty(ref _status, value))
            {
                OnPropertyChanged(nameof(StatusText));
                OnPropertyChanged(nameof(StatusDetailText));
                OnPropertyChanged(nameof(StatusBrushKey));
                OnPropertyChanged(nameof(NameBrush));
                OnPropertyChanged(nameof(StatusBrush));
                OnPropertyChanged(nameof(ProgressBrush));
                OnPropertyChanged(nameof(RemainingTimeText));
                OnPropertyChanged(nameof(IsPaused));
                OnPropertyChanged(nameof(IsError));
                OnPropertyChanged(nameof(IsOperationPending));
                OnPropertyChanged(nameof(ShowProgressNormal));
                OnPropertyChanged(nameof(ProgressText));
                OnPropertyChanged(nameof(CanFinishMedia));
                OnPropertyChanged(nameof(ToggleActionGlyph));
                OnPropertyChanged(nameof(ToggleActionText));
                OnPropertyChanged(nameof(IsSharing));
            }
        }
    }

    public string StatusText => (MediaSelectionPending, MediaIsLive, MediaState, Status.ToLowerInvariant()) switch
    {
        (true, _, _, "paused") => Strings.Get("MediaChooseTracks"),
        (true, _, "probing", _) => Strings.Get("MediaInspecting"),
        (_, _, "finalizing", "downloading") => Strings.Get("MediaFinalizing"),
        (_, true, "recording", "downloading") => Strings.Get("MediaRecording"),
        (_, true, _, "downloading") => Strings.Get("MediaRecording"),
        (_, _, _, "downloading") => Strings.Get("TaskStatusDownloading"),
        (_, _, _, "waiting") => Strings.Get("TaskStatusWaiting"),
        (_, _, _, "paused") => Strings.Get("TaskStatusPaused"),
        (_, _, _, "pausing") => Strings.Get("TaskStatusPausing"),
        (_, _, _, "resuming") => Strings.Get("TaskStatusResuming"),
        (_, _, _, "completed") => Strings.Get("TaskStatusCompleted"),
        (_, _, _, "sharing") => Strings.Get("TaskStatusSharing"),
        (_, _, _, "error") => Strings.Get("TaskStatusError"),
        (_, _, _, "removed") => Strings.Get("TaskStatusRemoved"),
        _ => Status
    };

    public string StatusDetailText => IsError
        ? !string.IsNullOrWhiteSpace(MediaError)
            ? MediaError
            : ErrorCode == "1" && !string.IsNullOrWhiteSpace(ErrorMessage)
                ? ErrorMessage
                : Aria2ErrorMessages.FormatTaskError(ErrorCode)
        : StatusText;

    public string MediaState
    {
        get => _mediaState;
        set
        {
            if (SetProperty(ref _mediaState, value))
            {
                OnPropertyChanged(nameof(StatusText));
                OnPropertyChanged(nameof(StatusDetailText));
                OnPropertyChanged(nameof(IsOperationPending));
                OnPropertyChanged(nameof(ShowProgressNormal));
                OnPropertyChanged(nameof(CanFinishMedia));
            }
        }
    }

    public bool MediaIsLive
    {
        get => _mediaIsLive;
        set
        {
            if (SetProperty(ref _mediaIsLive, value))
            {
                OnPropertyChanged(nameof(StatusText));
                OnPropertyChanged(nameof(ProgressText));
                OnPropertyChanged(nameof(IsOperationPending));
                OnPropertyChanged(nameof(ShowProgressNormal));
                OnPropertyChanged(nameof(CanFinishMedia));
            }
        }
    }

    public long MediaCompletedDurationMs
    {
        get => _mediaCompletedDurationMs;
        set
        {
            if (SetProperty(ref _mediaCompletedDurationMs, value))
            {
                OnPropertyChanged(nameof(ProgressText));
                OnPropertyChanged(nameof(CanFinishMedia));
            }
        }
    }

    public bool CanFinishMedia =>
        MediaIsLive &&
        !string.Equals(MediaState, "finalizing", StringComparison.OrdinalIgnoreCase) &&
        MediaCompletedDurationMs > 0 &&
        Status.ToLowerInvariant() is "downloading" or "paused" or "error";

    public string MediaError
    {
        get => _mediaError;
        set
        {
            if (SetProperty(ref _mediaError, value))
            {
                OnPropertyChanged(nameof(StatusDetailText));
            }
        }
    }

    public bool MediaSelectionPending
    {
        get => _mediaSelectionPending;
        set
        {
            if (SetProperty(ref _mediaSelectionPending, value))
            {
                OnPropertyChanged(nameof(StatusText));
                OnPropertyChanged(nameof(StatusDetailText));
                OnPropertyChanged(nameof(ToggleActionText));
            }
        }
    }

    public string ErrorCode
    {
        get => _errorCode;
        set
        {
            if (SetProperty(ref _errorCode, value))
            {
                OnPropertyChanged(nameof(StatusDetailText));
            }
        }
    }

    public string ErrorMessage
    {
        get => _errorMessage;
        set
        {
            if (SetProperty(ref _errorMessage, value))
            {
                OnPropertyChanged(nameof(StatusDetailText));
            }
        }
    }

    public double Progress
    {
        get => _progress;
        set
        {
            if (SetProperty(ref _progress, value))
            {
                OnPropertyChanged(nameof(ProgressText));
                OnPropertyChanged(nameof(RemainingTimeText));
            }
        }
    }

    public string ProgressText => MediaIsLive && !Status.Equals("Completed", StringComparison.OrdinalIgnoreCase)
        ? MediaCompletedDurationMs > 0 ? FormatMediaDuration(MediaCompletedDurationMs) : Strings.Get("MediaLive")
        : $"{Math.Floor(Math.Clamp(Progress, 0, 100)):0}%";

    private static string FormatMediaDuration(long milliseconds)
    {
        long totalSeconds = Math.Max(0, milliseconds / 1000);
        long hours = totalSeconds / 3600;
        long minutes = (totalSeconds % 3600) / 60;
        long seconds = totalSeconds % 60;
        return $"{hours:00}:{minutes:00}:{seconds:00}";
    }

    public string StatusBrushKey => Status.ToLowerInvariant() switch
    {
        "completed" => "Success",
        "paused" => "Caution",
        "error" => "Critical",
        _ => "Default"
    };

    public Brush NameBrush => StatusBrushKey switch
    {
        "Success" => GetResourceBrush("SystemFillColorSuccessBrush", SuccessBrush),
        "Caution" => GetResourceBrush("SystemFillColorCautionBrush", CautionBrush),
        "Critical" => GetResourceBrush("SystemFillColorCriticalBrush", CriticalBrush),
        _ => GetResourceBrush("TextFillColorPrimaryBrush", DefaultNameBrush)
    };

    public Brush StatusBrush => StatusBrushKey switch
    {
        "Success" => GetResourceBrush("SystemFillColorSuccessBrush", SuccessBrush),
        "Caution" => GetResourceBrush("SystemFillColorCautionBrush", CautionBrush),
        "Critical" => GetResourceBrush("SystemFillColorCriticalBrush", CriticalBrush),
        _ => GetResourceBrush("TextFillColorSecondaryBrush", DefaultNameBrush)
    };

    public Brush ProgressBrush => StatusBrushKey switch
    {
        "Success" => GetResourceBrush("SystemFillColorSuccessBrush", SuccessBrush),
        "Caution" => GetResourceBrush("SystemFillColorCautionBrush", CautionBrush),
        "Critical" => GetResourceBrush("SystemFillColorCriticalBrush", CriticalBrush),
        _ => GetResourceBrush("AccentFillColorDefaultBrush", DefaultProgressBrush)
    };

    public long CompletedLength
    {
        get => _completedLength;
        set
        {
            if (SetProperty(ref _completedLength, value))
            {
                OnPropertyChanged(nameof(TransferredSizeText));
                OnPropertyChanged(nameof(RemainingTimeText));
            }
        }
    }

    public long TotalLength
    {
        get => _totalLength;
        set
        {
            if (SetProperty(ref _totalLength, value))
            {
                OnPropertyChanged(nameof(SizeText));
                OnPropertyChanged(nameof(TransferredSizeText));
                OnPropertyChanged(nameof(RemainingTimeText));
            }
        }
    }

    public string SizeText => TotalLength <= 0 ? "-" : FormatBytes(TotalLength);

    public string TransferredSizeText => TotalLength <= 0
        ? $"{FormatBytes(CompletedLength)} / -"
        : $"{FormatBytes(CompletedLength)} / {FormatBytes(TotalLength)}";

    public DateTimeOffset CreatedAt
    {
        get => _createdAt;
        set => SetProperty(ref _createdAt, value);
    }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (SetProperty(ref _isSelected, value))
            {
                OnPropertyChanged(nameof(TaskItemBackground));
                OnPropertyChanged(nameof(TaskItemBorderBrush));
                OnPropertyChanged(nameof(SelectionIndicatorOpacity));
                OnPropertyChanged(nameof(SelectionCheckboxOpacity));
                OnPropertyChanged(nameof(TaskIconOpacity));
            }
        }
    }

    public bool IsHovered
    {
        get => _isHovered;
        set
        {
            if (SetProperty(ref _isHovered, value))
            {
                OnPropertyChanged(nameof(SelectionCheckboxOpacity));
                OnPropertyChanged(nameof(TaskIconOpacity));
            }
        }
    }

    public Brush TaskItemBackground => IsSelected
        ? GetResourceBrush("ControlFillColorDefaultBrush", DefaultProgressBrush)
        : TransparentBrush;

    public Brush TaskItemBorderBrush => IsSelected
        ? GetResourceBrush("CardStrokeColorDefaultBrush", DefaultProgressBrush)
        : TransparentBrush;

    public double SelectionIndicatorOpacity => IsSelected ? 1 : 0;

    public double SelectionCheckboxOpacity => (IsSelected || IsHovered) ? 1 : 0;

    public double TaskIconOpacity => (IsSelected || IsHovered) ? 0 : 1;

    public long DownloadSpeed
    {
        get => _downloadSpeed;
        set
        {
            if (SetProperty(ref _downloadSpeed, value))
            {
                OnPropertyChanged(nameof(SpeedText));
                OnPropertyChanged(nameof(CombinedSpeed));
                OnPropertyChanged(nameof(DownloadSpeedText));
                OnPropertyChanged(nameof(RemainingTimeText));
            }
        }
    }

    public long UploadSpeed
    {
        get => _uploadSpeed;
        set
        {
            if (SetProperty(ref _uploadSpeed, value))
            {
                OnPropertyChanged(nameof(SpeedText));
                OnPropertyChanged(nameof(CombinedSpeed));
                OnPropertyChanged(nameof(UploadSpeedText));
            }
        }
    }

    public long CombinedSpeed => DownloadSpeed + UploadSpeed;

    public bool IsPeerTransfer
    {
        get => _isPeerTransfer;
        set
        {
            if (SetProperty(ref _isPeerTransfer, value))
            {
                OnPropertyChanged(nameof(SpeedText));
                OnPropertyChanged(nameof(NormalSpeedVisibility));
                OnPropertyChanged(nameof(PeerSpeedVisibility));
            }
        }
    }

    public bool IsMetadataTransfer
    {
        get => _isMetadataTransfer;
        set => SetProperty(ref _isMetadataTransfer, value);
    }

    public bool IsAria2SessionAttached
    {
        get => _isAria2SessionAttached;
        set => SetProperty(ref _isAria2SessionAttached, value);
    }

    public Ed2kTaskInfo? Ed2kInfo
    {
        get => _ed2kInfo;
        set
        {
            if (SetProperty(ref _ed2kInfo, value))
            {
                OnPropertyChanged(nameof(IsEd2kTransfer));
                OnPropertyChanged(nameof(IsSharing));
            }
        }
    }

    public bool IsEd2kTransfer => Ed2kInfo is not null ||
        SourceUri.StartsWith("ed2k://", StringComparison.OrdinalIgnoreCase);

    public bool IsSharing => Status.Equals("Sharing", StringComparison.OrdinalIgnoreCase);

    public Visibility NormalSpeedVisibility => IsPeerTransfer ? Visibility.Collapsed : Visibility.Visible;

    public Visibility PeerSpeedVisibility => IsPeerTransfer ? Visibility.Visible : Visibility.Collapsed;

    public bool IsPaused => Status.Contains("paused", StringComparison.OrdinalIgnoreCase);

    public bool IsError => Status.Contains("error", StringComparison.OrdinalIgnoreCase);

    public bool IsOperationPending =>
        Status.Equals("Pausing", StringComparison.OrdinalIgnoreCase) ||
        Status.Equals("Resuming", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(MediaState, "finalizing", StringComparison.OrdinalIgnoreCase) ||
        (MediaIsLive && Status.Equals("Downloading", StringComparison.OrdinalIgnoreCase));

    public bool ShowProgressNormal => !IsOperationPending;

    public string ToggleActionGlyph => IsError
        ? "\uE72C"
        : IsSharing ? "\uE71A"
        : IsPaused ? "\uE768" : "\uE769";

    public string ToggleActionText => IsError
        ? Strings.Get("RecoverTasksButton.Label")
        : IsSharing
        ? Strings.Get("StopSharingActionText")
        : IsPaused && MediaSelectionPending
        ? Strings.Get("MediaChooseTracks")
        : IsPaused
        ? Strings.Get("ResumeTasksButton.Label")
        : Strings.Get("PauseTasksButton.Label");

    public string OpenFileActionText => Strings.Get("TaskOpenFileActionText");

    public string OpenFolderActionText => Strings.Get("TaskOpenFolderActionText");

    public string CopyLinkActionText => Strings.Get("TaskCopyLinkActionText");

    public string DeleteEntryActionText => Strings.Get("TaskDeleteEntryActionText");

    public string DownloadSpeedText => FormatSpeed(DownloadSpeed);

    public string UploadSpeedText => FormatSpeed(UploadSpeed);

    public string RemainingTimeText => FormatRemainingTime();

    public string SpeedText => IsPeerTransfer
        ? $"{Strings.Get("UploadSpeedPrefix")} {UploadSpeedText}  {Strings.Get("DownloadSpeedPrefix")} {DownloadSpeedText}"
        : DownloadSpeedText;

    private bool SetProperty<T>(ref T storage, T value, [CallerMemberName] string? propertyName = null)
    {
        if (Equals(storage, value))
        {
            return false;
        }

        storage = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    private static string FormatSpeed(long bytesPerSecond)
    {
        double speed = bytesPerSecond;
        int unitIndex = 0;
        while (speed >= 1024 && unitIndex < SpeedUnits.Length - 1)
        {
            speed /= 1024;
            unitIndex++;
        }

        return $"{speed:0.#} {SpeedUnits[unitIndex]}";
    }

    private static string FormatBytes(long bytes)
    {
        double size = bytes;
        int unitIndex = 0;
        while (size >= 1024 && unitIndex < SizeUnits.Length - 1)
        {
            size /= 1024;
            unitIndex++;
        }

        return $"{size:0.#} {SizeUnits[unitIndex]}";
    }

    private string FormatRemainingTime()
    {
        if (Status.Contains("complete", StringComparison.OrdinalIgnoreCase))
        {
            return $"0 {Strings.Get("RemainingTimeSecondsUnit")}";
        }

        if (!Status.Contains("download", StringComparison.OrdinalIgnoreCase) ||
            TotalLength <= 0 ||
            CompletedLength < 0 ||
            CompletedLength >= TotalLength ||
            DownloadSpeed <= 0)
        {
            return "-";
        }

        long remainingSeconds = (long)Math.Ceiling((TotalLength - CompletedLength) / (double)DownloadSpeed);
        TimeSpan remaining = TimeSpan.FromSeconds(Math.Max(remainingSeconds, 0));
        if (remaining.TotalDays >= 1)
        {
            return $"{(int)remaining.TotalDays} {Strings.Get("RemainingTimeDaysUnit")} {remaining.Hours} {Strings.Get("RemainingTimeHoursUnit")}";
        }

        if (remaining.TotalHours >= 1)
        {
            return $"{(int)remaining.TotalHours} {Strings.Get("RemainingTimeHoursUnit")} {remaining.Minutes} {Strings.Get("RemainingTimeMinutesUnit")}";
        }

        if (remaining.TotalMinutes >= 1)
        {
            return $"{(int)remaining.TotalMinutes} {Strings.Get("RemainingTimeMinutesUnit")} {remaining.Seconds} {Strings.Get("RemainingTimeSecondsUnit")}";
        }

        return $"{remaining.Seconds} {Strings.Get("RemainingTimeSecondsUnit")}";
    }

    private static readonly Dictionary<string, Brush> CachedThemeBrushes = new(StringComparer.Ordinal);
    private static ElementTheme _cachedBrushTheme = ElementTheme.Default;

    internal static void InvalidateCachedThemeBrushes(ElementTheme theme)
    {
        if (_cachedBrushTheme != theme)
        {
            _cachedBrushTheme = theme;
            CachedThemeBrushes.Clear();
        }
    }

    private static Brush GetResourceBrush(string key, Brush fallback)
    {
        if (CachedThemeBrushes.TryGetValue(key, out Brush? cached))
        {
            return cached;
        }

        if (Application.Current.Resources.TryGetValue(key, out object value) && value is Brush brush)
        {
            CachedThemeBrushes[key] = brush;
            return brush;
        }

        return fallback;
    }
}
