using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OmniDown.Controls;
using OmniDown.Models;
using OmniDown.Services.Localization;
using OmniDown.Services.Rpc;
using System;
using System.Threading.Tasks;

namespace OmniDown;

public sealed partial class MainWindow
{
    private bool _isMediaSelectionOpen;

    private async Task<bool> ChooseMediaTracksAsync(DownloadTask task)
    {
        if (_isMediaSelectionOpen)
        {
            return false;
        }

        _isMediaSelectionOpen = true;
        try
        {
            ShowMessage(Strings.Get("MediaInspecting"), InfoBarSeverity.Informational);
            Aria2MediaStatus media = await _downloadCoordinator.WaitForMediaInspectionAsync(task);

            MediaTrackPicker fields = new(media);
            ContentDialog dialog = new()
            {
                XamlRoot = Content.XamlRoot,
                Style = Application.Current.Resources["DefaultContentDialogStyle"] as Style,
                PrimaryButtonStyle = Application.Current.Resources["AccentButtonStyle"] as Style,
                Title = Strings.Get(media.IsLive ? "MediaRecordingOptions" : "MediaChooseTracks"),
                Content = fields,
                PrimaryButtonText = Strings.Get(media.IsLive ? "MediaStartRecording" : "MediaStartDownload"),
                CloseButtonText = Strings.Get("CancelButtonText"),
                DefaultButton = ContentDialogButton.Primary
            };

            fields.SelectionChanged += (_, _) => dialog.IsPrimaryButtonEnabled = fields.HasSelection;
            dialog.IsPrimaryButtonEnabled = fields.HasSelection;
            if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            {
                return false;
            }

            await _downloadCoordinator.ConfirmMediaDownloadAsync(
                task, fields.Video, fields.Audio, fields.Subtitles, fields.Format, fields.RecordTimeSeconds);
            return true;
        }
        finally
        {
            _isMediaSelectionOpen = false;
        }
    }
}
