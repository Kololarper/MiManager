using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using XiControl.Contracts;
using XiControl.Diagnostics;
using XiControl.Extensions;
using XiControl.SystemIntegration;
using XiControl.Updates;
using XiControl.WinUI.Controls;
using XiControl.WinUI.Services;

namespace XiControl.WinUI.Views.Developer;

internal sealed record DevFeatureDef(
    string Key,
    string Title,
    string Description,
    Func<HardwareCapabilityReport, FeatureSupportState> Selector,
    bool HasProbe = false);

internal sealed class DevConsoleState
{
    public string LastFullReport { get; set; } = "";
    public string LastAuditSummary { get; set; } = "";
    public Action OnOverridesChanged { get; init; } = () => { };
    public Action<string> NotifyStatus { get; init; } = _ => { };
    public Action RefreshCapabilitiesTab { get; set; } = () => { };
}

internal static class DevUi
{
    public static readonly DevFeatureDef[] Features =
    [
        new("BatteryCare", "Battery Care", "Charge threshold limit control (MIFS 0x10/0x02).", r => r.BatteryCare, HasProbe: true),
        new("PerformanceModes", "Performance modes", "Thermal/power mode switching (MIFS 0x08).", r => r.PerformanceModes, HasProbe: true),
        new("AdapterWatts", "Adapter wattage", "PD charger wattage readout (MIFS 0x10/0x06).", r => r.AdapterWatts),
        new("BatteryHealth", "Battery health", "State of health (SOH) telemetry (MIFS 0x10/0x01).", r => r.BatteryHealth, HasProbe: true),
        new("KeyboardBacklight", "Keyboard illumination", "Backlight event detection (HID_EVENT20 0x05).", r => r.KeyboardBacklight, HasProbe: true),
        new("NumpadBacklight", "Numpad illumination", "Numpad backlight capability (no documented Bitland WMI read).", r => r.NumpadBacklight),
        new("TouchpadToggle", "Touchpad toggle", "Enable/disable Precision Touchpad HID node.", r => r.TouchpadToggle, HasProbe: true),
        new("TouchpadGestures", "Touchpad gestures", "Edge sliders, haptics, and multi-finger gesture support.", r => r.TouchpadGestures, HasProbe: true),
        new("TouchscreenToggle", "Touchscreen toggle", "Enable/disable touchscreen HID node.", r => r.TouchscreenToggle, HasProbe: true),
        new("AmbientLightSensor", "Ambient light sensor", "Hardware lux sensor readout.", r => r.AmbientLightSensor, HasProbe: true),
        new("AutoBrightness", "Automatic brightness", "ALS-driven automatic screen brightness curve.", r => r.AutoBrightness),
        new("ScreenBrightness", "Screen brightness", "Internal panel brightness control.", r => r.ScreenBrightness, HasProbe: true),
        new("NpuTelemetry", "NPU telemetry", "Neural Processing Unit utilization monitoring.", r => r.NpuTelemetry),
    ];

    public static ScrollViewer WrapScroll(UIElement content) => new()
    {
        Content = content,
        Padding = new Thickness(32, 14, 32, 28),
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
    };

    public static TextBlock MonoBlock(string text = "", double fontSize = 11.5) => new()
    {
        Text = text,
        FontFamily = new FontFamily("Cascadia Mono, Consolas"),
        FontSize = fontSize,
        TextWrapping = TextWrapping.Wrap,
        IsTextSelectionEnabled = true,
        Opacity = 0.88,
    };

    public static TextBox MonoBox(string text = "", double minHeight = 180, double maxHeight = 360) => new()
    {
        Text = text,
        IsReadOnly = true,
        AcceptsReturn = true,
        TextWrapping = TextWrapping.NoWrap,
        FontFamily = new FontFamily("Cascadia Mono, Consolas"),
        FontSize = 11.5,
        MinHeight = minHeight,
        MaxHeight = maxHeight,
    };

    public static Border MonoPanel(UIElement child)
    {
        var border = new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 10, 12, 10),
            Margin = new Thickness(0, 2, 0, 6),
            Child = child,
        };
        if (Win11Ui.TryGetThemeBrush("CardBackgroundFillColorDefaultBrush") is Brush bg) border.Background = bg;
        if (Win11Ui.TryGetThemeBrush("CardStrokeColorDefaultBrush") is Brush stroke) border.BorderBrush = stroke;
        return border;
    }

    public static Style? TryGetAccentButtonStyle() =>
        Application.Current.Resources.TryGetValue("AccentButtonStyle", out object? val) ? val as Style : null;

    public static void CopyText(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        var dp = new DataPackage();
        dp.SetText(text);
        Clipboard.SetContent(dp);
    }

    public static string RedactForGitHub(string text, CapabilitiesSnapshot caps)
    {
        if (string.IsNullOrEmpty(text)) return "";
        string result = text;
        if (!string.IsNullOrWhiteSpace(caps.SerialFull))
            result = result.Replace(caps.SerialFull, "<REDACTED-SERIAL>", StringComparison.OrdinalIgnoreCase);

        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(userProfile))
            result = result.Replace(userProfile, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);

        string userName = Environment.UserName;
        if (!string.IsNullOrWhiteSpace(userName) && userName.Length >= 3)
            result = Regex.Replace(result, $@"\\Users\\{Regex.Escape(userName)}\b", @"\\Users\\%USERNAME%", RegexOptions.IgnoreCase);

        return result;
    }

    public static string GetReleaseKeyFingerprint()
    {
        try
        {
            byte[] x = Convert.FromBase64String(UpdateSignatureVerifier.TrustedPublicKeyX);
            byte[] y = Convert.FromBase64String(UpdateSignatureVerifier.TrustedPublicKeyY);
            byte[] combined = new byte[x.Length + y.Length];
            Buffer.BlockCopy(x, 0, combined, 0, x.Length);
            Buffer.BlockCopy(y, 0, combined, x.Length, y.Length);
            byte[] hash = SHA256.HashData(combined);
            return Convert.ToHexString(hash[..8]);
        }
        catch
        {
            return "INVALID";
        }
    }

    public static string AppVersion()
    {
        string? raw = typeof(DevUi).Assembly.GetName().Version?.ToString(3);
        return string.IsNullOrWhiteSpace(raw) ? "0.11.1" : raw;
    }

    public static async Task<(bool Ok, string Detail, string? Error)> RunSingleProbeAsync(SettingsContext ctx, string key)
    {
        try
        {
            var caps = ctx.Store.Current.Capabilities;
            var st = ctx.Store.Current.State;
            var cfg = ctx.Store.Current.Config;
            var overrides = ctx.UiPrefs.Current.CapabilityOverrides;

            switch (key)
            {
                case "ScreenBrightness":
                    return st.ScreenBrightnessPercent is int pct
                        ? (true, $"{pct}%", null)
                        : (false, "Unavailable", "No brightness value cached.");

                case "BatteryCare":
                {
                    var res = await ctx.Backend.ExecuteAsync(new RefreshHardwareStateCommand(false)).ConfigureAwait(false);
                    var cur = ctx.Store.Current.Config;
                    return (res.Succeeded, $"Enabled={cur.ChargeCareEnabled}, Limit={cur.CareLimitPercent}%, Unsupported={cur.ChargeLimitUnsupported}", res.Succeeded ? null : res.ErrorDetail);
                }

                case "BatteryHealth":
                {
                    var bat = await ctx.Backend.GetBatteryHealthAsync(forceRefresh: true).ConfigureAwait(false);
                    return (bat.HealthPercent.HasValue || bat.DesignWh > 0,
                        $"SOH={(bat.HealthPercent?.ToString() ?? "—")}%, Cycles={(bat.Cycles?.ToString() ?? "—")}, Full={bat.FullWh:F1} Wh, Design={bat.DesignWh:F1} Wh",
                        null);
                }

                case "PerformanceModes":
                {
                    var res = await ctx.Backend.ExecuteAsync(new RefreshHardwareStateCommand(false)).ConfigureAwait(false);
                    var curSt = ctx.Store.Current.State;
                    return (res.Succeeded && curSt.ActivePerfMode.HasValue,
                        $"Active={curSt.ActivePerfMode?.ToString() ?? "Unknown"}, Visible={curSt.VisiblePerfModes.Length}",
                        res.Succeeded ? null : res.ErrorDetail);
                }

                case "TouchpadToggle":
                    return (caps.HasTouchpadToggle,
                        $"NodePresent={caps.HasTouchpadToggle}, Enabled={(st.IsTouchpadEnabled?.ToString() ?? "—")}, AapDisabled={(caps.PrecisionTouchpadAapDisabled?.ToString() ?? "—")}",
                        null);

                case "TouchpadGestures":
                    return (true,
                        $"EdgesSupported={caps.HasTouchpadEdges}, EdgeSlidersOn={cfg.TouchpadEdgeSlidersEnabled}, Modifier={cfg.TouchpadEdgeSliderModifier}, Haptics={caps.HasTouchpadHaptics}",
                        null);

                case "TouchscreenToggle":
                    return (caps.HasTouchscreenToggle,
                        $"NodePresent={caps.HasTouchscreenToggle}, Enabled={(st.IsTouchscreenEnabled?.ToString() ?? "—")}",
                        null);

                case "AmbientLightSensor":
                    return (caps.HasAmbientLightSensor,
                        $"Present={caps.HasAmbientLightSensor}, Lux={(float.IsNaN(st.CurrentAmbientLux) ? "NaN" : $"{st.CurrentAmbientLux:F1}")}, WinAdaptive={st.IsAdaptiveBrightnessEnabledInWindows}",
                        null);

                case "KeyboardBacklight":
                {
                    var state = caps.ResolveFeature("KeyboardBacklight", r => r.KeyboardBacklight, overrides).State;
                    return (true, $"State={state} (event-driven HID_EVENT20 0x05; no safe WMI read)", null);
                }

                default:
                    return (true, "No direct probe implemented", null);
            }
        }
        catch (Exception ex)
        {
            return (false, "Exception", ex.Message);
        }
    }

    public static string BuildDefaultExportHeader(SettingsContext ctx, DevConsoleState state, bool redact)
    {
        var snap = ctx.Store.Current;
        var caps = snap.Capabilities;
        var overrides = ctx.UiPrefs.Current.CapabilityOverrides;

        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(state.LastFullReport))
        {
            sb.AppendLine(state.LastFullReport.TrimEnd());
        }
        else
        {
            sb.AppendLine($"Mi Manager: {AppVersion()}");
            sb.AppendLine($"Model: {caps.DeviceModelLine ?? "—"}");
            sb.AppendLine($"Board / Product: {caps.ProductCode ?? "—"}");
            sb.AppendLine($"BIOS: {caps.BiosVersionLine ?? caps.RawBiosVersion ?? "—"}");
            sb.AppendLine($"Portable: {caps.IsPortableMode} | Rev: {snap.Revision}");
            sb.AppendLine($"MiCommonInterface: {(caps.HasMifsInterface ? "Present" : "Unavailable")}");
            sb.AppendLine();
            foreach (var f in Features)
            {
                var det = caps.GetFeatureState(f.Selector);
                var (eff, ovr) = caps.ResolveFeature(f.Key, f.Selector, overrides);
                sb.AppendLine($"{f.Key}: detected={det}, effective={eff}{(ovr ? " [OVERRIDDEN]" : "")}");
            }
        }

        string raw = sb.ToString();
        return redact ? RedactForGitHub(raw, caps) : raw;
    }

    public static string SafeFileSummary(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "Path unavailable";
        if (!File.Exists(path)) return "Not created yet";
        var fi = new FileInfo(path);
        return $"Exists · {fi.Length:N0} bytes · Modified {fi.LastWriteTime:yyyy-MM-dd HH:mm}";
    }

    public static string ResolveConfigDir(CapabilitiesSnapshot caps) =>
        !string.IsNullOrWhiteSpace(caps.DataDirectoryPath)
            ? caps.DataDirectoryPath
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Mi Manager");

    public static string ResolveLocalAppDir(CapabilitiesSnapshot caps) =>
        caps.IsPortableMode && !string.IsNullOrWhiteSpace(caps.DataDirectoryPath)
            ? caps.DataDirectoryPath
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Mi Manager");

    public static string LogEntrySummary()
    {
        var entries = DiagnosticLogBuffer.Shared.SnapshotNewestFirst();
        int errs = entries.Count(e => string.Equals(e.Result, "Failed", StringComparison.OrdinalIgnoreCase) || !string.IsNullOrWhiteSpace(e.Error));
        return $"{entries.Count} buffered · {errs} error{(errs == 1 ? "" : "s")}";
    }
}
