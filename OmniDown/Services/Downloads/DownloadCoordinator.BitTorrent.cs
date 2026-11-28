using OmniDown.Services.Rpc;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace OmniDown.Services.Downloads;

public sealed partial class DownloadCoordinator
{
    internal async Task<bool> SupportsBtDetailsEditingAsync()
    {
        Aria2VersionInfo version = await _rpcClient.GetVersionAsync();
        return version.Product == "aria2-next" && Version.TryParse(version.Version, out Version? parsed) &&
            parsed >= new Version(3, 1, 2);
    }

    internal Task<Aria2BtPeer[]> ReadBtPeersAsync(string gid) => _rpcClient.GetBtPeersAsync(gid);
    internal Task<Aria2BtTracker[]> ReadBtTrackersAsync(string gid) => _rpcClient.GetBtTrackersAsync(gid);

    internal async Task<IReadOnlyDictionary<int, string>> ReadBtFilePrioritiesAsync(string gid)
    {
        Dictionary<string, string> options = await GetTaskOptionsAsync(gid);
        Dictionary<int, string> priorities = [];
        foreach (string entry in options.GetValueOrDefault("bt-file-priority", string.Empty)
            .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (entry.Split('=', 2) is [string file, "off" or "normal" or "high" or "top"] assignment &&
                int.TryParse(file, NumberStyles.None, CultureInfo.InvariantCulture, out int index) && index > 0)
            {
                priorities[index] = assignment[1];
            }
        }
        return priorities;
    }

    internal async Task<IReadOnlyDictionary<int, string>> SetBtFilePriorityAsync(string gid, int index, string priority)
    {
        if (index <= 0 || priority is not ("off" or "normal" or "high" or "top"))
        {
            throw new ArgumentException("Invalid BitTorrent file priority.");
        }

        Dictionary<int, string> priorities = new(await ReadBtFilePrioritiesAsync(gid));
        priorities[index] = priority;
        string option = string.Join(",", priorities.OrderBy(entry => entry.Key)
            .Select(entry => FormattableString.Invariant($"{entry.Key}={entry.Value}")));
        await _rpcClient.ChangeOptionAsync(gid, new() { ["bt-file-priority"] = option });
        IReadOnlyDictionary<int, string> updated = await ReadBtFilePrioritiesAsync(gid);
        if (updated.GetValueOrDefault(index) != priority)
        {
            throw new InvalidOperationException("The engine did not report the requested file priority.");
        }
        await SaveAria2SessionAsync(CancellationToken.None);
        return updated;
    }

    internal async Task UpdateBtTrackersAsync(string gid, Aria2BtTrackerConfig[] trackers)
    {
        await _rpcClient.ReplaceBtTrackersAsync(gid, trackers);
        await SaveAria2SessionAsync(CancellationToken.None);
    }

    internal async Task UpdateBtWebSeedsAsync(string gid, string[] urls)
    {
        await _rpcClient.ReplaceBtWebSeedsAsync(gid, urls);
        await SaveAria2SessionAsync(CancellationToken.None);
    }
}
