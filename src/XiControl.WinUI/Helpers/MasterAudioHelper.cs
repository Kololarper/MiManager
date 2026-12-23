using System.Runtime.InteropServices;

namespace XiControl.WinUI.Helpers;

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

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumeratorCom { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr ppDevices);
        int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppDevice);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        int Activate(ref Guid iid, int clsCtx, IntPtr activationParams,
                     [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        int f0(); int f1(); int f2(); int f3();
        int SetMasterVolumeLevelScalar(float fLevel, IntPtr pguidEventContext);
        int f5();
        int GetMasterVolumeLevelScalar(out float pfLevel);
        int f7(); int f8(); int f9(); int f10();
        int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, IntPtr pguidEventContext);
        int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
    }
}
