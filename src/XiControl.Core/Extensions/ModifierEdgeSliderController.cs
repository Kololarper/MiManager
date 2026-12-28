using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using XiControl.Config;
using XiControl.SystemIntegration;

namespace XiControl.Extensions;

/// <summary>
/// Mi Manager-owned modifier-gated touchpad edge sliders (Ctrl / Shift / Alt).
/// Keeps <c>upstream/</c> completely untouched while restoring the full touchpad for normal
/// mousing (removing <c>SuperCurtainLeft/Right</c>) and dynamically freezing the cursor via a
/// dedicated-thread, lock-free <c>WH_MOUSE_LL</c> hook ONLY while:
/// <list type="number">
/// <item>The selected modifier key is held down (<c>GetAsyncKeyState</c>), AND</item>
/// <item>A single finger started inside the left/right edge zone, AND</item>
/// <item>A contact frame arrived within the last <see cref="FailSafeTimeoutMs"/> ms.</item>
/// </list>
/// </summary>
internal sealed class ModifierEdgeSliderController : IDisposable
{
    private const string RegKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\PrecisionTouchPad";
    private const string LeftValue = "SuperCurtainLeft";
    private const string RightValue = "SuperCurtainRight";

    private const int WhMouseLl = 14;
    private const int WmMouseMove = 0x0200;
    private const int WmLButtonDown = 0x0201;
    private const int WmLButtonUp = 0x0202;
    private const int WmQuit = 0x0012;

    private const int VkShift = 0x10;
    private const int VkControl = 0x11;
    private const int VkMenu = 0x12; // Alt
    private const byte VkNoName = 0xFC;

    private const long FailSafeTimeoutMs = 300;
    private const int PumpMs = 50;

    private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public int ptX;
        public int ptY;
    }

    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool UnhookWindowsHookEx(IntPtr hhk);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern sbyte GetMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);
    [DllImport("user32.dll")] private static extern bool PostThreadMessage(uint idThread, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", CharSet = CharSet.Auto)] private static extern IntPtr GetModuleHandle(string? lpModuleName);
    [DllImport("user32.dll")] private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

    private readonly AppConfig _cfg;
    private readonly Func<string> _getModifier;
    private readonly TouchpadControl _pad;
    private readonly TouchpadInput _input;
    private readonly TouchpadEdgeSliders _upstreamSliders;
    private readonly Func<bool>? _pulse;
    private readonly IAppTimer _pump;
    private readonly object _lock = new();

    private TouchpadEdgeGesture _gesture;
    private EdgeSlideScale _scale;
    private VolumeControl? _audio;

    private bool _attached;
    private bool _activeMode;
    private string _lastAppliedModifier = "none";
    private bool _slidDuringAltHold;
    private int _pendingBrightness;
    private int _pendingTaps;
    private int _level;
    private volatile bool _resync = true;
    private volatile bool _volResync = true;
    private volatile bool _pulseFresh = true;
    private long _lastPulse;
    private int _busy;

    // Shared lock-free state read by the WH_MOUSE_LL callback (must stay nanoseconds fast!).
    private volatile bool _suppressCursor;
    private long _lastFrameTickMs;

    private Thread? _hookThread;
    private uint _hookThreadId;
    private IntPtr _hookHandle;
    private LowLevelMouseProc? _hookProc;
    private bool _disposed;

    public static string NormalizeModifier(string? raw) => raw?.Trim().ToLowerInvariant() switch
    {
        "ctrl" or "control" => "ctrl",
        "shift" => "shift",
        "alt" or "menu" => "alt",
        _ => "none",
    };

    public static bool IsModifierActive(string? modifier) => NormalizeModifier(modifier) != "none";

    private static int GetVirtualKey(string modifier) => modifier switch
    {
        "ctrl" => VkControl,
        "shift" => VkShift,
        "alt" => VkMenu,
        _ => 0,
    };

    public ModifierEdgeSliderController(
        AppConfig cfg,
        Func<string> getModifier,
        TouchpadControl pad,
        TouchpadInput input,
        TouchpadEdgeSliders upstreamSliders,
        TouchpadHaptics? haptics = null,
        IAppTimer? pump = null)
    {
        _cfg = cfg;
        _getModifier = getModifier;
        _pad = pad;
        _input = input;
        _upstreamSliders = upstreamSliders;
        _pulse = haptics is null ? null : haptics.Pulse;
        _gesture = new TouchpadEdgeGesture(WidthFraction(cfg), EdgeSlideScale.StepFraction);
        _scale = new EdgeSlideScale(cfg.TouchpadEdgeSwipesPerRange);
        _pump = pump ?? new WorkerTimer();
        _pump.Interval = PumpMs;
        _pump.Tick += Drain;
    }

    public bool IsModifierModeActive => _activeMode;

    public event Action<int>? BrightnessChanged;
    public event Action<int>? VolumeChanged;
    public event Action? VolumeChangedElsewhere;

    /// <summary>Reconciles runtime state with config. Call on startup (noRegistryWrite=true) or after user edits.</summary>
    public void Apply(bool allowRegistryChange)
    {
        if (_disposed) return;

        Reconfigure();
        string mod = NormalizeModifier(_getModifier());
        bool modSwitched = !string.Equals(_lastAppliedModifier, mod, StringComparison.OrdinalIgnoreCase);
        if (modSwitched)
        {
            Log.Write($"ModifierEdgeSliders: modifier {_lastAppliedModifier} -> {mod}");
            _lastAppliedModifier = mod;
            _suppressCursor = false;
            _slidDuringAltHold = false;
            _resync = true;
            _volResync = true;
            _pulseFresh = true;
            Interlocked.Exchange(ref _pendingBrightness, 0);
            Interlocked.Exchange(ref _pendingTaps, 0);
            lock (_lock) { _gesture.Reset(); }
        }
        bool wantModifierMode = _cfg.TouchpadEdgeSliders && _pad.Available && mod != "none";

        if (wantModifierMode)
        {
            _upstreamSliders.Stop();
            if (allowRegistryChange)
                RemoveSuperCurtainsAndRestart();
            StartModifierMode();
        }
        else
        {
            StopModifierMode();
            if (allowRegistryChange)
                _upstreamSliders.Apply();
        }
    }

    private void Reconfigure()
    {
        lock (_lock)
        {
            _gesture = new TouchpadEdgeGesture(WidthFraction(_cfg), EdgeSlideScale.StepFraction);
            _scale = new EdgeSlideScale(_cfg.TouchpadEdgeSwipesPerRange);
        }
    }

    private void StartModifierMode()
    {
        lock (_lock)
        {
            _activeMode = true;
            if (!_attached)
            {
                _input.Frame += OnFrame;
                _input.Acquire(pressure: false);
                _attached = true;
            }
            EnsureHookThreadLocked();
        }
        _pump.Start();
        Log.Write($"ModifierEdgeSliders: active (modifier={NormalizeModifier(_getModifier())})");
    }

    private void StopModifierMode()
    {
        _suppressCursor = false;
        _slidDuringAltHold = false;
        _pump.Stop();
        lock (_lock)
        {
            _activeMode = false;
            if (_attached)
            {
                _input.Frame -= OnFrame;
                _input.Release(pressure: false);
                _attached = false;
            }
            _gesture.Reset();
            StopHookThreadLocked();
        }
        Interlocked.Exchange(ref _pendingBrightness, 0);
        Interlocked.Exchange(ref _pendingTaps, 0);
    }

    private void OnFrame(IReadOnlyList<TouchContact> contacts)
    {
        if (!_activeMode)
        {
            _suppressCursor = false;
            return;
        }

        string mod = NormalizeModifier(_getModifier());
        int vk = GetVirtualKey(mod);
        bool modDown = vk != 0 && (GetAsyncKeyState(vk) & 0x8000) != 0;

        if (!modDown || contacts.Count == 0)
        {
            bool wasAltSlide = _slidDuringAltHold && mod == "alt" && !modDown;
            _slidDuringAltHold = false;
            _suppressCursor = false;
            lock (_lock)
            {
                _gesture.Reset();
                _scale.Reset();
            }
            _resync = true;
            _volResync = true;
            _pulseFresh = true;

            if (wasAltSlide)
                SuppressAltMenuActivation();
            return;
        }

        TouchpadEdge edge;
        int steps;
        lock (_lock)
        {
            (edge, steps) = _gesture.Update(contacts);
        }

        if (edge == TouchpadEdge.None)
        {
            _suppressCursor = false;
            return;
        }

        // Finger started in edge strip while modifier is held -> freeze cursor safely!
        Interlocked.Exchange(ref _lastFrameTickMs, Environment.TickCount64);
        _suppressCursor = true;

        if (steps == 0) return;

        if (mod == "alt")
            _slidDuringAltHold = true;

        bool brightness = _cfg.TouchpadEdgeSwap ? edge == TouchpadEdge.Right : edge == TouchpadEdge.Left;
        int delta;
        lock (_lock)
        {
            delta = brightness ? _scale.Brightness(steps) : _scale.VolumeTaps(steps);
        }
        if (delta == 0) return;

        if (brightness)
            Interlocked.Add(ref _pendingBrightness, delta);
        else
            Interlocked.Add(ref _pendingTaps, delta);
    }

    private void Drain()
    {
        // Extra safety: clear suppression immediately if modifier was released or frames stalled.
        if (_suppressCursor)
        {
            int vk = GetVirtualKey(NormalizeModifier(_getModifier()));
            bool modDown = vk != 0 && (GetAsyncKeyState(vk) & 0x8000) != 0;
            if (!modDown || Environment.TickCount64 - Interlocked.Read(ref _lastFrameTickMs) > FailSafeTimeoutMs)
            {
                _suppressCursor = false;
                lock (_lock) { _gesture.Reset(); }
            }
        }

        if (Interlocked.Exchange(ref _busy, 1) != 0) return;
        try
        {
            int b = Interlocked.Exchange(ref _pendingBrightness, 0);
            int v = Interlocked.Exchange(ref _pendingTaps, 0);
            if (b != 0) ApplyBrightness(b);
            if (v != 0) ApplyVolume(v);
            if ((b != 0 || v != 0) && _cfg.TouchpadEdgeHaptics && _pulse is not null)
            {
                long now = Environment.TickCount64;
                int minGap = Math.Clamp(_cfg.TouchpadEdgeHapticsMs, PumpMs, 500);
                if (_pulseFresh || now - _lastPulse >= minGap - 10)
                {
                    _pulseFresh = false;
                    _lastPulse = now;
                    try { _pulse(); } catch { /* ignore */ }
                }
            }
        }
        finally
        {
            Interlocked.Exchange(ref _busy, 0);
        }
    }

    private void ApplyBrightness(int delta)
    {
        try
        {
            if (_resync)
            {
                if (Brightness.Get() is not int now) return;
                _level = now;
                _resync = false;
            }
            int next = Math.Clamp(_level + delta, 0, 100);
            if (next != _level)
            {
                _level = next;
                Brightness.SetAsUser(next);
            }
            BrightnessChanged?.Invoke(next);
        }
        catch (Exception ex) { Log.Ex("ModifierEdgeSliders.Brightness", ex); }
    }

    private void ApplyVolume(int taps)
    {
        try
        {
            if (!_cfg.TouchpadEdgeLevelOsd)
            {
                // Reuse Windows 11 native volume OSD (matches upstream TouchpadEdgeSliders)
                KeyActions.VolumeStep(taps);
                return;
            }
            if (_audio is null)
            {
                _audio = new VolumeControl();
                _audio.ForeignChange += () => VolumeChangedElsewhere?.Invoke();
            }
            if (_volResync)
            {
                _volResync = false;
                _audio.Refresh();
            }
            int delta = (int)(taps * EdgeSlideScale.VolumeTapPercent);
            if (_audio.Step(delta) is int vol)
                VolumeChanged?.Invoke(vol);
        }
        catch (Exception ex) { Log.Ex("ModifierEdgeSliders.Volume", ex); }
    }

    private void EnsureHookThreadLocked()
    {
        if (_hookThread is { IsAlive: true }) return;
        var ready = new ManualResetEventSlim(false);
        _hookProc = MouseHookCallback;
        _hookThread = new Thread(() =>
        {
            _hookThreadId = GetCurrentThreadId();
            using var proc = Process.GetCurrentProcess();
            using var mod = proc.MainModule;
            IntPtr hMod = mod is not null ? GetModuleHandle(mod.ModuleName) : IntPtr.Zero;
            _hookHandle = SetWindowsHookEx(WhMouseLl, _hookProc, hMod, 0);
            ready.Set();
            if (_hookHandle == IntPtr.Zero) return;

            while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
            {
                if (msg.message == WmQuit) break;
            }

            UnhookWindowsHookEx(_hookHandle);
            _hookHandle = IntPtr.Zero;
        })
        {
            IsBackground = true,
            Name = "MiMgr.EdgeSliderMouseHook",
            Priority = ThreadPriority.AboveNormal,
        };
        _hookThread.Start();
        ready.Wait(1000);
    }

    private void StopHookThreadLocked()
    {
        uint tid = _hookThreadId;
        var t = _hookThread;
        _hookThread = null;
        _hookThreadId = 0;
        if (tid != 0 && t is { IsAlive: true })
        {
            PostThreadMessage(tid, WmQuit, IntPtr.Zero, IntPtr.Zero);
            t.Join(500);
        }
    }

    // Ultra-fast, lock-free, allocation-free hook callback.
    private IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && _suppressCursor)
        {
            int msg = wParam.ToInt32();
            if (msg is WmMouseMove or WmLButtonDown or WmLButtonUp)
            {
                if (Environment.TickCount64 - Interlocked.Read(ref _lastFrameTickMs) < FailSafeTimeoutMs)
                    return (IntPtr)1;

                // Stale contact fail-safe: release cursor immediately.
                _suppressCursor = false;
            }
        }
        return CallNextHookEx(_hookHandle, nCode, wParam, lParam);
    }

    private static void SuppressAltMenuActivation()
    {
        // Harmless reserved VK tap prevents bare Alt release from focusing window menu bars.
        try
        {
            const uint KeyEventfKeyUp = 0x0002;
            keybd_event(VkNoName, 0, 0, UIntPtr.Zero);
            keybd_event(VkNoName, 0, KeyEventfKeyUp, UIntPtr.Zero);
        }
        catch { /* best effort */ }
    }

    private void RemoveSuperCurtainsAndRestart()
    {
        try
        {
            using var key = Registry.LocalMachine.CreateSubKey(RegKey);
            if (key is null) return;
            bool hadLeft = key.GetValue(LeftValue) is not null;
            bool hadRight = key.GetValue(RightValue) is not null;
            if (!hadLeft && !hadRight) return;

            key.DeleteValue(LeftValue, throwOnMissingValue: false);
            key.DeleteValue(RightValue, throwOnMissingValue: false);
            _pad.Restart();
            Log.Write("ModifierEdgeSliders: removed SuperCurtainLeft/Right (full touchpad restored for modifier mode)");
        }
        catch (Exception ex) { Log.Ex("ModifierEdgeSliders.RemoveCurtains", ex); }
    }

    private static double WidthFraction(AppConfig cfg) =>
        TouchpadEdgeSliders.NormalizeWidthMm(cfg.TouchpadEdgeWidthMm) / 139.0;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopModifierMode();
        _pump.Dispose();
        try { _audio?.Dispose(); } catch { /* ignore */ }
    }
}
