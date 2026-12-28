namespace OmniDown.Dialogs;

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OmniDown.Controls;
using OmniDown.Services.Downloads;
using OmniDown.Services.Localization;
using OmniDown.Services.Preview;
using OmniDown.Services.Rpc;
using OmniDown.ViewModels;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

public sealed partial class NewDownloadDialog
{
    private readonly DownloadCoordinator _downloads;
    private readonly Func<Task<bool>> _ensureEngine;
    private readonly string? _verifiedFileSource;
    private Task<MediaInspection?> _mediaWork = Task.FromResult<MediaInspection?>(null);
    private CancellationTokenSource? _mediaCancellation;
    private string? _mediaSource;
    private MediaTrackPicker? _mediaPicker;
    private bool _mediaInputOpen;
    private bool _batchIncludesMedia;
    private bool _isMediaSubmitting;

    internal string? SubmittedMediaGid { get; private set; }
    internal Aria2MediaStatus? PreviewSubmittedMedia { get; private set; }
    internal string? PreviewSubmittedMediaFormat { get; private set; }

    private bool CanSubmitMediaInput =>
        !_batchIncludesMedia && (_mediaSource is null || _mediaPicker?.HasSelection == true);

    private string? GetMediaProtocol(string source) =>
        string.Equals(source, _verifiedFileSource, StringComparison.Ordinal)
            ? null
            : DownloadCoordinator.GetManifestProtocol(source);

    private void UpdateMediaInput(bool retry = false)
    {
        if (!_mediaInputOpen)
        {
            return;
        }

        List<string> sources = ViewModel.TaskType == NewDownloadTaskType.Link
            ? DownloadSourceParser.ParseLines(ViewModel.UrlText) : [];
        string? protocol = sources.Count == 1 ? GetMediaProtocol(sources[0]) : null;
        string? source = protocol is null ? null : sources[0];
        bool batchIncludesMedia = sources.Count > 1 && sources.Any(item => GetMediaProtocol(item) is not null);
        if (!retry && source == _mediaSource && batchIncludesMedia == _batchIncludesMedia)
        {
            return;
        }

        _mediaSource = source;
        _batchIncludesMedia = batchIncludesMedia;
        _mediaPicker = null;
        MediaTrackPickerHost.Content = null;
        MediaOptionsSection.Visibility = source is not null || batchIncludesMedia ? Visibility.Visible : Visibility.Collapsed;
        MediaProbeMessage.Text = batchIncludesMedia ? Strings.Get("MediaAddSeparately") :
            source is not null ? Strings.Get("MediaInspecting") : string.Empty;
        SetMediaProgress(source is not null);
        RetryMediaProbeButton.Visibility = Visibility.Collapsed;
        UpdateMediaSubmitButton();

        Task<MediaInspection?> previous = _mediaWork;
        CancellationTokenSource? previousCancellation = _mediaCancellation;
        previousCancellation?.Cancel();
        _mediaCancellation = source is null ? null : new CancellationTokenSource();
        _mediaWork = InspectMediaInputAsync(previous, previousCancellation, source, protocol, _mediaCancellation);
    }

    private async Task<MediaInspection?> InspectMediaInputAsync(Task<MediaInspection?> previous,
        CancellationTokenSource? previousCancellation, string? source, string? protocol, CancellationTokenSource? cancellation)
    {
        await DiscardPreviousMediaAsync(previous, previousCancellation);
        if (source is null || protocol is null || cancellation is null)
        {
            return null;
        }

        CancellationToken token = cancellation.Token;
        MediaInspection? inspection = null;
        try
        {
            await Task.Delay(350, token);
            if (_isPreviewMode)
            {
                await Task.Delay(250, token);
                Aria2MediaStatus previewMedia = PreviewDataProvider.CreatePreviewMediaStatus(source, protocol);
                inspection = new MediaInspection($"prev{Guid.NewGuid():N}"[..16], previewMedia);
            }
            else
            {
                if (!await _ensureEngine())
                {
                    throw new InvalidOperationException(Strings.Get("MediaEngineRequired"));
                }
                token.ThrowIfCancellationRequested();
                NewDownloadDialogResult defaults = ViewModel.CreateResult(new[] { source });
                inspection = await _downloads.InspectMediaAsync(source, protocol, defaults.SaveDirectory, defaults.SplitCount, token);
            }
            token.ThrowIfCancellationRequested();

            MediaTrackPicker picker = new(inspection.Media, inline: true);
            if (!picker.HasSelection)
            {
                throw new InvalidOperationException(Strings.Get("MediaProbeFailed"));
            }
            _mediaPicker = picker;
            picker.SelectionChanged += (_, _) => UpdateMediaSubmitButton();
            MediaTrackPickerHost.Content = picker;
            MediaProbeMessage.Text = string.Empty;
            SetMediaProgress(false);
            UpdateMediaSubmitButton();
            return inspection;
        }
        catch (Exception ex)
        {
            if (inspection is not null && !_isPreviewMode)
            {
                await _downloads.DiscardMediaInspectionAsync(inspection.Gid);
            }
            if (!token.IsCancellationRequested)
            {
                MediaProbeMessage.Text = ex switch
                {
                    TimeoutException => Strings.Get("MediaInlineProbeTimedOut"),
                    NotSupportedException or InvalidOperationException => ex.Message,
                    _ => Strings.Get("MediaProbeFailed")
                };
                SetMediaProgress(false);
                RetryMediaProbeButton.Visibility = Visibility.Visible;
            }
            return null;
        }
    }

    private async Task DiscardPreviousMediaAsync(Task<MediaInspection?> previous, CancellationTokenSource? cancellation)
    {
        MediaInspection? inspection = await previous;
        cancellation?.Dispose();
        if (inspection is not null && inspection.Gid != SubmittedMediaGid && !_isPreviewMode)
        {
            await _downloads.DiscardMediaInspectionAsync(inspection.Gid);
        }
    }

    internal Task FinishMediaInputAsync()
    {
        _mediaInputOpen = false;
        _mediaCancellation?.Cancel();
        return DiscardPreviousMediaAsync(_mediaWork, _mediaCancellation);
    }

    private async Task SubmitMediaAsync(NewDownloadDialogResult request)
    {
        MediaInspection? inspection = await _mediaWork;
        if (inspection is null || _mediaPicker is not { HasSelection: true } picker ||
            request.SourceUris.Count != 1 || request.SourceUris[0] != _mediaSource)
        {
            throw new InvalidOperationException(Strings.Get("MediaProbeFailed"));
        }

        _isMediaSubmitting = true;
        IsEnabled = false;
        try
        {
            if (_isPreviewMode)
            {
                PreviewSubmittedMedia = inspection.Media;
                PreviewSubmittedMediaFormat = picker.Format;
                SubmittedMediaGid = inspection.Gid;
                return;
            }

            await _downloads.SubmitMediaInspectionAsync(inspection.Gid,
                request.RequestedName, request.SaveDirectory, request.SplitCount,
                picker.Video, picker.Audio, picker.Subtitles, picker.Format, picker.RecordTimeSeconds);
            SubmittedMediaGid = inspection.Gid;
        }
        finally
        {
            _isMediaSubmitting = false;
            IsEnabled = true;
        }
    }

    private void UpdateMediaSubmitButton()
    {
        IsPrimaryButtonEnabled = !_isSubmitValidationRunning && CanSubmitMediaInput;
        PrimaryButtonText = Strings.Get(_mediaSource is null
            ? "AddButtonText"
            : _mediaPicker?.IsLive == true
                ? "MediaStartRecording"
                : "MediaStartDownload");
    }

    private void SetMediaProgress(bool active)
    {
        MediaProbeProgress.IsActive = active;
        MediaProbeProgress.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RetryMediaProbeButton_Click(object sender, RoutedEventArgs e) => UpdateMediaInput(retry: true);

    private void ContentDialog_Closing(ContentDialog sender, ContentDialogClosingEventArgs args) =>
        args.Cancel = _isMediaSubmitting;
}
