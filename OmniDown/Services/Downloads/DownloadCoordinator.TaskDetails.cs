using OmniDown.Models;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;

namespace OmniDown.Services.Downloads;

public sealed partial class DownloadCoordinator
{
    internal async Task<TaskDetailOptions> ReadTaskDetailOptionsAsync(DownloadTask task)
    {
        Dictionary<string, string> options = await GetTaskOptionsAsync(task.Gid);
        string? scheme = Uri.TryCreate(task.SourceUri, UriKind.Absolute, out Uri? source) ? source.Scheme : null;
        string proxyKey = scheme is "http" or "https" or "ftp" && HasValue($"{scheme}-proxy")
            ? $"{scheme}-proxy"
            : "all-proxy";
        string rawProxy = options.GetValueOrDefault(proxyKey, string.Empty);
        bool proxyCredentials = HasValue($"{proxyKey}-user") || HasValue($"{proxyKey}-passwd") ||
            HasValue("all-proxy-user") || HasValue("all-proxy-passwd");
        string proxy = string.Empty;
        if (!string.IsNullOrEmpty(rawProxy))
        {
            if (Uri.TryCreate(rawProxy, UriKind.Absolute, out Uri? proxyUri) &&
                proxyUri.Scheme is "http" or "https" && !string.IsNullOrEmpty(proxyUri.Host))
            {
                proxy = proxyUri.GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped);
                proxyCredentials |= !string.IsNullOrEmpty(proxyUri.UserInfo);
            }
            else
            {
                // Keep opaque proxy values out of the presentation and change request.
                proxy = "••••";
                proxyCredentials = true;
            }
        }

        return new TaskDetailOptions(
            ReadInt("split"), ReadInt("max-connection-per-server"),
            proxyKey, proxy, proxyCredentials, options.GetValueOrDefault("user-agent", string.Empty),
            options.GetValueOrDefault("referer", string.Empty),
            HasValue("header") || HasValue("http-user") || HasValue("http-passwd") ||
            HasValue("ftp-user") || HasValue("ftp-passwd") || HasValue("media-request-contexts"));

        bool HasValue(string key) => options.TryGetValue(key, out string? value) &&
            !string.IsNullOrWhiteSpace(value) && value is not ("[]" or "{}");
        int? ReadInt(string key) => int.TryParse(options.GetValueOrDefault(key), NumberStyles.None,
            CultureInfo.InvariantCulture, out int value) && value > 0 ? value : null;
    }

    internal async Task ApplyTaskDetailOptionsAsync(string gid, Dictionary<string, string> changes)
    {
        await _rpcClient.ChangeOptionAsync(gid, changes);
        await SaveAria2SessionAsync(CancellationToken.None);
    }
}

internal sealed record TaskDetailOptions(
    int? Split, int? Connections, string ProxyKey, string Proxy, bool ProxyCredentials,
    string UserAgent, string Referer, bool RequestCredentials);
