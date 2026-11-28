using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using OmniDown.Services.Localization;
using OmniDown.Services.Rpc;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace OmniDown.Controls;

internal sealed class MediaTrackPicker : Grid
{
    private readonly ComboBox _video = CreatePicker("MediaVideoTrack");
    private readonly ComboBox _audio = CreatePicker("MediaAudioTrack");
    private readonly ComboBox _subtitles = CreatePicker("MediaSubtitleTrack");
    private readonly ComboBox _container = CreatePicker("MediaOutputFormat");
    private readonly Aria2MediaTrack[] _tracks;

    internal MediaTrackPicker(Aria2MediaStatus media, bool inline = false)
    {
        _tracks = media.Tracks.Where(track => !string.IsNullOrWhiteSpace(track.Id))
            .OrderByDescending(track => long.TryParse(track.Bandwidth, out long bandwidth) ? bandwidth : 0)
            .ToArray();
        ColumnSpacing = 12;
        RowSpacing = 8;
        ComboBox[] pickers = [_video, _audio, _subtitles, _container];
        for (int index = 0; index < pickers.Length; index++)
        {
            if (inline)
            {
                ColumnDefinitions.Add(new ColumnDefinition());
                SetColumn(pickers[index], index);
            }
            else
            {
                RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                SetRow(pickers[index], index);
            }
            Children.Add(pickers[index]);
        }

        SetTrackItems(_video, _tracks.Where(track => track.Type is "video" or "muxed"));
        _video.SelectedIndex = _video.Items.Count > 1 ? 1 : 0;
        UpdateAudioItems();
        SetTrackItems(_subtitles, _tracks.Where(track => track.Type == "subtitle"));
        _subtitles.SelectedIndex = Video == "none" && Audio == "none" && _subtitles.Items.Count > 1 ? 1 : 0;
        _container.Items.Add(new ComboBoxItem { Content = "MP4", Tag = "mp4" });
        _container.Items.Add(new ComboBoxItem { Content = "MKV", Tag = "mkv" });
        _container.SelectedIndex = 0;

        _video.SelectionChanged += (_, _) =>
        {
            UpdateAudioItems(Audio == "none");
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        };
        _audio.SelectionChanged += (_, _) => SelectionChanged?.Invoke(this, EventArgs.Empty);
        _subtitles.SelectionChanged += (_, _) => SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    internal event EventHandler? SelectionChanged;
    internal string Video => GetSelection(_video);
    internal string Audio => GetSelection(_audio);
    internal string Subtitles => GetSelection(_subtitles);
    internal string Format => GetSelection(_container);
    internal bool HasSelection => Video != "none" || Audio != "none" || Subtitles != "none";

    private void UpdateAudioItems(bool keepDisabled = false)
    {
        string previous = Audio;
        string video = Video;
        Aria2MediaTrack? selected = _tracks.FirstOrDefault(track => track.Id == video);
        IEnumerable<Aria2MediaTrack> audio = selected?.Type == "muxed"
            ? [selected]
            : _tracks.Where(track => track.Type == "audio" || (video == "none" && track.Type == "muxed"));
        SetTrackItems(_audio, audio);
        if (keepDisabled)
        {
            _audio.SelectedIndex = 0;
            return;
        }
        ComboBoxItem? preserved = _audio.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(item => previous != "none" && Equals(item.Tag, previous));
        if (preserved is not null)
        {
            _audio.SelectedItem = preserved;
        }
        else
        {
            _audio.SelectedIndex = _audio.Items.Count > 1 ? 1 : 0;
        }
    }

    private static ComboBox CreatePicker(string resource)
    {
        string header = Strings.Get(resource);
        ComboBox picker = new() { Header = header, HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(picker, header);
        AutomationProperties.SetAutomationId(picker, resource);
        return picker;
    }

    private static void SetTrackItems(ComboBox picker, IEnumerable<Aria2MediaTrack> tracks)
    {
        picker.Items.Clear();
        picker.Items.Add(new ComboBoxItem { Content = Strings.Get("MediaTrackNone"), Tag = "none" });
        foreach (Aria2MediaTrack track in tracks)
        {
            string label = DescribeTrack(track);
            picker.Items.Add(new ComboBoxItem
            {
                Content = string.IsNullOrEmpty(label) ? Strings.Format("MediaTrackNumber", picker.Items.Count) : label,
                Tag = track.Id
            });
        }
    }

    internal static string DescribeTrack(Aria2MediaTrack track) => string.Join(" · ", new[]
    {
        int.TryParse(track.Height, out int height) && height > 0 ? $"{height}p" : null,
        track.Language is not ("und" or "") ? track.Language : null,
        track.Codec,
        long.TryParse(track.Bandwidth, NumberStyles.None, CultureInfo.InvariantCulture, out long bandwidth) &&
            bandwidth > 0 ? $"{bandwidth / 1000d:0.#} kbps" : null
    }.Where(value => !string.IsNullOrWhiteSpace(value)));

    private static string GetSelection(ComboBox picker) =>
        (picker.SelectedItem as ComboBoxItem)?.Tag as string ?? "none";
}
