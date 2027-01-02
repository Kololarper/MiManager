using System.Runtime.InteropServices;
using MiManager.Diagnostics;
using MiManager.Host;
using MiManager.SystemIntegration;

namespace MiManager.WinUI.Tray;

/// <summary>
/// Pure Win32 <c>Shell_NotifyIconW</c> system tray icon with Explorer restart recovery (<c>TaskbarCreated</c>),
/// left/right click notifications, and Windows 11 toast/balloon click callbacks.
/// </summary>
public sealed class Win32NotifyIcon : IDisposable
{
    private const uint WM_USER = 0x0400;
    private const uint WM_TRAY = WM_USER + 42;

    private const uint WM_LBUTTONUP = 0x0202;
    private const uint WM_RBUTTONUP = 0x0205;
    private const uint WM_CONTEXTMENU = 0x007B;
    private const uint NIN_SELECT = WM_USER + 0;
    private const uint NIN_KEYSELECT = WM_USER + 1;
    private const uint NIN_BALLOONUSERCLICK = WM_USER + 5;

    private const uint NIM_ADD = 0x00;
    private const uint NIM_MODIFY = 0x01;
    private const uint NIM_DELETE = 0x02;

    private const uint NIF_MESSAGE = 0x01;
    private const uint NIF_ICON = 0x02;
    private const uint NIF_TIP = 0x04;
    private const uint NIF_INFO = 0x10;

    private const uint NIIF_NONE = 0x00;
    private const uint NIIF_INFO = 0x01;
    private const uint NIIF_WARNING = 0x02;
    private const uint NIIF_ERROR = 0x03;

    private delegate nint WndProcDelegate(nint hWnd, uint msg, nint wParam, nint lParam);

    private readonly uint _id;
    private readonly uint _taskbarCreatedMsg;
    private readonly WndProcDelegate _wndProc;
    private readonly string _className;
    private nint _hwnd;
    private nint _hIcon;
    private string _tip = "Mi Manager";
    private bool _added;
    private bool _disposed;
    private Action? _balloonClick;

    public event Action? LeftClicked;
    public event Action? RightClicked;

    public Win32NotifyIcon(uint id)
    {
        _id = id;
        _taskbarCreatedMsg = RegisterWindowMessageW("TaskbarCreated");
        _wndProc = WndProc;
        _className = $"MiManagerTrayWnd_{id}_{Guid.NewGuid():N}";

        var wc = new WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            hInstance = GetModuleHandleW(null),
            lpszClassName = _className,
        };
        _ = RegisterClassExW(ref wc);
        // Top-level invisible window (not HWND_MESSAGE) so it receives TaskbarCreated broadcast
        _hwnd = CreateWindowExW(0, _className, "", 0, 0, 0, 0, 0, 0, 0, wc.hInstance, 0);
    }

    public void Show(nint hIcon, string? tooltip = null)
    {
        if (_disposed) return;
        _hIcon = hIcon;
        if (tooltip is not null) _tip = ClampTip(tooltip);
        AddOrModify();
    }

    public void SetIcon(nint hIcon)
    {
        if (_disposed || hIcon == 0) return;
        _hIcon = hIcon;
        if (!_added) { AddOrModify(); return; }

        var data = BaseData();
        data.uFlags = NIF_ICON;
        data.hIcon = _hIcon;
        _ = Shell_NotifyIconW(NIM_MODIFY, ref data);
    }

    public void SetTooltip(string tooltip)
    {
        if (_disposed) return;
        string clamped = ClampTip(tooltip);
        if (string.Equals(clamped, _tip, StringComparison.Ordinal))
            return;
        _tip = clamped;
        if (!_added) return;

        var data = BaseData();
        data.uFlags = NIF_TIP;
        data.szTip = _tip;
        _ = Shell_NotifyIconW(NIM_MODIFY, ref data);
    }

    public void ShowBalloon(string title, string message, ToastSeverity severity, Action? onClick)
    {
        if (_disposed || !_added) return;
        _balloonClick = onClick;

        var data = BaseData();
        data.uFlags = NIF_INFO;
        data.szInfoTitle = title.Length <= 63 ? title : title[..63];
        data.szInfo = message.Length <= 255 ? message : message[..255];
        data.dwInfoFlags = severity switch
        {
            ToastSeverity.Info => NIIF_INFO,
            ToastSeverity.Warning => NIIF_WARNING,
            ToastSeverity.Error => NIIF_ERROR,
            _ => NIIF_NONE,
        };
        _ = Shell_NotifyIconW(NIM_MODIFY, ref data);
    }

    private void AddOrModify()
    {
        var data = BaseData();
        data.uFlags = NIF_MESSAGE | NIF_TIP | (_hIcon != 0 ? NIF_ICON : 0);
        data.uCallbackMessage = WM_TRAY;
        data.hIcon = _hIcon;
        data.szTip = _tip;

        if (!_added)
        {
            _added = Shell_NotifyIconW(NIM_ADD, ref data);
        }
        else
        {
            _ = Shell_NotifyIconW(NIM_MODIFY, ref data);
        }
    }

    private NOTIFYICONDATAW BaseData() => new()
    {
        cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
        hWnd = _hwnd,
        uID = _id,
        szTip = "",
        szInfo = "",
        szInfoTitle = "",
    };

    private static string ClampTip(string s) => s.Length <= 127 ? s : s[..127];

    private nint WndProc(nint hWnd, uint msg, nint wParam, nint lParam)
    {
        if (msg == _taskbarCreatedMsg && _taskbarCreatedMsg != 0 && _hIcon != 0)
        {
            _added = false;
            AddOrModify();
            return 0;
        }

        if (msg == WM_TRAY)
        {
            uint ev = (uint)(lParam.ToInt64() & 0xFFFF);
            switch (ev)
            {
                case WM_LBUTTONUP:
                case NIN_SELECT:
                case NIN_KEYSELECT:
                    UiDispatcher.Post(() => SafeInvoke(LeftClicked, "TrayLeftClick"));
                    return 0;
                case WM_RBUTTONUP:
                case WM_CONTEXTMENU:
                    UiDispatcher.Post(() => SafeInvoke(RightClicked, "TrayRightClick"));
                    return 0;
                case NIN_BALLOONUSERCLICK:
                    var cb = _balloonClick;
                    _balloonClick = null;
                    UiDispatcher.Post(() => SafeInvoke(cb, "TrayBalloonClick"));
                    return 0;
            }
        }

        return DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    private static void SafeInvoke(Action? act, string tag)
    {
        try { act?.Invoke(); }
        catch (Exception ex) { AppLog.Ex(tag, ex); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_added)
        {
            var data = BaseData();
            _ = Shell_NotifyIconW(NIM_DELETE, ref data);
            _added = false;
        }

        if (_hwnd != 0)
        {
            _ = DestroyWindow(_hwnd);
            _hwnd = 0;
        }
        _ = UnregisterClassW(_className, GetModuleHandleW(null));
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEXW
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

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATAW
    {
        public uint cbSize;
        public nint hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public nint hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public nint hBalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIconW(uint dwMessage, ref NOTIFYICONDATAW lpData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessageW(string lpString);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern ushort RegisterClassExW(ref WNDCLASSEXW lpwcx);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool UnregisterClassW(string lpClassName, nint hInstance);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint CreateWindowExW(
        uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle,
        int x, int y, int nWidth, int nHeight, nint hWndParent, nint hMenu, nint hInstance, nint lpParam);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(nint hWnd);

    [DllImport("user32.dll")]
    private static extern nint DefWindowProcW(nint hWnd, uint Msg, nint wParam, nint lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandleW(string? lpModuleName);
}
