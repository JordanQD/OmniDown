using Microsoft.UI.Xaml.Controls;
using OmniDown.Models;
using OmniDown.Services.Localization;
using OmniDown.Services.Rpc;
using System;
using System.Collections.Generic;
using System.Linq;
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
            if (media.IsLive)
            {
                ShowMessage(Strings.Get("MediaLiveNotSupported"), InfoBarSeverity.Warning);
                return false;
            }

            ComboBox video = CreateTrackPicker("MediaVideoTrack",
                media.Tracks.Where(track => track.Type is "video" or "muxed"), defaultToBest: true);
            ComboBox audio = CreateTrackPicker("MediaAudioTrack",
                media.Tracks.Where(track => track.Type == "audio"), defaultToBest: true,
                allowBestWithoutTracks: media.Tracks.Any(track => track.Type == "muxed"));
            ComboBox subtitles = CreateTrackPicker("MediaSubtitleTrack",
                media.Tracks.Where(track => track.Type == "subtitle"), defaultToBest: false);
            ComboBox container = new() { Header = Strings.Get("MediaOutputFormat") };
            container.Items.Add(new ComboBoxItem { Content = "MP4", Tag = "mp4" });
            container.Items.Add(new ComboBoxItem { Content = "MKV", Tag = "mkv" });
            container.SelectedIndex = 0;

            StackPanel fields = new() { Spacing = 12 };
            fields.Children.Add(video);
            fields.Children.Add(audio);
            fields.Children.Add(subtitles);
            fields.Children.Add(container);
            ContentDialog dialog = new()
            {
                XamlRoot = Content.XamlRoot,
                Title = Strings.Get("MediaChooseTracks"),
                Content = fields,
                PrimaryButtonText = Strings.Get("MediaStartDownload"),
                CloseButtonText = Strings.Get("CancelButtonText"),
                DefaultButton = ContentDialogButton.Primary
            };

            void UpdateSelection() =>
                dialog.IsPrimaryButtonEnabled =
                    GetSelection(video) != "none" || GetSelection(audio) != "none" || GetSelection(subtitles) != "none";

            video.SelectionChanged += (_, _) => UpdateSelection();
            audio.SelectionChanged += (_, _) => UpdateSelection();
            subtitles.SelectionChanged += (_, _) => UpdateSelection();
            UpdateSelection();
            if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            {
                return false;
            }

            await _downloadCoordinator.ConfirmMediaDownloadAsync(
                task, GetSelection(video), GetSelection(audio), GetSelection(subtitles), GetSelection(container));
            return true;
        }
        finally
        {
            _isMediaSelectionOpen = false;
        }
    }

    private static ComboBox CreateTrackPicker(
        string header, IEnumerable<Aria2MediaTrack> tracks, bool defaultToBest, bool allowBestWithoutTracks = false)
    {
        Aria2MediaTrack[] available = tracks.Where(track => !string.IsNullOrWhiteSpace(track.Id)).ToArray();
        ComboBox picker = new() { Header = Strings.Get(header) };
        picker.Items.Add(new ComboBoxItem { Content = Strings.Get("MediaTrackNone"), Tag = "none" });
        if (available.Length > 0 || allowBestWithoutTracks)
        {
            picker.Items.Add(new ComboBoxItem { Content = Strings.Get("MediaTrackAutomatic"), Tag = "best" });
        }

        foreach (Aria2MediaTrack track in available)
        {
            string label = string.Join(" · ", new[]
            {
                int.TryParse(track.Height, out int height) && height > 0 ? $"{height}p" : null,
                track.Language is not ("und" or "") ? track.Language : null,
                track.Codec,
                long.TryParse(track.Bandwidth, out long bandwidth) && bandwidth > 0
                    ? $"{bandwidth / 1000d:0.#} kbps"
                    : null
            }.Where(value => !string.IsNullOrWhiteSpace(value)));
            picker.Items.Add(new ComboBoxItem
            {
                Content = string.IsNullOrEmpty(label) ? Strings.Format("MediaTrackNumber", picker.Items.Count - 1) : label,
                Tag = track.Id
            });
        }

        picker.SelectedIndex = defaultToBest && picker.Items.Count > 1 ? 1 : 0;
        return picker;
    }

    private static string GetSelection(ComboBox picker) => (picker.SelectedItem as ComboBoxItem)?.Tag as string ?? "none";
}
