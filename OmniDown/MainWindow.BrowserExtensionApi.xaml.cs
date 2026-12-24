using Microsoft.UI.Xaml.Controls;
using OmniDown.Models;
using OmniDown.Models.Settings;
using OmniDown.Services.BrowserExtension;
using OmniDown.Services.Downloads;
using OmniDown.Services.Engine;
using OmniDown.Services.Localization;
using OmniDown.Services.Rpc;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace OmniDown
{
    public sealed partial class MainWindow
    {
        private readonly BrowserExtensionApiServer _browserExtensionApiServer;
        private readonly BrowserMediaService _browserMediaService;

        private Task<BrowserMediaResponse> HandleBrowserMediaAsync(string method, string path, string body)
        {
            TaskCompletionSource<BrowserMediaResponse> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!DispatcherQueue.TryEnqueue(async () =>
            {
                try
                {
                    completion.TrySetResult(_aria2EngineHost.IsRunning
                        ? await _browserMediaService.HandleAsync(method, path, body)
                        : BrowserMediaResponse.Error(503, "unavailable"));
                }
                catch
                {
                    completion.TrySetResult(BrowserMediaResponse.Error(503, "unavailable"));
                }
            }))
            {
                completion.TrySetResult(BrowserMediaResponse.Error(503, "unavailable"));
            }
            return completion.Task;
        }

        private void StartBrowserExtensionApiServer()
        {
            AdvancedSettings settings = _settingsPageViewModel.AdvancedSettings;
            try
            {
                _browserExtensionApiServer.Start(settings.ExtensionApiPort, settings.ExtensionApiSecret);
            }
            catch (Exception ex)
            {
                ShowUserError(UserErrorContext.BrowserExtensionApi, ex, InfoBarSeverity.Warning);
            }
        }

        private void RestartBrowserExtensionApiServer()
        {
            AdvancedSettings settings = _settingsPageViewModel.AdvancedSettings;
            try
            {
                _browserExtensionApiServer.Start(settings.ExtensionApiPort, settings.ExtensionApiSecret);
            }
            catch (Exception ex)
            {
                ShowUserError(UserErrorContext.BrowserExtensionApi, ex, InfoBarSeverity.Warning);
            }
        }

        private Task<BrowserExtensionAddResponse> HandleBrowserExtensionAddAsync(BrowserExtensionAddRequest request)
        {
            TaskCompletionSource<BrowserExtensionAddResponse> completion = new();
            bool queued = DispatcherQueue.TryEnqueue(async () =>
            {
                try
                {
                    BrowserExtensionAddResponse result = await HandleBrowserExtensionAddOnUiThreadAsync(request);
                    completion.TrySetResult(result);
                }
                catch (Exception ex)
                {
                    completion.TrySetResult(new BrowserExtensionAddResponse(
                        "error",
                        null,
                        UserErrorMessages.Create(UserErrorContext.BrowserExtensionAdd, ex).Message));
                }
            });

            if (!queued)
            {
                completion.TrySetResult(new BrowserExtensionAddResponse("error", null, "UI dispatcher is not available."));
            }

            return completion.Task;
        }

        private Task<BrowserExtensionStatResponse> HandleBrowserExtensionStatAsync()
        {
            TaskCompletionSource<BrowserExtensionStatResponse> completion = new();
            bool queued = DispatcherQueue.TryEnqueue(async () =>
            {
                try
                {
                    Aria2GlobalStat stat = _aria2EngineHost.IsRunning
                        ? await _aria2RpcClient.GetGlobalStatAsync()
                        : new Aria2GlobalStat();
                    completion.TrySetResult(new BrowserExtensionStatResponse(
                        stat.DownloadSpeed,
                        stat.UploadSpeed,
                        stat.NumActive,
                        stat.NumWaiting,
                        stat.NumStopped,
                        stat.NumStoppedTotal));
                }
                catch
                {
                    completion.TrySetResult(new BrowserExtensionStatResponse("0", "0", "0", "0", "0", "0"));
                }
            });

            if (!queued)
            {
                completion.TrySetResult(new BrowserExtensionStatResponse("0", "0", "0", "0", "0", "0"));
            }

            return completion.Task;
        }

        private Task<BrowserExtensionActionResponse> PauseAllBrowserExtensionTasksAsync()
        {
            return RunBrowserExtensionTaskActionAsync(
                () => _aria2RpcClient.ForcePauseAllAsync(),
                "ok");
        }

        private async Task<BrowserExtensionTasksResponse> HandleBrowserExtensionTasksAsync()
        {
            BrowserExtensionStatResponse stat = await HandleBrowserExtensionStatAsync();
            TaskCompletionSource<BrowserExtensionTasksResponse> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!DispatcherQueue.TryEnqueue(() =>
            {
                BrowserExtensionTaskSnapshot[] tasks = _downloadsViewModel.AllTasks
                    .Take(100)
                    .Select(task => new BrowserExtensionTaskSnapshot(
                        task.Gid, task.Name, ToExtensionTaskStatus(task.Status),
                        task.TotalLength.ToString(CultureInfo.InvariantCulture),
                        task.CompletedLength.ToString(CultureInfo.InvariantCulture),
                        task.DownloadSpeed.ToString(CultureInfo.InvariantCulture)))
                    .ToArray();
                completion.SetResult(new(stat, tasks));
            }))
            {
                return new(stat, []);
            }

            return await completion.Task;
        }

        private static string ToExtensionTaskStatus(string status) => status.ToLowerInvariant() switch
        {
            "downloading" or "seeding" or "sharing" => "active",
            "completed" => "complete",
            string value => value
        };

        private Task<BrowserExtensionActionResponse> HandleBrowserExtensionTaskActionAsync(string gid, string action)
        {
            return RunBrowserExtensionTaskActionAsync(async () =>
            {
                DownloadTask task = _downloadsViewModel.AllTasks.FirstOrDefault(
                    item => string.Equals(item.Gid, gid, StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidOperationException("The download task was not found.");
                switch (action)
                {
                    case "pause":
                        await _downloadCoordinator.PauseAsync([task]);
                        break;
                    case "resume":
                        await _downloadCoordinator.ResumeAsync([task]);
                        break;
                    case "reveal":
                        string directory = ResolveTaskFolderPath(task);
                        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
                        {
                            throw new DirectoryNotFoundException("The download folder was not found.");
                        }

                        OpenShellTarget(directory);
                        break;
                }
            }, "ok");
        }

        private Task<BrowserExtensionActionResponse> ResumeAllBrowserExtensionTasksAsync()
        {
            return RunBrowserExtensionTaskActionAsync(
                () => _downloadCoordinator.ResumeAllReadyDownloadsAsync(),
                "ok");
        }

        private Task<BrowserExtensionActionResponse> RunBrowserExtensionTaskActionAsync(
            Func<Task> action,
            string successStatus)
        {
            TaskCompletionSource<BrowserExtensionActionResponse> completion = new();
            bool queued = DispatcherQueue.TryEnqueue(async () =>
            {
                if (!_aria2EngineHost.IsRunning)
                {
                    completion.TrySetResult(new BrowserExtensionActionResponse("error", "Engine not running."));
                    return;
                }

                try
                {
                    await action();
                    await RefreshDownloadsAsync();
                    completion.TrySetResult(new BrowserExtensionActionResponse(successStatus, null));
                }
                catch (Exception ex)
                {
                    completion.TrySetResult(new BrowserExtensionActionResponse(
                        "error",
                        UserErrorMessages.Create(UserErrorContext.TaskOperation, ex).Message));
                }
            });

            if (!queued)
            {
                completion.TrySetResult(new BrowserExtensionActionResponse("error", "UI dispatcher is not available."));
            }

            return completion.Task;
        }

        private BrowserExtensionVersionResponse GetBrowserExtensionVersion()
        {
            return new BrowserExtensionVersionResponse(
                GetAppVersionText(),
                _aria2EngineHost.IsRunning ? "running" : "stopped",
                SupportsNextDownloadMethods);
        }

        private bool SupportsNextDownloadMethods =>
            _aria2EngineHost.IsRunning &&
            _aria2EngineHost.EngineVariant.StartsWith("aria2-next", StringComparison.OrdinalIgnoreCase) &&
            Version.TryParse(_aria2EngineHost.EngineVersion, out Version? version) && version >= new Version(3, 1, 2);

        private bool SupportsExpectedLengthOption =>
            _aria2EngineHost.IsRunning &&
            _aria2EngineHost.EngineVariant.StartsWith("aria2-next", StringComparison.OrdinalIgnoreCase) &&
            Version.TryParse(_aria2EngineHost.EngineVersion, out Version? version) && version >= new Version(3, 1, 4);

        private async Task<BrowserExtensionAddResponse> HandleBrowserExtensionAddOnUiThreadAsync(
            BrowserExtensionAddRequest request)
        {
            if (request.VerifiedHandoff || request.Verify == true)
            {
                return await HandleVerifiedBrowserDownloadAsync(request with { TotalBytes = request.Size ?? request.TotalBytes });
            }

            List<string> sourceUris = DownloadSourceParser.ParseLines(request.Url)
                .Where(DownloadSourceParser.IsLikelyDownloadSourceUri)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (sourceUris.Count == 0)
            {
                string message = Strings.Get("BrowserExtensionNoValidUrlMessage");
                ShowMessage(message, InfoBarSeverity.Warning);
                return new BrowserExtensionAddResponse("error", null, message);
            }

            string downloadText = string.Join(Environment.NewLine, sourceUris) + Environment.NewLine;
            if (!_settingsPageViewModel.AdvancedSettings.AutoSubmitFromExtension)
            {
                if (request.ConnectProtocol)
                {
                    return await OpenExtensionConfirmationAsync(
                        downloadText, request.Filename, sourceUris.Count == 1 ? sourceUris[0] : null,
                        sourceUris.Count == 1 && DownloadCoordinator.IsHttpSource(sourceUris[0])
                            ? GetBrowserRequestOptions(request)
                            : null);
                }

                ShowAndActivate();
                _ = ShowNewDownloadDialogAsync(downloadText, request.Filename);
                return new BrowserExtensionAddResponse("queued", null, null);
            }

            return await AddBrowserExtensionDownloadsAsync(sourceUris, request,
                request.ConnectProtocol && sourceUris.Count == 1 && DownloadCoordinator.IsHttpSource(sourceUris[0])
                    ? GetBrowserRequestOptions(request)
                    : null);
        }

        private async Task<BrowserExtensionAddResponse> HandleVerifiedBrowserDownloadAsync(
            BrowserExtensionAddRequest request)
        {
            string source = request.ConnectProtocol ? request.Url : request.FinalUrl ?? request.Url;
            if (!SupportsNextDownloadMethods || !DownloadCoordinator.IsHttpSource(source))
            {
                return new("error", null, "Verified HTTP handoff is unavailable.");
            }

            Dictionary<string, object> options = GetBrowserRequestOptions(request);
            JsonElement probe = await _aria2RpcClient.ProbeAsync(source, options);
            if (!DownloadCoordinator.IsFileProbe(probe, request.TotalBytes, request.Filename))
            {
                return new("error", null, "The server did not return the expected download.");
            }

            if (SupportsExpectedLengthOption && request.TotalBytes is > 0)
            {
                options["expected-length"] = request.TotalBytes.Value.ToString(CultureInfo.InvariantCulture);
            }

            if (_settingsPageViewModel.AdvancedSettings.AutoSubmitFromExtension)
            {
                return await AddBrowserExtensionDownloadsAsync([source], request, options);
            }

            return await OpenExtensionConfirmationAsync(source + Environment.NewLine, request.Filename, source, options);
        }

        private async Task<BrowserExtensionAddResponse> OpenExtensionConfirmationAsync(
            string text, string? filename, string? source, Dictionary<string, object>? options)
        {
            ShowAndActivate();
            TaskCompletionSource opened = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Task dialog = ShowNewDownloadDialogAsync(
                text, filename, () => opened.TrySetResult(), source, options);
            await Task.WhenAny(opened.Task, dialog);
            if (opened.Task.IsCompleted)
            {
                return new("queued", null, null);
            }

            await dialog;
            return new("error", null, "The download confirmation could not be opened.");
        }

        private static Dictionary<string, object> GetBrowserRequestOptions(BrowserExtensionAddRequest request)
        {
            Dictionary<string, object> options = new() { ["media"] = "file" };
            if (!string.IsNullOrWhiteSpace(request.Referer) && !request.Referer.Any(char.IsControl))
            {
                options["referer"] = request.Referer;
            }

            if (!string.IsNullOrWhiteSpace(request.UserAgent) && !request.UserAgent.Any(char.IsControl))
            {
                options["user-agent"] = request.UserAgent;
            }

            string[] allowedHeaders = ["Accept", "Accept-Language", "Accept-Encoding", "Sec-CH-UA",
                "Sec-CH-UA-Mobile", "Sec-CH-UA-Platform", "Sec-Fetch-Dest", "Sec-Fetch-Mode",
                "Sec-Fetch-Site", "Sec-Fetch-User", "Upgrade-Insecure-Requests", "DNT", "Origin"];
            List<string> headers = (request.RequestHeaders ?? [])
                .Where(header => header is not null && header.Value is not null && !header.Value.Any(char.IsControl) &&
                    allowedHeaders.Contains(header.Name, StringComparer.OrdinalIgnoreCase))
                .Select(header => $"{header.Name}: {header.Value}")
                .ToList();
            if (!string.IsNullOrWhiteSpace(request.Cookie) && !request.Cookie.Any(char.IsControl))
            {
                headers.Add($"Cookie: {request.Cookie}");
            }

            if (headers.Count > 0)
            {
                options["header"] = headers.ToArray();
            }

            return options;
        }

        private async Task<BrowserExtensionAddResponse> AddBrowserExtensionDownloadsAsync(
            IReadOnlyList<string> sourceUris,
            BrowserExtensionAddRequest request,
            Dictionary<string, object>? requestOptions = null)
        {
            Aria2EngineStartResult startResult = await EnsureAria2StartedAsync();
            if (!startResult.Started)
            {
                string message = GetEngineStartFailureMessage(startResult);
                ShowEngineStartFailure(startResult);
                return new BrowserExtensionAddResponse("error", null, message);
            }

            DownloadSettings downloadSettings = _settingsPageViewModel.DownloadSettings;
            List<DownloadTask> addedTasks = [];
            try
            {
                foreach (string sourceUri in sourceUris)
                {
                    DownloadTask task = await _downloadCoordinator.AddDownloadAsync(
                        sourceUri,
                        sourceUris.Count == 1 ? request.Filename ?? string.Empty : string.Empty,
                        downloadSettings.DownloadDirectory,
                        downloadSettings.SplitCount,
                        requestOptions is null ? request.Referer : null,
                        requestOptions is null ? request.Cookie : null,
                        requestOptions: requestOptions);
                    _observedTaskStatuses[task.Gid] = task.Status;
                    addedTasks.Add(task);
                    ShowTaskAddedNotification(task);
                }

                ShowMessage(
                    addedTasks.Count == 1
                        ? Strings.Get("BrowserExtensionTaskAddedMessage")
                        : Strings.Format("BrowserExtensionTasksAddedMessage", addedTasks.Count),
                    InfoBarSeverity.Success);
                await RefreshDownloadsAsync();
                UpdateDashboard();
                return new BrowserExtensionAddResponse("submitted", addedTasks.Count == 1 ? addedTasks[0].Gid : null, null);
            }
            catch (Exception ex)
            {
                UserErrorPresentation presentation = UserErrorMessages.Create(UserErrorContext.BrowserExtensionAdd, ex);
                ShowMessage(presentation.Message, InfoBarSeverity.Error, presentation.TechnicalDetails);
                return addedTasks.Count == 1 && (request.VerifiedHandoff || request.ConnectProtocol)
                    ? new BrowserExtensionAddResponse("submitted", addedTasks[0].Gid, null)
                    : new BrowserExtensionAddResponse("error", null, presentation.Message);
            }
        }
    }
}
