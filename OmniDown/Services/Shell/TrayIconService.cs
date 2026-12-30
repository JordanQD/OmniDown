using Microsoft.UI.Xaml.Controls;
using System;
using WinUIEx;

namespace OmniDown.Services.Shell;

internal sealed class TrayIconService : IDisposable
{
    private static readonly Guid TrayIconGuid = ResolveTrayIconGuid();

    private static Guid ResolveTrayIconGuid()
    {
        try
        {
            if (string.Equals(Windows.ApplicationModel.Package.Current.Id.Name, "OmniDown.Dev", StringComparison.OrdinalIgnoreCase))
            {
                return new Guid("9B2E5A14-3C8D-4F71-B620-5E1A8D3C9F42");
            }
        }
        catch
        {
        }

        return new Guid("7E4D9C2B-6F5A-4B18-9A3E-2D8F1C4E6B90");
    }

    private readonly TrayIcon _trayIcon;
    private readonly Func<bool> _isEngineRunning;
    private string _resumeAllText = "Resume all";
    private string _pauseAllText = "Pause all";
    private string _settingsText = "Settings";
    private string _exitText = "Exit";
    private bool _isDisposed;

    public event EventHandler? ShowRequested;
    public event EventHandler? ResumeAllRequested;
    public event EventHandler? PauseAllRequested;
    public event EventHandler? OpenSettingsRequested;
    public event EventHandler? ExitRequested;

    public TrayIconService(string iconPath, Func<bool> isEngineRunning)
    {
        _isEngineRunning = isEngineRunning;
        _trayIcon = new TrayIcon(TrayIconGuid, iconPath, "OmniDown");
        _trayIcon.Selected += OnTrayIconSelected;
        _trayIcon.ContextMenu += OnTrayIconContextMenu;
        _trayIcon.IsVisible = true;
    }

    public void UpdateLabels(
        string tooltipText,
        string resumeAllText,
        string pauseAllText,
        string settingsText,
        string exitText)
    {
        if (_isDisposed)
        {
            return;
        }

        _trayIcon.Tooltip = string.IsNullOrWhiteSpace(tooltipText) ? "OmniDown" : tooltipText;
        _resumeAllText = string.IsNullOrWhiteSpace(resumeAllText) ? "Resume all" : resumeAllText;
        _pauseAllText = string.IsNullOrWhiteSpace(pauseAllText) ? "Pause all" : pauseAllText;
        _settingsText = string.IsNullOrWhiteSpace(settingsText) ? "Settings" : settingsText;
        _exitText = string.IsNullOrWhiteSpace(exitText) ? "Exit" : exitText;
    }

    private void OnTrayIconSelected(TrayIcon sender, TrayIconEventArgs args)
    {
        if (_isDisposed)
        {
            return;
        }

        ShowRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnTrayIconContextMenu(TrayIcon sender, TrayIconEventArgs args)
    {
        if (_isDisposed)
        {
            return;
        }

        bool engineRunning = _isEngineRunning();
        MenuFlyout flyout = new();

        MenuFlyoutItem resumeAllItem = new()
        {
            Text = _resumeAllText,
            Icon = new FontIcon { Glyph = "\uE768" },
            IsEnabled = engineRunning
        };
        resumeAllItem.Click += (_, _) => ResumeAllRequested?.Invoke(this, EventArgs.Empty);
        flyout.Items.Add(resumeAllItem);

        MenuFlyoutItem pauseAllItem = new()
        {
            Text = _pauseAllText,
            Icon = new FontIcon { Glyph = "\uE769" },
            IsEnabled = engineRunning
        };
        pauseAllItem.Click += (_, _) => PauseAllRequested?.Invoke(this, EventArgs.Empty);
        flyout.Items.Add(pauseAllItem);

        flyout.Items.Add(new MenuFlyoutSeparator());

        MenuFlyoutItem settingsItem = new()
        {
            Text = _settingsText,
            Icon = new FontIcon { Glyph = "\uE713" }
        };
        settingsItem.Click += (_, _) => OpenSettingsRequested?.Invoke(this, EventArgs.Empty);
        flyout.Items.Add(settingsItem);

        flyout.Items.Add(new MenuFlyoutSeparator());

        MenuFlyoutItem exitItem = new()
        {
            Text = _exitText,
            Icon = new FontIcon { Glyph = "\uE8BB" }
        };
        exitItem.Click += (_, _) => ExitRequested?.Invoke(this, EventArgs.Empty);
        flyout.Items.Add(exitItem);

        args.Flyout = flyout;
    }

    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        _isDisposed = true;
        _trayIcon.Selected -= OnTrayIconSelected;
        _trayIcon.ContextMenu -= OnTrayIconContextMenu;
        _trayIcon.CloseFlyout();
        _trayIcon.IsVisible = false;
        _trayIcon.Dispose();
    }
}
