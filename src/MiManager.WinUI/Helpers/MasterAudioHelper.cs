using System.Runtime.InteropServices;

namespace MiManager.WinUI.Helpers;

/// <summary>
/// Lightweight Core Audio master speaker volume &amp; mute reader/writer for the Windows 11 <c>Win+A</c> Quick Settings slider.
/// </summary>
public static class MasterAudioHelper
{
    private const int CLSCTX_ALL = 0x17;
    private const int DataFlow_Render = 0; // eRender
    private const int Role_Multimedia = 1; // eMultimedia

    public static (int? Volume, bool Muted) Read()
    {
        IAudioEndpointVolume? ep = null;
        try
        {
            ep = TryOpen();
            if (ep is null) return (null, false);
            if (ep.GetMasterVolumeLevelScalar(out float scalar) != 0) return (null, false);
            _ = ep.GetMute(out bool muted);
            return ((int)Math.Round(Math.Clamp(scalar, 0f, 1f) * 100f), muted);
        }
        catch
        {
            return (null, false);
        }
        finally
        {
            if (ep is not null) Marshal.ReleaseComObject(ep);
        }
    }

    public static void SetVolume(int percent)
    {
        IAudioEndpointVolume? ep = null;
        try
        {
            ep = TryOpen();
            if (ep is null) return;
            float scalar = Math.Clamp(percent, 0, 100) / 100f;
            _ = ep.SetMasterVolumeLevelScalar(scalar, IntPtr.Zero);
            if (percent > 0 && ep.GetMute(out bool muted) == 0 && muted)
                _ = ep.SetMute(false, IntPtr.Zero);
        }
        catch { /* ignore */ }
        finally
        {
            if (ep is not null) Marshal.ReleaseComObject(ep);
        }
    }

    public static bool? ToggleMute()
    {
        IAudioEndpointVolume? ep = null;
        try
        {
            ep = TryOpen();
            if (ep is null || ep.GetMute(out bool muted) != 0) return null;
            bool next = !muted;
            _ = ep.SetMute(next, IntPtr.Zero);
            return next;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (ep is not null) Marshal.ReleaseComObject(ep);
        }
    }

    private static IAudioEndpointVolume? TryOpen()
    {
        var enumr = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
        try
        {
            if (enumr.GetDefaultAudioEndpoint(DataFlow_Render, Role_Multimedia, out var dev) != 0 || dev is null)
                return null;
            try
            {
                var iid = typeof(IAudioEndpointVolume).GUID;
                if (dev.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out var obj) == 0 && obj is IAudioEndpointVolume v)
                    return v;
                return null;
            }
            finally
            {
                Marshal.ReleaseComObject(dev);
            }
        }
        finally
        {
            Marshal.ReleaseComObject(enumr);
        }
    }

    public static IDisposable WatchVolumeChanges(Action<int, bool> onChanged)
    {
        ArgumentNullException.ThrowIfNull(onChanged);
        return new RenderVolumeWatcher(onChanged);
    }

    private sealed class RenderVolumeWatcher : IDisposable
    {
        private readonly Action<int, bool> _onChanged;
        private readonly object _lock = new();
        private IMMDeviceEnumerator? _enumr;
        private DeviceNotifyClient? _devClient;
        private IAudioEndpointVolume? _ep;
        private VolumeCallback? _cb;
        private bool _disposed;

        public RenderVolumeWatcher(Action<int, bool> onChanged)
        {
            _onChanged = onChanged;
            try
            {
                _enumr = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
                _devClient = new DeviceNotifyClient(this);
                _ = _enumr.RegisterEndpointNotificationCallback(_devClient);
                BindDefaultEndpoint();
            }
            catch
            {
                Dispose();
            }
        }

        private void BindDefaultEndpoint()
        {
            lock (_lock)
            {
                if (_disposed || _enumr is null) return;
                UnbindEndpointLocked();
                try
                {
                    if (_enumr.GetDefaultAudioEndpoint(DataFlow_Render, Role_Multimedia, out var dev) == 0 && dev is not null)
                    {
                        try
                        {
                            var iid = typeof(IAudioEndpointVolume).GUID;
                            if (dev.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out var obj) == 0 && obj is IAudioEndpointVolume v)
                            {
                                _ep = v;
                                _cb = new VolumeCallback(_onChanged);
                                _ = v.RegisterControlChangeNotify(_cb);
                                if (v.GetMasterVolumeLevelScalar(out float scalar) == 0)
                                {
                                    _ = v.GetMute(out bool muted);
                                    _onChanged((int)Math.Round(Math.Clamp(scalar, 0f, 1f) * 100f), muted);
                                }
                            }
                        }
                        finally { Marshal.ReleaseComObject(dev); }
                    }
                }
                catch { /* endpoint may be unavailable */ }
            }
        }

        private void UnbindEndpointLocked()
        {
            if (_ep is null) return;
            try
            {
                if (_cb is not null) _ = _ep.UnregisterControlChangeNotify(_cb);
                Marshal.ReleaseComObject(_ep);
            }
            catch { /* ignore */ }
            _ep = null;
            _cb = null;
        }

        public void Dispose()
        {
            lock (_lock)
            {
                if (_disposed) return;
                _disposed = true;
                UnbindEndpointLocked();
                if (_enumr is not null)
                {
                    try
                    {
                        if (_devClient is not null) _ = _enumr.UnregisterEndpointNotificationCallback(_devClient);
                        Marshal.ReleaseComObject(_enumr);
                    }
                    catch { /* ignore */ }
                    _enumr = null;
                    _devClient = null;
                }
            }
        }

        private sealed class VolumeCallback(Action<int, bool> onChanged) : IAudioEndpointVolumeCallback
        {
            public int OnNotify(nint pNotify)
            {
                if (pNotify != 0)
                {
                    try
                    {
                        var data = Marshal.PtrToStructure<AudioVolumeNotificationData>(pNotify);
                        int pct = (int)Math.Round(Math.Clamp(data.fMasterVolume, 0f, 1f) * 100f);
                        onChanged(pct, data.bMuted);
                    }
                    catch { /* ignore malformed notification */ }
                }
                return 0;
            }
        }

        private sealed class DeviceNotifyClient(RenderVolumeWatcher owner) : IMMNotificationClient
        {
            public int OnDeviceStateChanged(string pwstrDeviceId, uint dwNewState) => 0;
            public int OnDeviceAdded(string pwstrDeviceId) => 0;
            public int OnDeviceRemoved(string pwstrDeviceId) => 0;
            public int OnDefaultDeviceChanged(int flow, int role, string pwstrDefaultDeviceId)
            {
                if (flow == DataFlow_Render && role == Role_Multimedia)
                    _ = Task.Run(owner.BindDefaultEndpoint);
                return 0;
            }
            public int OnPropertyValueChanged(string pwstrDeviceId, nint key) => 0;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AudioVolumeNotificationData
    {
        public Guid guidEventContext;
        [MarshalAs(UnmanagedType.Bool)]
        public bool bMuted;
        public float fMasterVolume;
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumeratorCom { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr ppDevices);
        int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppDevice);
        int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string pwstrId, out IMMDevice ppDevice);
        int RegisterEndpointNotificationCallback(IMMNotificationClient pClient);
        int UnregisterEndpointNotificationCallback(IMMNotificationClient pClient);
    }

    [ComImport, Guid("7991EEC9-7E89-4D85-8390-6C703CEC60C0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMNotificationClient
    {
        [PreserveSig] int OnDeviceStateChanged([MarshalAs(UnmanagedType.LPWStr)] string pwstrDeviceId, uint dwNewState);
        [PreserveSig] int OnDeviceAdded([MarshalAs(UnmanagedType.LPWStr)] string pwstrDeviceId);
        [PreserveSig] int OnDeviceRemoved([MarshalAs(UnmanagedType.LPWStr)] string pwstrDeviceId);
        [PreserveSig] int OnDefaultDeviceChanged(int flow, int role, [MarshalAs(UnmanagedType.LPWStr)] string pwstrDefaultDeviceId);
        [PreserveSig] int OnPropertyValueChanged([MarshalAs(UnmanagedType.LPWStr)] string pwstrDeviceId, nint key);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        int Activate(ref Guid iid, int clsCtx, IntPtr activationParams,
                     [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
    }

    [ComImport, Guid("657804FA-D6AD-4496-8A60-352752AF4F89"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolumeCallback
    {
        [PreserveSig] int OnNotify(nint pNotify);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        int RegisterControlChangeNotify(IAudioEndpointVolumeCallback pNotify);
        int UnregisterControlChangeNotify(IAudioEndpointVolumeCallback pNotify);
        int f2(); int f3();
        int SetMasterVolumeLevelScalar(float fLevel, IntPtr pguidEventContext);
        int f5();
        int GetMasterVolumeLevelScalar(out float pfLevel);
        int f7(); int f8(); int f9(); int f10();
        int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, IntPtr pguidEventContext);
        int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
    }
}
