using System.Runtime.InteropServices;
using XiControl.Contracts;
using XiControl.Diagnostics;
using XiControl.Extensions;
using XiControl.Localization;
using XiControl.SystemIntegration;
using XiControl.Ui;
using XiControl.WinUI.Helpers;
using XiControl.WinUI.Services;
using XiControl.Wmi;

namespace XiControl.WinUI.Tray;

/// <summary>
/// OS-native Windows 11 taskbar context menu (uses <c>uxtheme.dll</c> <c>SetPreferredAppMode</c> so Windows 11 DWM
/// renders rounded acrylic Fluent dark/light popup menus with zero XAML popup latency).
/// Consumes <see cref="IHardwareBackend"/> and <see cref="DeviceStateStore"/> exclusively.
/// </summary>
public sealed class Win32TrayMenu : IDisposable
{
    private const uint MF_STRING = 0x0000;
    private const uint MF_CHECKED = 0x0008;
    private const uint MF_POPUP = 0x0010;
    private const uint MF_GRAYED = 0x0001;
    private const uint MF_DISABLED = 0x0002;
    private const uint MF_SEPARATOR = 0x0800;

    private const uint TPM_RIGHTBUTTON = 0x0002;
    private const uint TPM_RETURNCMD = 0x0100;
    private const uint TPM_BOTTOMALIGN = 0x0020;

    private readonly IHardwareBackend _backend;
    private readonly DeviceStateStore _store;
    private readonly string _className;
    private readonly WndProcDelegate _wndProc;
    private nint _hwnd;
    private bool _showing;
    private bool _disposed;

    public Action? OpenQuickSettings;
    public Action? ShowMonitor;
    public Action? OpenSettings;
    public Action? ExitRequested;
    public Func<bool> MonitorVisible = () => false;
    public Func<bool> MonitorClickThrough = () => false;
    public Action? DisableMonitorClickThrough;

    private delegate nint WndProcDelegate(nint hWnd, uint msg, nint wParam, nint lParam);

    public Win32TrayMenu(IHardwareBackend backend, DeviceStateStore store)
    {
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));
        _store = store ?? throw new ArgumentNullException(nameof(store));

        EnableDarkModeMenus();
        RefreshTheme();

        _wndProc = DefWindowProcW;
        _className = $"XiControlMenuHost_{Guid.NewGuid():N}";
        var wc = new WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            hInstance = GetModuleHandleW(null),
            lpszClassName = _className,
        };
        _ = RegisterClassExW(ref wc);
        _hwnd = CreateWindowExW(0, _className, "", 0, 0, 0, 0, 0, 0, 0, wc.hInstance, 0);
    }

    public static void EnableDarkModeMenus()
    {
        try
        {
            _ = SetPreferredAppMode(1 /* AllowDark */);
            FlushMenuThemes();
        }
        catch { /* Windows 10 older build fallback */ }
    }

    public void RefreshTheme()
    {
        try
        {
            _ = SetPreferredAppMode(Theme.IsDark() ? 2 /* ForceDark */ : 3 /* ForceLight */);
            FlushMenuThemes();
        }
        catch { /* ignore */ }
    }

    public void ShowAtCursor()
    {
        if (_disposed || _hwnd == 0 || _showing) return;
        _showing = true;
        WindowInterop.GetCursorPos(out var pt);

        _ = Task.Run(async () =>
        {
            try
            {
                var refresh = _backend.ExecuteAsync(new RefreshHardwareStateCommand(SyncCareFromFirmware: true)).AsTask();
                _ = await Task.WhenAny(refresh, Task.Delay(250)).ConfigureAwait(false);
            }
            catch (Exception ex) { AppLog.Ex("Win32TrayMenu.Refresh", ex); }
        }).ContinueWith(_ =>
        {
            UiDispatcher.Post(() =>
            {
                try { ShowPreparedMenu(pt, _backend.CurrentSnapshot); }
                finally { _showing = false; }
            });
        });
    }

    private void ShowPreparedMenu(WindowInterop.POINT pt, BackendSnapshot snapshot)
    {
        if (_disposed || _hwnd == 0) return;

        RefreshTheme();

        var cfg = snapshot.Config;
        var state = snapshot.State;
        var caps = snapshot.Capabilities;
        var current = state.ActivePerfMode;

        var actions = new Dictionary<uint, Action>();
        uint nextId = 100;

        nint hMenu = CreatePopupMenu();
        nint hPerfMenu = CreatePopupMenu();
        nint hLangMenu = CreatePopupMenu();
        bool perfAttached = false;
        bool langAttached = false;

        try
        {
            if (hMenu == 0 || hPerfMenu == 0 || hLangMenu == 0)
                return;

            uint AddItem(nint menu, string text, Action onClick, bool isChecked = false, bool isEnabled = true)
            {
                uint id = nextId++;
                uint flags = MF_STRING;
                if (isChecked) flags |= MF_CHECKED;
                if (!isEnabled) flags |= MF_GRAYED | MF_DISABLED;
                _ = AppendMenuW(menu, flags, id, text);
                actions[id] = onClick;
                return id;
            }

            AddItem(hMenu, ForkLoc.T("ext.home.quickpanel"), () => OpenQuickSettings?.Invoke());
            AddItem(hMenu, Loc.T("menu.monitor"), () => ShowMonitor?.Invoke(), MonitorVisible());
            if (MonitorClickThrough())
                AddItem(hMenu, "Disable monitor click-through", () => DisableMonitorClickThrough?.Invoke());
            _ = AppendMenuW(hMenu, MF_SEPARATOR, 0, null);

            AddItem(hMenu, Loc.T("menu.charge", cfg.CareLimitPercent),
                () => _ = _backend.ExecuteAsync(new ToggleChargeCareCommand()),
                cfg.ChargeCareEnabled);
            AddItem(hMenu, Loc.T("menu.travel", cfg.TravelLimitPercent),
                () => _ = _backend.ExecuteAsync(new SetTravelModeCommand(!cfg.TravelModeEnabled)),
                cfg.TravelModeEnabled,
                cfg.ChargeCareEnabled);

            if (cfg.OwlFeatureEnabled)
                AddItem(hMenu, Loc.T("menu.owl"),
                    () => _ = _backend.ExecuteAsync(new ToggleAwakeCommand()),
                    cfg.AwakeActive);

            if (cfg.RefreshRateFeatureEnabled)
                AddItem(hMenu, Loc.T("menu.hz", cfg.AcRefreshRateHz, cfg.BatteryRefreshRateHz),
                    () => _ = _backend.ExecuteAsync(new SetAutoRefreshRateCommand(!cfg.AutoRefreshRateEnabled)),
                    cfg.AutoRefreshRateEnabled);

            // Performance modes submenu
            string currentName = current is PerfMode cm && PerfModeInfo.LocalizationKey(cm) is string mk ? Loc.T(mk) : "—";
            if (state.VisiblePerfModes.Length == 0)
            {
                _ = AppendMenuW(hPerfMenu, MF_STRING | MF_GRAYED | MF_DISABLED, nextId++,
                    snapshot.Revision == 0 ? "Connecting…" : "—");
            }
            else
            {
                foreach (var mode in state.VisiblePerfModes)
                {
                    var m = mode;
                    AddItem(hPerfMenu, Loc.T(PerfModeInfo.LocalizationKey(m) ?? "mode.auto"),
                        () => _ = _backend.ExecuteAsync(new SetPerfModeCommand(m)),
                        current == m);
                }
            }
            perfAttached = AppendMenuW(hMenu, MF_POPUP, (nuint)hPerfMenu, $"{Loc.T("menu.perf")}:  {currentName}");

            // Language submenu (EN / RU / ZH / ES / FR)
            string curLang = cfg.Language;
            foreach (var lang in caps.AvailableLanguages)
            {
                string code = lang.Culture;
                AddItem(hLangMenu, lang.Name,
                    () => _ = _backend.ExecuteAsync(new SetLanguageCommand(code)),
                    string.Equals(code, curLang, StringComparison.OrdinalIgnoreCase));
            }
            langAttached = AppendMenuW(hMenu, MF_POPUP, (nuint)hLangMenu, Loc.T("settings.language"));

            _ = AppendMenuW(hMenu, MF_SEPARATOR, 0, null);
            AddItem(hMenu, Loc.T("menu.settings") + "…", () => OpenSettings?.Invoke());
            _ = AppendMenuW(hMenu, MF_SEPARATOR, 0, null);
            AddItem(hMenu, Loc.T("menu.exit"), () => ExitRequested?.Invoke());

            _ = SetForegroundWindow(_hwnd);
            uint cmd = TrackPopupMenuEx(hMenu, TPM_RIGHTBUTTON | TPM_RETURNCMD | TPM_BOTTOMALIGN, pt.X, pt.Y, _hwnd, 0);
            _ = PostMessageW(_hwnd, 0 /* WM_NULL */, 0, 0);

            if (cmd != 0 && actions.TryGetValue(cmd, out var act))
                act();
        }
        finally
        {
            if (!perfAttached && hPerfMenu != 0) _ = DestroyMenu(hPerfMenu);
            if (!langAttached && hLangMenu != 0) _ = DestroyMenu(hLangMenu);
            if (hMenu != 0) _ = DestroyMenu(hMenu);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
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

    [DllImport("uxtheme.dll", EntryPoint = "#135", SetLastError = true)]
    private static extern int SetPreferredAppMode(int preferredAppMode);

    [DllImport("uxtheme.dll", EntryPoint = "#136", SetLastError = true)]
    private static extern void FlushMenuThemes();

    [DllImport("user32.dll")]
    private static extern nint CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool AppendMenuW(nint hMenu, uint uFlags, nuint uIDNewItem, string? lpNewItem);

    [DllImport("user32.dll")]
    private static extern uint TrackPopupMenuEx(nint hmenu, uint fuFlags, int x, int y, nint hwnd, nint lptpm);

    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(nint hMenu);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint hWnd);

    [DllImport("user32.dll")]
    private static extern bool PostMessageW(nint hWnd, uint Msg, nint wParam, nint lParam);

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
