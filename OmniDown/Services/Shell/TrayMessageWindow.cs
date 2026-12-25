using System;
using System.Runtime.InteropServices;

namespace OmniDown.Services.Shell;

/// <summary>
/// Lightweight pure-Win32 hidden top-level window that owns the system tray icon
/// and receives Shell_NotifyIcon callbacks plus TaskbarCreated broadcasts, without
/// requiring any WinUI XAML Window to exist.
/// </summary>
internal sealed class TrayMessageWindow : IDisposable
{
    private delegate nint WndProcDelegate(nint hWnd, uint msg, nint wParam, nint lParam);

    private readonly string _className;
    private readonly WndProcDelegate _wndProc;
    private readonly uint _taskbarCreatedMessage;
    private bool _isDisposed;

    public nint Handle { get; private set; }
    public uint TrayCallbackMessage { get; }

    public event Action<uint>? TrayCallbackReceived;
    public event EventHandler? TaskbarCreated;

    public TrayMessageWindow()
    {
        _className = $"OmniDown.TrayHost.{Guid.NewGuid():N}";
        _wndProc = WindowProc;
        TrayCallbackMessage = RegisterWindowMessage("OmniDown.TrayIcon.Callback");
        if (TrayCallbackMessage == 0)
        {
            TrayCallbackMessage = 0x8F41;
        }

        _taskbarCreatedMessage = RegisterWindowMessage("TaskbarCreated");

        nint hInstance = GetModuleHandle(null);
        WNDCLASSEX wc = new()
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            hInstance = hInstance,
            lpszClassName = _className
        };

        ushort atom = RegisterClassEx(in wc);
        if (atom == 0)
        {
            return;
        }

        // Hidden top-level window (not HWND_MESSAGE) so WM_TASKBARCREATED broadcasts arrive.
        Handle = CreateWindowEx(
            0,
            _className,
            "OmniDown Tray Host",
            0,
            0, 0, 0, 0,
            nint.Zero,
            nint.Zero,
            hInstance,
            nint.Zero);
    }

    private nint WindowProc(nint hWnd, uint msg, nint wParam, nint lParam)
    {
        if (msg == TrayCallbackMessage)
        {
            TrayCallbackReceived?.Invoke((uint)lParam.ToInt64());
            return 0;
        }

        if (_taskbarCreatedMessage != 0 && msg == _taskbarCreatedMessage)
        {
            TaskbarCreated?.Invoke(this, EventArgs.Empty);
            return 0;
        }

        return DefWindowProc(hWnd, msg, wParam, lParam);
    }

    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        _isDisposed = true;
        if (Handle != 0)
        {
            DestroyWindow(Handle);
            Handle = 0;
        }

        UnregisterClass(_className, GetModuleHandle(null));
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEX
    {
        public uint cbSize;
        public uint style;
        public nint lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public nint hInstance;
        public nint hIcon;
        public nint hCursor;
        public nint hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public nint hIconSm;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint GetModuleHandle(string? lpModuleName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint RegisterWindowMessage(string lpString);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassEx(in WNDCLASSEX lpwcx);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool UnregisterClass(string lpClassName, nint hInstance);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateWindowEx(
        uint dwExStyle,
        string lpClassName,
        string lpWindowName,
        uint dwStyle,
        int x,
        int y,
        int nWidth,
        int nHeight,
        nint hWndParent,
        nint hMenu,
        nint hInstance,
        nint lpParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyWindow(nint hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint DefWindowProc(nint hWnd, uint msg, nint wParam, nint lParam);
}
