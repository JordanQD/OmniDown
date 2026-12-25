namespace OmniDown.Services.Shell;

using System.Runtime.InteropServices;

internal static class WindowVisibilityService
{
    public static void Hide(nint windowHandle)
    {
        ShowWindow(windowHandle, ShowWindowCommand.Hide);
    }

    public static void ShowAndActivate(nint windowHandle)
    {
        ShowWindow(windowHandle, ShowWindowCommand.Show);
        ShowWindow(windowHandle, ShowWindowCommand.Restore);
        SetForegroundWindow(windowHandle);
    }

    public static void TrimWorkingSet()
    {
        try
        {
            SetProcessWorkingSetSizeEx(GetCurrentProcess(), new nint(-1), new nint(-1), 0);
        }
        catch
        {
            // Best-effort physical memory trim when hidden to tray.
        }
    }

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(nint hWnd, ShowWindowCommand command);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint hWnd);

    [DllImport("kernel32.dll")]
    private static extern nint GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessWorkingSetSizeEx(nint hProcess, nint dwMinimumWorkingSetSize, nint dwMaximumWorkingSetSize, uint flags);

    private enum ShowWindowCommand
    {
        Hide = 0,
        Show = 5,
        Restore = 9
    }
}
