using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using XiControl.Diagnostics;
using XiControl.Ui;

namespace XiControl.WinUI.Services;

/// <summary>
/// Interactive-session OS state watcher backing standalone laptop OSDs when Xiaomi's firmware WMI
/// event channel doesn't fire (external USB/Bluetooth keyboards for Caps/Num/Scroll Lock, and
/// Windows Settings / taskbar / headset microphone mute toggles via CoreAudio <c>eCapture</c>).
/// Never blocks keyboard input, uses zero polling timers, and disposes cleanly on shutdown.
/// </summary>
public sealed class SystemOsdWatcher : IDisposable
{
    private const int WhKeyboardLl = 13;
    private const int WmKeyUp = 0x0101;
    private const int WmSysKeyUp = 0x0105;
    private const int WmQuit = 0x0012;

    private const int VkCapital = 0x14;
    private const int VkNumLock = 0x90;
    private const int VkScroll = 0x91;

    private const int ClsCtxAll = 0x17;
    private const int DataFlowCapture = 1; // eCapture
    private const int RoleConsole = 0;     // eConsole

    private delegate nint LowLevelKeyboardProc(int nCode, nint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct KbdLlHookStruct
    {
        public uint vkCode;
        public uint scanCode;
        public uint flags;
        public uint time;
        public nuint dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public nint hwnd;
        public uint message;
        public nint wParam;
        public nint lParam;
        public uint time;
        public int ptX;
        public int ptY;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AudioVolumeNotificationData
    {
        public Guid guidEventContext;
        [MarshalAs(UnmanagedType.Bool)]
        public bool bMuted;
        public float fMasterVolume;
        public uint nChannels;
    }

    [DllImport("user32.dll", SetLastError = true)] private static extern nint SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, nint hMod, uint dwThreadId);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool UnhookWindowsHookEx(nint hhk);
    [DllImport("user32.dll")] private static extern nint CallNextHookEx(nint hhk, int nCode, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern sbyte GetMessage(out MSG lpMsg, nint hWnd, uint wMsgFilterMin, uint wMsgFilterMax);
    [DllImport("user32.dll")] private static extern bool PostThreadMessage(uint idThread, uint msg, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern short GetKeyState(int nVirtKey);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", CharSet = CharSet.Auto)] private static extern nint GetModuleHandle(string? lpModuleName);

    private readonly DispatcherQueue _dispatcher;
    private readonly Func<bool> _watchLocks;
    private readonly Func<bool> _watchMic;

    private Thread? _hookThread;
    private uint _hookThreadId;
    private nint _hookHandle;
    private LowLevelKeyboardProc? _hookProc;

    private bool _lastCaps;
    private bool _lastNum;
    private bool _lastScroll;
    private bool _lastMicMuted;
    private bool _hasMicState;

    private readonly object _micLock = new();
    private ICaptureDeviceEnumerator? _micEnumr;
    private MicDeviceNotifyClient? _micDevClient;
    private ICaptureEndpointVolume? _micVol;
    private MicCallback? _micCallback;
    private bool _started;
    private bool _disposed;

    public event Action<LockOsd, bool>? LockKeyChanged;
    public event Action<bool>? ScrollLockChanged;
    public event Action<bool>? MicMuteChanged;

    public SystemOsdWatcher(DispatcherQueue dispatcher, Func<bool> watchLocks, Func<bool> watchMic)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _watchLocks = watchLocks ?? (() => true);
        _watchMic = watchMic ?? (() => true);
    }

    public void Start()
    {
        if (_disposed || _started) return;
        _started = true;
        Sync();
    }

    public void Sync()
    {
        if (_disposed) return;

        if (_watchLocks())
            StartLockHook();
        else
            StopLockHook();

        if (_watchMic())
            StartMicWatcher();
        else
            StopMicWatcher();
    }

    private void StartLockHook()
    {
        if (_hookThread is { IsAlive: true }) return;

        _lastCaps = (GetKeyState(VkCapital) & 1) != 0;
        _lastNum = (GetKeyState(VkNumLock) & 1) != 0;
        _lastScroll = (GetKeyState(VkScroll) & 1) != 0;

        var ready = new ManualResetEventSlim(false);
        _hookProc = KeyboardCallback;
        _hookThread = new Thread(() =>
        {
            try
            {
                _hookThreadId = GetCurrentThreadId();
                using var proc = Process.GetCurrentProcess();
                using var mod = proc.MainModule;
                nint hMod = mod is not null ? GetModuleHandle(mod.ModuleName) : 0;
                _hookHandle = SetWindowsHookEx(WhKeyboardLl, _hookProc, hMod, 0);
                ready.Set();
                if (_hookHandle == 0) return;

                while (GetMessage(out var msg, 0, 0, 0) > 0)
                {
                    if (msg.message == WmQuit) break;
                }

                UnhookWindowsHookEx(_hookHandle);
                _hookHandle = 0;
            }
            catch (Exception ex)
            {
                ready.Set();
                AppLog.Ex("SystemOsdWatcher.LockHook", ex);
            }
        })
        {
            IsBackground = true,
            Name = "MiMgr.OsdLockWatcher",
        };
        _hookThread.Start();
        ready.Wait(1000);
    }

    private void StopLockHook()
    {
        uint tid = _hookThreadId;
        var t = _hookThread;
        _hookThread = null;
        _hookThreadId = 0;
        if (tid != 0 && t is { IsAlive: true })
        {
            PostThreadMessage(tid, WmQuit, 0, 0);
            t.Join(400);
        }
    }

    private nint KeyboardCallback(int nCode, nint wParam, nint lParam)
    {
        if (nCode >= 0 && !_disposed)
        {
            int msg = (int)wParam;
            if (msg is WmKeyUp or WmSysKeyUp)
            {
                uint vk = Marshal.PtrToStructure<KbdLlHookStruct>(lParam).vkCode;
                if (vk is VkCapital or VkNumLock or VkScroll)
                {
                    int targetVk = (int)vk;
                    // Check toggled bit on UI thread shortly after key-up so Windows finishes committing it
                    _dispatcher.TryEnqueue(() =>
                    {
                        if (_disposed || !_watchLocks()) return;
                        _ = Task.Delay(20).ContinueWith(_ => _dispatcher.TryEnqueue(() => EvaluateLockKey(targetVk)), TaskScheduler.Default);
                    });
                }
            }
        }
        return CallNextHookEx(_hookHandle, nCode, wParam, lParam);
    }

    private void EvaluateLockKey(int vk)
    {
        if (_disposed || !_watchLocks()) return;
        bool state = (GetKeyState(vk) & 1) != 0;
        switch (vk)
        {
            case VkCapital:
                if (state == _lastCaps) return;
                _lastCaps = state;
                LockKeyChanged?.Invoke(LockOsd.CapsLock, state);
                break;
            case VkNumLock:
                if (state == _lastNum) return;
                _lastNum = state;
                LockKeyChanged?.Invoke(LockOsd.NumLock, state);
                break;
            case VkScroll:
                if (state == _lastScroll) return;
                _lastScroll = state;
                ScrollLockChanged?.Invoke(state);
                break;
        }
    }

    private void StartMicWatcher()
    {
        lock (_micLock)
        {
            if (_micEnumr is not null) return;
            try
            {
                _micEnumr = (ICaptureDeviceEnumerator)new CaptureDeviceEnumerator();
                _micDevClient = new MicDeviceNotifyClient(this);
                _ = _micEnumr.RegisterEndpointNotificationCallback(_micDevClient);
                BindDefaultMicEndpointLocked();
            }
            catch (Exception ex)
            {
                AppLog.Ex("SystemOsdWatcher.StartMicWatcher", ex);
                StopMicWatcherLocked();
            }
        }
    }

    private void BindDefaultMicEndpointLocked()
    {
        UnbindMicEndpointLocked();
        if (_disposed || _micEnumr is null) return;
        try
        {
            if (_micEnumr.GetDefaultAudioEndpoint(DataFlowCapture, RoleConsole, out var dev) == 0 && dev is not null)
            {
                try
                {
                    var iid = typeof(ICaptureEndpointVolume).GUID;
                    if (dev.Activate(ref iid, ClsCtxAll, 0, out var obj) == 0 && obj is ICaptureEndpointVolume vol)
                    {
                        _micVol = vol;
                        if (vol.GetMute(out bool muted) == 0)
                        {
                            _lastMicMuted = muted;
                            _hasMicState = true;
                        }
                        _micCallback = new MicCallback(this);
                        _ = vol.RegisterControlChangeNotify(_micCallback);
                    }
                }
                finally { Marshal.ReleaseComObject(dev); }
            }
        }
        catch (Exception ex)
        {
            AppLog.Ex("SystemOsdWatcher.BindMicEndpoint", ex);
        }
    }

    private void RebindDefaultMic()
    {
        lock (_micLock)
        {
            if (_disposed || _micEnumr is null) return;
            BindDefaultMicEndpointLocked();
        }
    }

    private void UnbindMicEndpointLocked()
    {
        if (_micVol is null) return;
        try
        {
            if (_micCallback is not null)
                _ = _micVol.UnregisterControlChangeNotify(_micCallback);
            Marshal.ReleaseComObject(_micVol);
        }
        catch { /* capture endpoint may already be gone */ }
        _micVol = null;
        _micCallback = null;
        _hasMicState = false;
    }

    private void StopMicWatcher()
    {
        lock (_micLock)
            StopMicWatcherLocked();
    }

    private void StopMicWatcherLocked()
    {
        UnbindMicEndpointLocked();
        if (_micEnumr is not null)
        {
            try
            {
                if (_micDevClient is not null)
                    _ = _micEnumr.UnregisterEndpointNotificationCallback(_micDevClient);
                Marshal.ReleaseComObject(_micEnumr);
            }
            catch { /* ignore */ }
            _micEnumr = null;
            _micDevClient = null;
        }
    }

    private void OnMicNotify(bool muted)
    {
        if (_disposed) return;
        _dispatcher.TryEnqueue(() =>
        {
            if (_disposed || !_watchMic()) return;
            if (_hasMicState && _lastMicMuted == muted) return;
            _lastMicMuted = muted;
            _hasMicState = true;
            MicMuteChanged?.Invoke(muted);
        });
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopLockHook();
        StopMicWatcher();
    }

    private sealed class MicCallback(SystemOsdWatcher owner) : ICaptureVolumeCallback
    {
        public int OnNotify(nint pNotify)
        {
            if (pNotify != 0)
            {
                try
                {
                    var data = Marshal.PtrToStructure<AudioVolumeNotificationData>(pNotify);
                    owner.OnMicNotify(data.bMuted);
                }
                catch { /* ignore malformed notification */ }
            }
            return 0;
        }
    }

    private sealed class MicDeviceNotifyClient(SystemOsdWatcher owner) : ICaptureNotificationClient
    {
        public int OnDeviceStateChanged(string pwstrDeviceId, uint dwNewState) => 0;
        public int OnDeviceAdded(string pwstrDeviceId) => 0;
        public int OnDeviceRemoved(string pwstrDeviceId) => 0;
        public int OnDefaultDeviceChanged(int flow, int role, string pwstrDefaultDeviceId)
        {
            if (flow == DataFlowCapture && role == RoleConsole)
                _ = Task.Run(owner.RebindDefaultMic);
            return 0;
        }
        public int OnPropertyValueChanged(string pwstrDeviceId, nint key) => 0;
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class CaptureDeviceEnumerator { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICaptureDeviceEnumerator
    {
        int EnumAudioEndpoints(int dataFlow, int stateMask, out nint ppDevices);
        int GetDefaultAudioEndpoint(int dataFlow, int role, out ICaptureDevice ppDevice);
        int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string pwstrId, out ICaptureDevice ppDevice);
        int RegisterEndpointNotificationCallback(ICaptureNotificationClient pClient);
        int UnregisterEndpointNotificationCallback(ICaptureNotificationClient pClient);
    }

    [ComImport, Guid("7991EEC9-7E89-4D85-8390-6C703CEC60C0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICaptureNotificationClient
    {
        [PreserveSig] int OnDeviceStateChanged([MarshalAs(UnmanagedType.LPWStr)] string pwstrDeviceId, uint dwNewState);
        [PreserveSig] int OnDeviceAdded([MarshalAs(UnmanagedType.LPWStr)] string pwstrDeviceId);
        [PreserveSig] int OnDeviceRemoved([MarshalAs(UnmanagedType.LPWStr)] string pwstrDeviceId);
        [PreserveSig] int OnDefaultDeviceChanged(int flow, int role, [MarshalAs(UnmanagedType.LPWStr)] string pwstrDefaultDeviceId);
        [PreserveSig] int OnPropertyValueChanged([MarshalAs(UnmanagedType.LPWStr)] string pwstrDeviceId, nint key);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICaptureDevice
    {
        int Activate(ref Guid iid, int clsCtx, nint activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
    }

    [ComImport, Guid("657804FA-D6AD-4496-8A60-352752AF4F89"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICaptureVolumeCallback
    {
        [PreserveSig] int OnNotify(nint pNotify);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICaptureEndpointVolume
    {
        int RegisterControlChangeNotify(ICaptureVolumeCallback client);
        int UnregisterControlChangeNotify(ICaptureVolumeCallback client);
        int f2(); int f3();
        int SetMasterVolumeLevelScalar(float fLevel, nint pguidEventContext);
        int f5();
        int GetMasterVolumeLevelScalar(out float pfLevel);
        int f7(); int f8(); int f9(); int f10();
        int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, nint pguidEventContext);
        int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
    }
}
