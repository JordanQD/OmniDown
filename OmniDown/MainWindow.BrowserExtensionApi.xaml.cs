using OmniDown.Services.BrowserExtension;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace OmniDown
{
    public sealed partial class MainWindow
    {
        private bool SupportsNextDownloadMethods => _host.SupportsNextDownloadMethods;
        private bool SupportsExpectedLengthOption => _host.SupportsExpectedLengthOption;

        private void RestartBrowserExtensionApiServer()
        {
            _host.StartBrowserExtensionApiServer();
        }

        internal async Task<BrowserExtensionAddResponse> HandleInteractiveBrowserExtensionAddAsync(
            BrowserExtensionAddRequest request,
            string downloadText,
            string? filename,
            string? singleSource,
            Dictionary<string, object>? options)
        {
            if (request.ConnectProtocol || request.VerifiedHandoff || request.Verify == true)
            {
                return await OpenExtensionConfirmationAsync(downloadText, filename, singleSource, options);
            }

            ShowAndActivate();
            _ = ShowNewDownloadDialogAsync(downloadText, filename);
            return new BrowserExtensionAddResponse("queued", null, null);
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
    }
}
