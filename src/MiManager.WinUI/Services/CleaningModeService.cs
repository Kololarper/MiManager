using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using MiManager.Contracts;
using MiManager.Diagnostics;
using MiManager.Extensions;
using MiManager.WinUI.Helpers;

namespace MiManager.WinUI.Services;

/// <summary>
/// Safe, session-scoped Cleaning Mode controller:
/// <list type="bullet">
///   <item>Blocks keyboard via <c>WH_KEYBOARD_LL</c> (swallows keys; Windows <c>Ctrl+Alt+Del</c> always stays alive).</item>
///   <item>Blocks mouse &amp; touchpad input via <c>WH_MOUSE_LL</c>.</item>
///   <item>Toggles touchscreen via <see cref="ToggleTouchscreenCommand"/> and remembers its pre-lock state to restore automatically.</item>
///   <item>When all available inputs are locked (keyboard + mouse + touchscreen, or keyboard + mouse on non-touch laptops),
///   starts a 2-minute countdown overlay and automatically unlocks everything when finished.</item>
/// </list>
/// Hooks live on a dedicated Win32 message-loop thread and vanish automatically if the process terminates.
/// </summary>
internal sealed class CleaningModeService : IDisposable
{
    public const int CleaningDurationSeconds = 120;
    private const string OverlayClassName = "MiManagerCleaningOverlay";
    private const double OverlayWidthDip = 320;
    private const double OverlayHeightDip = 148;
    private const double OverlayCornerDip = 20;

    private readonly IHardwareBackend _backend;
    private readonly DispatcherQueue _dispatcher;
    private readonly Func<bool> _isTouchscreenAvailable;
    private readonly Func<bool> _isTouchscreenCurrentlyOn;

    private readonly object _hookLock = new();
    private Thread? _hookThread;
    private uint _hookThreadId;
    private nint _kbdHook;
    private nint _mouseHook;
    private LowLevelProc? _kbdProc;
    private LowLevelProc? _mouseProc;
    private volatile bool _kbdBlocked;
    private volatile bool _mouseBlocked;
    private volatile bool _hookThreadRunning;
    private ManualResetEventSlim? _hookReady;

    private bool _touchscreenLocked;
    private bool _touchscreenWasOnBeforeLock;
    private bool _touchscreenOpInFlight;

    private long _timerEndTick;
    private int _lastOverlaySecond = -1;
    private DispatcherQueueTimer? _countdownTimer;
    private nint _overlayHwnd;
    private bool _overlayClassRegistered;
    private Bitmap? _overlayBitmap;
    private volatile bool _disposed;

    public event Action? StateChanged;

    public bool KeyboardLocked => _kbdBlocked;
    public bool MouseLocked => _mouseBlocked;
    public bool TouchscreenLocked => _touchscreenLocked;
    public bool IsAnyLocked => _kbdBlocked || _mouseBlocked || _touchscreenLocked;
    public bool IsTimerRunning => _timerEndTick > 0;

    public int RemainingSeconds
    {
        get
        {
            long end = Volatile.Read(ref _timerEndTick);
            if (end <= 0) return 0;
            long remMs = end - Environment.TickCount64;
            return remMs <= 0 ? 0 : (int)Math.Ceiling(remMs / 1000.0);
        }
    }

    public CleaningModeService(
        IHardwareBackend backend,
        DispatcherQueue dispatcher,
        Func<bool> isTouchscreenAvailable,
        Func<bool> isTouchscreenCurrentlyOn)
    {
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _isTouchscreenAvailable = isTouchscreenAvailable ?? (() => false);
        _isTouchscreenCurrentlyOn = isTouchscreenCurrentlyOn ?? (() => false);
    }

    public void SetKeyboardLocked(bool locked)
    {
        if (_disposed || _kbdBlocked == locked) return;
        _kbdBlocked = locked;
        SyncHooks();
        EvaluateTimerState();
        StateChanged?.Invoke();
    }

    public void SetMouseLocked(bool locked)
    {
        if (_disposed || _mouseBlocked == locked) return;
        _mouseBlocked = locked;
        SyncHooks();
        EvaluateTimerState();
        StateChanged?.Invoke();
    }

    public void SetTouchscreenLocked(bool locked)
    {
        if (_disposed || _touchscreenLocked == locked || _touchscreenOpInFlight) return;
        if (locked && !_isTouchscreenAvailable()) return;

        if (locked)
        {
            bool wasOn = _isTouchscreenCurrentlyOn();
            _touchscreenWasOnBeforeLock = wasOn;
            _touchscreenLocked = true;
            if (wasOn)
            {
                _touchscreenOpInFlight = true;
                _ = Task.Run(async () =>
                {
                    try { await _backend.ExecuteAsync(new ToggleTouchscreenCommand()).ConfigureAwait(false); }
                    catch (Exception ex) { AppLog.Ex("CleaningMode.DisableTouchscreen", ex); }
                    finally { _touchscreenOpInFlight = false; }
                });
            }
        }
        else
        {
            RestoreTouchscreenIfNeeded();
        }

        EvaluateTimerState();
        StateChanged?.Invoke();
    }

    public void StartFullCleaning()
    {
        if (_disposed) return;
        _kbdBlocked = true;
        _mouseBlocked = true;
        SyncHooks();

        if (_isTouchscreenAvailable() && !_touchscreenLocked)
        {
            bool wasOn = _isTouchscreenCurrentlyOn();
            _touchscreenWasOnBeforeLock = wasOn;
            _touchscreenLocked = true;
            if (wasOn && !_touchscreenOpInFlight)
            {
                _touchscreenOpInFlight = true;
                _ = Task.Run(async () =>
                {
                    try { await _backend.ExecuteAsync(new ToggleTouchscreenCommand()).ConfigureAwait(false); }
                    catch (Exception ex) { AppLog.Ex("CleaningMode.StartFullDisableTouchscreen", ex); }
                    finally { _touchscreenOpInFlight = false; }
                });
            }
        }

        EvaluateTimerState();
        StateChanged?.Invoke();
    }

    public void UnlockAll()
    {
        StopTimerAndOverlay();
        _kbdBlocked = false;
        _mouseBlocked = false;
        SyncHooks();
        RestoreTouchscreenIfNeeded();
        if (!_disposed)
            StateChanged?.Invoke();
    }

    private void RestoreTouchscreenIfNeeded()
    {
        if (!_touchscreenLocked) return;
        bool shouldReEnable = _touchscreenWasOnBeforeLock;
        _touchscreenLocked = false;
        _touchscreenWasOnBeforeLock = false;
        if (shouldReEnable && !_isTouchscreenCurrentlyOn())
        {
            _ = Task.Run(async () =>
            {
                try { await _backend.ExecuteAsync(new ToggleTouchscreenCommand()).ConfigureAwait(false); }
                catch (Exception ex) { AppLog.Ex("CleaningMode.RestoreTouchscreen", ex); }
            });
        }
    }

    private void EvaluateTimerState()
    {
        bool touchSatisfied = !_isTouchscreenAvailable() || _touchscreenLocked;
        bool allLocked = _kbdBlocked && _mouseBlocked && touchSatisfied;

        if (allLocked)
        {
            if (Volatile.Read(ref _timerEndTick) <= 0)
                StartTimerAndOverlay();
        }
        else
        {
            StopTimerAndOverlay();
        }
    }

    private void StartTimerAndOverlay()
    {
        Volatile.Write(ref _timerEndTick, Environment.TickCount64 + CleaningDurationSeconds * 1000L);
        _lastOverlaySecond = CleaningDurationSeconds;
        _dispatcher.TryEnqueue(() =>
        {
            if (_disposed || Volatile.Read(ref _timerEndTick) <= 0) return;
            EnsureCountdownTimer();
            ShowOrUpdateOverlay(RemainingSeconds);
            _countdownTimer?.Start();
        });
    }

    private void StopTimerAndOverlay()
    {
        Volatile.Write(ref _timerEndTick, 0);
        _lastOverlaySecond = -1;
        _dispatcher.TryEnqueue(() =>
        {
            _countdownTimer?.Stop();
            HideOverlay();
        });
    }

    private void EnsureCountdownTimer()
    {
        if (_countdownTimer is not null) return;
        _countdownTimer = _dispatcher.CreateTimer();
        _countdownTimer.Interval = TimeSpan.FromMilliseconds(250);
        _countdownTimer.IsRepeating = true;
        _countdownTimer.Tick += (_, _) =>
        {
            if (_disposed || Volatile.Read(ref _timerEndTick) <= 0)
            {
                _countdownTimer.Stop();
                HideOverlay();
                return;
            }

            int rem = RemainingSeconds;
            if (rem <= 0)
            {
                UnlockAll();
                return;
            }

            if (rem != _lastOverlaySecond)
            {
                _lastOverlaySecond = rem;
                ShowOrUpdateOverlay(rem);
                StateChanged?.Invoke();
            }
        };
    }

    private void SyncHooks()
    {
        lock (_hookLock)
        {
            bool needThread = !_disposed && (_kbdBlocked || _mouseBlocked);
            if (!needThread)
            {
                StopHookThreadLocked();
                return;
            }

            if (!_hookThreadRunning)
                StartHookThreadLocked();
            else if (_hookThreadId != 0)
                PostThreadMessageW(_hookThreadId, WM_APP_SYNC_HOOKS, 0, 0);
        }
    }

    private void StartHookThreadLocked()
    {
        _hookReady?.Dispose();
        _hookReady = new ManualResetEventSlim(false);
        _hookThreadRunning = true;

        _hookThread = new Thread(HookThreadMain)
        {
            IsBackground = true,
            Name = "MiManager.CleaningHooks",
        };
        _hookThread.SetApartmentState(ApartmentState.STA);
        _hookThread.Start();
        _hookReady.Wait(TimeSpan.FromSeconds(2));
    }

    private void StopHookThreadLocked()
    {
        uint tid = _hookThreadId;
        var thread = _hookThread;
        _hookThread = null;
        _hookThreadId = 0;
        _hookThreadRunning = false;

        if (tid != 0)
            PostThreadMessageW(tid, WM_QUIT, 0, 0);
        if (thread is not null && thread.IsAlive && thread != Thread.CurrentThread)
            thread.Join(TimeSpan.FromSeconds(1));
    }

    private void HookThreadMain()
    {
        _hookThreadId = GetCurrentThreadId();
        _kbdProc = KeyboardHookCallback;
        _mouseProc = MouseHookCallback;
        // Force creation of the thread message queue before signaling ready.
        PeekMessageW(out _, 0, 0, 0, PM_NOREMOVE);
        ApplyHooksOnThread();
        _hookReady?.Set();

        try
        {
            while (GetMessageW(out var msg, 0, 0, 0) > 0)
            {
                if (msg.message == WM_APP_SYNC_HOOKS)
                    ApplyHooksOnThread();
            }
        }
        finally
        {
            UnhookAllOnThread();
        }
    }

    private void ApplyHooksOnThread()
    {
        nint hMod = GetModuleHandleW(null);
        if (_kbdBlocked && _kbdHook == 0 && _kbdProc is not null)
            _kbdHook = SetWindowsHookExW(WH_KEYBOARD_LL, _kbdProc, hMod, 0);
        else if (!_kbdBlocked && _kbdHook != 0)
        {
            UnhookWindowsHookEx(_kbdHook);
            _kbdHook = 0;
        }

        if (_mouseBlocked && _mouseHook == 0 && _mouseProc is not null)
            _mouseHook = SetWindowsHookExW(WH_MOUSE_LL, _mouseProc, hMod, 0);
        else if (!_mouseBlocked && _mouseHook != 0)
        {
            UnhookWindowsHookEx(_mouseHook);
            _mouseHook = 0;
        }
    }

    private void UnhookAllOnThread()
    {
        if (_kbdHook != 0) { UnhookWindowsHookEx(_kbdHook); _kbdHook = 0; }
        if (_mouseHook != 0) { UnhookWindowsHookEx(_mouseHook); _mouseHook = 0; }
    }

    private nint KeyboardHookCallback(int nCode, nint wParam, nint lParam)
    {
        if (nCode >= 0 && _kbdBlocked)
            return 1;
        return CallNextHookEx(_kbdHook, nCode, wParam, lParam);
    }

    private nint MouseHookCallback(int nCode, nint wParam, nint lParam)
    {
        if (nCode >= 0 && _mouseBlocked)
            return 1;
        return CallNextHookEx(_mouseHook, nCode, wParam, lParam);
    }

    private void EnsureOverlayWindow()
    {
        if (_overlayHwnd != 0) return;
        nint hInstance = GetModuleHandleW(null);
        if (!_overlayClassRegistered)
        {
            var wc = new WNDCLASSEXW
            {
                cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
                lpfnWndProc = DefWindowProcPtr,
                hInstance = hInstance,
                lpszClassName = OverlayClassName,
            };
            RegisterClassExW(ref wc);
            _overlayClassRegistered = true;
        }

        _overlayHwnd = CreateWindowExW(
            WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE,
            OverlayClassName,
            "",
            WS_POPUP,
            0, 0, 1, 1,
            0, 0, hInstance, 0);
    }

    private void ShowOrUpdateOverlay(int remainingSec)
    {
        EnsureOverlayWindow();
        if (_overlayHwnd == 0) return;

        var b = WindowInterop.GetOsdMonitorBounds("active");
        double scale = b.Scale > 0 ? b.Scale : 1.0;
        int wPx = (int)Math.Round(OverlayWidthDip * scale);
        int hPx = (int)Math.Round(OverlayHeightDip * scale);
        int x = b.WorkArea.Left + (b.WorkArea.Width - wPx) / 2;
        int y = b.WorkArea.Top + (int)Math.Round((b.WorkArea.Height - hPx) * 0.45);

        var old = _overlayBitmap;
        _overlayBitmap = RenderOverlayBitmap(remainingSec, wPx, hPx, (float)scale);
        old?.Dispose();

        nint screenDc = GetDC(0);
        nint memDc = CreateCompatibleDC(screenDc);
        nint hBmp = _overlayBitmap.GetHbitmap(Color.FromArgb(0));
        nint prev = SelectObject(memDc, hBmp);
        try
        {
            var ptSrc = new POINT { x = 0, y = 0 };
            var ptDst = new POINT { x = x, y = y };
            var size = new SIZE { cx = wPx, cy = hPx };
            var blend = new BLENDFUNCTION
            {
                BlendOp = AC_SRC_OVER,
                BlendFlags = 0,
                SourceConstantAlpha = 255,
                AlphaFormat = AC_SRC_ALPHA,
            };
            _ = UpdateLayeredWindow(_overlayHwnd, screenDc, ref ptDst, ref size, memDc, ref ptSrc, 0, ref blend, ULW_ALPHA);
        }
        finally
        {
            SelectObject(memDc, prev);
            DeleteObject(hBmp);
            DeleteDC(memDc);
            ReleaseDC(0, screenDc);
        }

        SetWindowPos(_overlayHwnd, HWND_TOPMOST, x, y, wPx, hPx, SWP_NOACTIVATE | SWP_SHOWWINDOW);
    }

    private void HideOverlay()
    {
        if (_overlayHwnd != 0)
            ShowWindow(_overlayHwnd, SW_HIDE);
    }

    private static Bitmap RenderOverlayBitmap(int remainingSec, int wPx, int hPx, float s)
    {
        var bmp = new Bitmap(wPx, hPx, PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.Clear(Color.Transparent);

        float radius = (float)OverlayCornerDip * s;
        using (var bgPath = CreateRoundedRect(0.5f, 0.5f, wPx - 1f, hPx - 1f, radius))
        using (var bgBrush = new SolidBrush(Color.FromArgb(215, 16, 16, 20)))
        {
            g.FillPath(bgBrush, bgPath);
        }

        using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };

        using (var titleFont = new Font("Segoe UI Semibold", 13.5f * s, FontStyle.Regular, GraphicsUnit.Pixel))
        using (var titleBrush = new SolidBrush(Color.FromArgb(220, 255, 255, 255)))
        {
            g.DrawString(ForkLoc.T("ext.qp.cleaning.overlay.title"), titleFont, titleBrush, new RectangleF(16f * s, 16f * s, wPx - 32f * s, 24f * s), sf);
        }

        string clock = $"{remainingSec / 60:00}:{remainingSec % 60:00}";
        using (var clockFont = new Font("Segoe UI Semibold", 44f * s, FontStyle.Regular, GraphicsUnit.Pixel))
        {
            g.DrawString(clock, clockFont, Brushes.White, new RectangleF(0, 40f * s, wPx, 58f * s), sf);
        }

        float barW = wPx - 56f * s;
        float barH = 6f * s;
        float barX = (wPx - barW) / 2f;
        float barY = 104f * s;
        using (var track = CreateRoundedRect(barX, barY, barW, barH, barH / 2f))
        using (var trackBrush = new SolidBrush(Color.FromArgb(72, 255, 255, 255)))
            g.FillPath(trackBrush, track);

        double frac = Math.Clamp(remainingSec / (double)CleaningDurationSeconds, 0.0, 1.0);
        float fillW = (float)(barW * frac);
        if (fillW > 0.5f)
        {
            using var fill = CreateRoundedRect(barX, barY, Math.Max(fillW, barH), barH, barH / 2f);
            g.FillPath(Brushes.White, fill);
        }

        using (var subFont = new Font("Segoe UI", 11.5f * s, FontStyle.Regular, GraphicsUnit.Pixel))
        using (var subBrush = new SolidBrush(Color.FromArgb(185, 255, 255, 255)))
        {
            g.DrawString(ForkLoc.T("ext.qp.cleaning.overlay.sub"), subFont, subBrush, new RectangleF(16f * s, 116f * s, wPx - 32f * s, 22f * s), sf);
        }

        return bmp;
    }

    private static GraphicsPath CreateRoundedRect(float x, float y, float w, float h, float r)
    {
        float d = Math.Min(r * 2f, Math.Min(w, h));
        var path = new GraphicsPath();
        path.AddArc(x, y, d, d, 180f, 90f);
        path.AddArc(x + w - d, y, d, d, 270f, 90f);
        path.AddArc(x + w - d, y + h - d, d, d, 0f, 90f);
        path.AddArc(x, y + h - d, d, d, 90f, 90f);
        path.CloseFigure();
        return path;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Volatile.Write(ref _timerEndTick, 0);
        _lastOverlaySecond = -1;
        _countdownTimer?.Stop();
        _countdownTimer = null;

        _kbdBlocked = false;
        _mouseBlocked = false;
        lock (_hookLock)
        {
            StopHookThreadLocked();
        }
        _hookReady?.Dispose();
        _hookReady = null;

        RestoreTouchscreenIfNeeded();

        _overlayBitmap?.Dispose();
        _overlayBitmap = null;
        if (_overlayHwnd != 0)
        {
            DestroyWindow(_overlayHwnd);
            _overlayHwnd = 0;
        }
    }

    private delegate nint LowLevelProc(int nCode, nint wParam, nint lParam);

    private static readonly nint DefWindowProcPtr = GetProcAddress(GetModuleHandleW("user32.dll"), "DefWindowProcW");
    private static readonly nint HWND_TOPMOST = -1;

    private const int WH_KEYBOARD_LL = 13;
    private const int WH_MOUSE_LL = 14;
    private const uint WM_QUIT = 0x0012;
    private const uint WM_APP_SYNC_HOOKS = 0x8001;
    private const uint PM_NOREMOVE = 0x0000;

    private const uint WS_POPUP = 0x80000000;
    private const uint WS_EX_TOPMOST = 0x00000008;
    private const uint WS_EX_TRANSPARENT = 0x00000020;
    private const uint WS_EX_TOOLWINDOW = 0x00000080;
    private const uint WS_EX_LAYERED = 0x00080000;
    private const uint WS_EX_NOACTIVATE = 0x08000000;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;
    private const int SW_HIDE = 0;
    private const byte AC_SRC_OVER = 0x00;
    private const byte AC_SRC_ALPHA = 0x01;
    private const uint ULW_ALPHA = 0x00000002;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int x; public int y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct SIZE { public int cx; public int cy; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public nint hwnd;
        public uint message;
        public nint wParam;
        public nint lParam;
        public uint time;
        public POINT pt;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct BLENDFUNCTION
    {
        public byte BlendOp;
        public byte BlendFlags;
        public byte SourceConstantAlpha;
        public byte AlphaFormat;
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

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandleW(string? lpModuleName);

    [DllImport("kernel32.dll", CharSet = CharSet.Ansi)]
    private static extern nint GetProcAddress(nint hModule, string lpProcName);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint SetWindowsHookExW(int idHook, LowLevelProc lpfn, nint hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(nint hhk);

    [DllImport("user32.dll")]
    private static extern nint CallNextHookEx(nint hhk, int nCode, nint wParam, nint lParam);

    [DllImport("user32.dll")]
    private static extern int GetMessageW(out MSG lpMsg, nint hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll")]
    private static extern bool PeekMessageW(out MSG lpMsg, nint hWnd, uint wMsgFilterMin, uint wMsgFilterMax, uint wRemoveMsg);

    [DllImport("user32.dll")]
    private static extern bool PostThreadMessageW(uint idThread, uint Msg, nint wParam, nint lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern ushort RegisterClassExW(ref WNDCLASSEXW lpwcx);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint CreateWindowExW(
        uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle,
        int x, int y, int nWidth, int nHeight,
        nint hWndParent, nint hMenu, nint hInstance, nint lpParam);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(nint hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(nint hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint hWnd, nint hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern bool UpdateLayeredWindow(
        nint hwnd, nint hdcDst, ref POINT pptDst, ref SIZE psize,
        nint hdcSrc, ref POINT pptSrc, uint crKey, ref BLENDFUNCTION pblend, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern nint GetDC(nint hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(nint hWnd, nint hDC);

    [DllImport("gdi32.dll")]
    private static extern nint CreateCompatibleDC(nint hdc);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(nint hdc);

    [DllImport("gdi32.dll")]
    private static extern nint SelectObject(nint hdc, nint h);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(nint ho);
}
