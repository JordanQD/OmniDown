using OmniDown.Models;
using OmniDown.Services.Localization;
using OmniDown.Services.Rpc;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace OmniDown.Services.Downloads;

public sealed partial class DownloadCoordinator
{
    private readonly HashSet<string> _browserMediaProbeGids = new(StringComparer.OrdinalIgnoreCase);

    internal void SetBrowserMediaProbeHidden(string gid, bool hidden)
    {
        if (hidden)
        {
            _browserMediaProbeGids.Add(gid);
        }
        else
        {
            _browserMediaProbeGids.Remove(gid);
        }
    }

    internal async Task PublishBrowserMediaDownloadAsync(string gid)
    {
        _browserMediaProbeGids.Remove(gid);
        try
        {
            UpsertTask(await _rpcClient.TellStatusAsync(gid));
        }
        catch (Aria2RpcException)
        {
            // The next task refresh will publish the committed download.
        }
        await SaveAria2SessionAsync(CancellationToken.None);
    }

    internal static string? GetManifestProtocol(string source)
    {
        if (!Uri.TryCreate(source, UriKind.Absolute, out Uri? uri) || !IsHttpSource(source))
        {
            return null;
        }

        return Path.GetExtension(uri.AbsolutePath).ToLowerInvariant() switch
        {
            ".m3u8" => "hls",
            ".mpd" => "dash",
            _ => null
        };
    }

    internal async Task<DownloadTask> AddMediaInspectionAsync(
        string source, string protocol, string name, string directory, int splitCount)
    {
        Aria2VersionInfo version = await _rpcClient.GetVersionAsync();
        if (!version.MediaFeatures.Contains("stable-track-ids", StringComparer.Ordinal))
        {
            throw new NotSupportedException(Strings.Get("MediaEngineRequired"));
        }

        return await AddDownloadAsync(source, name, directory, splitCount, requestOptions: new()
        {
            ["media"] = protocol,
            ["media-pause-after-probe"] = "true"
        });
    }

    internal async Task<Aria2MediaStatus> WaitForMediaInspectionAsync(DownloadTask task)
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(35));
        try
        {
            while (true)
            {
                Aria2TaskStatus current = await _rpcClient.TellStatusAsync(task.Gid, timeout.Token);
                if (current.Status is "error" or "removed" || current.Media?.State == "error")
                {
                    string? error = current.Media?.Error;
                    task.MediaSelectionPending = false;
                    throw new InvalidOperationException(
                        string.IsNullOrWhiteSpace(error) ? Strings.Get("MediaProbeFailed") : error);
                }

                if (current.Status == "paused" && current.Media is { State: "awaiting-selection" } media)
                {
                    return media;
                }

                await Task.Delay(250, timeout.Token);
            }
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            throw new TimeoutException(Strings.Get("MediaProbeTimedOut"));
        }
    }

    internal async Task ConfirmMediaDownloadAsync(
        DownloadTask task, string video, string audio, string subtitles, string container)
    {
        await _rpcClient.StartProbedMediaAsync(task.Gid, video, audio, subtitles, container);
        task.MediaSelectionPending = false;
        task.Status = "Resuming";
        SaveTaskCache();
        await SaveAria2SessionAsync(CancellationToken.None);
    }

    internal async Task ResumeAllReadyDownloadsAsync()
    {
        IReadOnlyList<Aria2TaskStatus> waiting = await _rpcClient.TellWaitingAsync();
        HashSet<string> pendingMediaGids = _tasks.Where(task => task.MediaSelectionPending)
            .Select(task => task.Gid).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (Aria2TaskStatus remote in waiting.Where(task =>
            task.Status == "paused" && task.Media?.State != "awaiting-selection" &&
            !pendingMediaGids.Contains(task.Gid) && !_browserMediaProbeGids.Contains(task.Gid)))
        {
            await _rpcClient.UnpauseAsync(remote.Gid);
        }

        await SaveAria2SessionAsync(CancellationToken.None);
    }
}
