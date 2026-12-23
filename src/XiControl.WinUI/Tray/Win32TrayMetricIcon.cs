using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using XiControl.Contracts;
using XiControl.Diagnostics;
using XiControl.Host;
using XiControl.Localization;
using XiControl.SystemIntegration;
using XiControl.Ui;
using XiControl.WinUI.Services;

namespace XiControl.WinUI.Tray;

/// <summary>
/// WinForms-free system tray live metric icon (Watts / CPU / GPU / NPU / RAM / °C).
/// Consumes <see cref="IHardwareBackend"/> telemetry via a ref-counted, single-field subscription
/// so zero duplicate hardware sensor handles or timers are created.
/// </summary>
public sealed class Win32TrayMetricIcon : IDisposable
{
    private const int SM_CXSMICON = 49;

    private readonly IHardwareBackend _backend;
    private readonly DeviceStateStore _store;
    private readonly Action _openMonitor;
    private Win32NotifyIcon? _tray;
    private IDisposable? _subscription;
    private TrayMetric _kind;
    private Icon? _icon;
    private string? _text;
    private bool _light;
    private volatile bool _disposed;

    public Win32TrayMetricIcon(IHardwareBackend backend, DeviceStateStore store, Action openMonitor)
    {
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _openMonitor = openMonitor;
    }

    public void Start()
    {
        if (_disposed) return;
        _kind = TrayMetricFormat.ParseKind(_store.Current.Config.TrayMetricKind);
        _light = Theme.TaskbarIsLight();
        _tray = new Win32NotifyIcon(id: 2);
        _tray.LeftClicked += _openMonitor;
        _tray.RightClicked += _openMonitor;
        Apply("—", Loc.T("app.name"));
        Resubscribe();
    }

    public void SettingsChanged()
    {
        if (_disposed) return;
        var kind = TrayMetricFormat.ParseKind(_store.Current.Config.TrayMetricKind);
        if (kind != _kind)
        {
            _kind = kind;
            _text = null;
        }
        Resubscribe();
    }

    public void ThemeChanged()
    {
        if (_disposed) return;
        bool light = Theme.TaskbarIsLight();
        if (light == _light) return;
        _light = light;
        if (_text is string t) { _text = null; Apply(t, null); }
    }

    private int PeriodMs() => Math.Clamp(_store.Current.Config.TrayMetricPeriodSec, 1, 60) * 1000;

    private static TelemetryFields FieldsForKind(TrayMetric kind) => kind switch
    {
        TrayMetric.Cpu => TelemetryFields.Cpu,
        TrayMetric.Gpu => TelemetryFields.Gpu,
        TrayMetric.Ram => TelemetryFields.Ram,
        TrayMetric.Temp => TelemetryFields.Temp,
        TrayMetric.Npu => TelemetryFields.Npu,
        _ => TelemetryFields.BatteryPower | TelemetryFields.PowerCpuFallback,
    };

    private void Resubscribe()
    {
        _subscription?.Dispose();
        TrayMetric subscribedKind = _kind;
        _subscription = _backend.SubscribeTelemetry(
            "Win32TrayMetricIcon",
            FieldsForKind(subscribedKind),
            TimeSpan.FromMilliseconds(PeriodMs()),
            snap => OnTelemetrySnapshot(subscribedKind, snap));
    }

    private void OnTelemetrySnapshot(TrayMetric kind, TelemetrySample snap)
    {
        if (_disposed) return;
        try
        {
            (float v, bool fromPkg, TempSource tempSrc) = kind switch
            {
                TrayMetric.Cpu => (snap.CpuPercent, false, TempSource.None),
                TrayMetric.Gpu => (snap.GpuPercent, false, TempSource.None),
                TrayMetric.Ram => (snap.RamPercent, false, TempSource.None),
                TrayMetric.Temp => (snap.TempCelsius, false, snap.TempSource),
                TrayMetric.Npu => (snap.NpuPercent, false, TempSource.None),
                _ => (snap.EffectivePowerWatts, snap.PowerFromCpuPackage, TempSource.None),
            };

            string text = TrayMetricFormat.IconText(kind, v);
            string tip = Tip(kind, v, fromPkg, tempSrc);
            UiDispatcher.Post(() =>
            {
                if (!_disposed && _kind == kind)
                    Apply(text, tip);
            });
        }
        catch (Exception ex)
        {
            AppLog.Ex("Win32TrayMetricIcon", ex);
        }
    }

    private void Apply(string text, string? tip)
    {
        if (_tray is null || _disposed) return;
        bool firstShow = _icon is null;
        if (tip is not null && !firstShow) _tray.SetTooltip(tip);
        if (text == _text) return;
        _text = text;
        var old = _icon;
        _icon = Render(text, _light);
        if (firstShow) _tray.Show(_icon.Handle, tip);
        else _tray.SetIcon(_icon.Handle);
        old?.Dispose();
    }

    private static string Tip(TrayMetric kind, float v, bool cpuPackage, TempSource temp)
    {
        string name = Loc.T((kind, cpuPackage, temp) switch
        {
            (TrayMetric.Power, true, _) => "traymetric.power.cpu",
            (TrayMetric.Temp, _, TempSource.AcpiZone) => "traymetric.temp.zone",
            (TrayMetric.Temp, _, TempSource.DriverNoData) => "traymetric.temp.nodriver",
            _ => "traymetric." + TrayMetricFormat.Key(kind),
        });
        string val = float.IsNaN(v) ? "—" : kind switch
        {
            TrayMetric.Power => Loc.T("monitor.watts", MathF.Abs(v)),
            TrayMetric.Temp => Loc.T("monitor.temp.c", (int)MathF.Round(v)),
            _ => $"{v:0}%",
        };
        return $"{Loc.T("app.name")} • {name}: {val}";
    }

    private static Icon Render(string text, bool lightTaskbar)
    {
        int size = Math.Max(16, GetSystemMetrics(SM_CXSMICON));
        Color col = lightTaskbar ? Color.FromArgb(32, 32, 32) : Color.FromArgb(240, 240, 240);
        using var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            float em = text.Length switch { <= 2 => size * 0.72f, 3 => size * 0.56f, _ => size * 0.46f };
            using var font = new Font("Segoe UI", em, FontStyle.Bold, GraphicsUnit.Pixel);
            using var fmt = new StringFormat
            {
                Alignment = StringAlignment.Center,
                LineAlignment = StringAlignment.Center,
                FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.NoClip,
            };
            using var brush = new SolidBrush(col);
            g.DrawString(text, font, brush, new RectangleF(-size * 0.5f, 0, size * 2f, size), fmt);
        }
        return ToIcon(bmp);
    }

    private static Icon ToIcon(Bitmap bmp)
    {
        using var png = new MemoryStream();
        bmp.Save(png, ImageFormat.Png);
        byte[] data = png.ToArray();

        using var ico = new MemoryStream();
        using var w = new BinaryWriter(ico);
        w.Write((short)0); w.Write((short)1); w.Write((short)1);
        w.Write((byte)(bmp.Width >= 256 ? 0 : bmp.Width));
        w.Write((byte)(bmp.Height >= 256 ? 0 : bmp.Height));
        w.Write((byte)0); w.Write((byte)0);
        w.Write((short)1); w.Write((short)32);
        w.Write(data.Length); w.Write(22);
        w.Write(data);
        ico.Position = 0;
        return new Icon(ico);
    }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _subscription?.Dispose();
        _subscription = null;
        _tray?.Dispose();
        _tray = null;
        _icon?.Dispose();
        _icon = null;
    }
}
