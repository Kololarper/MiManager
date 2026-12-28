using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using XiControl.Contracts;
using XiControl.Diagnostics;
using XiControl.Host;
using XiControl.WinUI.Controls;
using XiControl.WinUI.Helpers;
using XiControl.WinUI.Services;

namespace XiControl.WinUI.Views.Developer.Pages;

internal static class DevHardwarePage
{
    public static (UIElement View, Action StopLive) Build(SettingsContext ctx)
    {
        var stack = Win11Ui.CreatePageStack(
            "Hardware & Sensors",
            "Live/on-demand telemetry, DPTF thermal domains, battery health, ALS lux stream, input nodes, key bindings, and OEM services.");
        var dq = stack.DispatcherQueue;

        IDisposable? telSub = null;
        IDisposable? luxSub = null;

        void StopLive()
        {
            telSub?.Dispose();
            telSub = null;
            luxSub?.Dispose();
            luxSub = null;
        }

        // 1. Telemetry Hub (on-demand + optional 1 Hz live toggle)
        stack.Children.Add(Win11Ui.SectionHeader("Unified telemetry hub"));
        var telText = DevUi.MonoBlock("Click \"Refresh\" or toggle Live 1 Hz (0 Hz while idle).");

        void RenderSample(TelemetrySample sample)
        {
            var st = ctx.Store.Current.State;
            string gpu = sample.GpuAvailable ? $"{sample.GpuPercent:F0}% ({sample.GpuWatts:F1} W, {sample.GpuMhz:F0} MHz)" : "N/A";
            string npu = sample.NpuPresent ? $"{sample.NpuPercent:F0}%" : "N/A";
            string temp = sample.TempPresent ? $"{sample.TempCelsius:F1} °C ({sample.TempSource})" : "N/A";
            telText.Text =
                $"CPU: {sample.CpuPercent:F0}%  |  GPU: {gpu}  |  NPU: {npu}\n" +
                $"RAM: {sample.RamUsedGb:F1}/{sample.RamTotalGb:F1} GB ({sample.RamPercent:F0}%)  |  Temp: {temp}\n" +
                $"Battery: {(st.BatteryPercent?.ToString() ?? "—")}% ({(st.IsAcOnline ? "AC" : "DC")})  |  Power: {sample.EffectivePowerWatts:F1} W  |  Adapter: {sample.AdapterWatts} W  |  Mode: {st.ActivePerfMode?.ToString() ?? "—"}";
        }

        var liveTelSwitch = Win11Ui.Switch(false, on =>
        {
            telSub?.Dispose();
            telSub = null;
            if (on)
                telSub = ctx.Backend.SubscribeTelemetry("DevConsole", TelemetryFields.MonitorAll, TimeSpan.FromSeconds(1), s => dq.TryEnqueue(() => RenderSample(s)));
        });
        var refreshTelBtn = new Button { Content = "Refresh" };
        refreshTelBtn.Click += async (_, _) =>
        {
            refreshTelBtn.IsEnabled = false;
            try
            {
                var sample = await ctx.Backend.ReadTelemetryOnDemandAsync(TelemetryFields.MonitorAll);
                RenderSample(sample);
                DiagnosticLogBuffer.Shared.Record("Telemetry", "OnDemandSnapshot", "OK");
            }
            catch (Exception ex) { telText.Text = $"Failed: {ex.Message}"; }
            finally { refreshTelBtn.IsEnabled = true; }
        };
        var telControls = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { refreshTelBtn, new TextBlock { Text = "Live 1 Hz", VerticalAlignment = VerticalAlignment.Center, FontSize = 12 }, liveTelSwitch },
        };
        stack.Children.Add(Win11Ui.Card("Sensor readout", "CPU, GPU, NPU, RAM, temperature, battery, and power draw.", telControls, FluentRegularIcon.Gauge));
        stack.Children.Add(DevUi.MonoPanel(telText));

        // 2. DPTF Thermal Domains
        stack.Children.Add(Win11Ui.SectionHeader("DPTF thermal domains"));
        var thermalText = DevUi.MonoBlock("Click \"Query domains\" to scan all thermal sensor indexes.");
        var thermalBtn = new Button { Content = "Query domains" };
        thermalBtn.Click += async (_, _) =>
        {
            thermalBtn.IsEnabled = false;
            try
            {
                var domains = await ctx.Backend.GetThermalDomainsAsync();
                int? sel = ctx.Store.Current.Config.TemperatureDomainIndex;
                var sb = new StringBuilder();
                foreach (var d in domains)
                    sb.AppendLine($"Domain {d.Index,2}: {d.Celsius,3} °C  |  Plausible={d.IsPlausible}{(sel == d.Index ? "  [SELECTED]" : "")}");
                thermalText.Text = sb.Length > 0 ? sb.ToString().TrimEnd() : "No DPTF thermal domains returned.";
            }
            catch (Exception ex) { thermalText.Text = $"Failed: {ex.Message}"; }
            finally { thermalBtn.IsEnabled = true; }
        };
        stack.Children.Add(Win11Ui.Card("Thermal domain scanner", "Inspects raw DPTF temperatures and plausibility flags.", thermalBtn, FluentRegularIcon.Temperature));
        stack.Children.Add(DevUi.MonoPanel(thermalText));

        // 3. Battery Health & Charge Care
        stack.Children.Add(Win11Ui.SectionHeader("Battery, charging & display"));
        var batText = DevUi.MonoBlock("Click \"Query battery\" to force-read SOH, cycles, and capacities.");
        var batBtn = new Button { Content = "Query battery" };
        batBtn.Click += async (_, _) =>
        {
            batBtn.IsEnabled = false;
            try
            {
                var bat = await ctx.Backend.GetBatteryHealthAsync(forceRefresh: true);
                var c = ctx.Store.Current.Config;
                var st = ctx.Store.Current.State;
                batText.Text =
                    $"SOH: {(bat.HealthPercent?.ToString() ?? "—")}%  |  Cycles: {(bat.Cycles?.ToString() ?? "—")}  |  Full: {bat.FullWh:F2} Wh / Design: {bat.DesignWh:F2} Wh\n" +
                    $"ChargeCare: {c.ChargeCareEnabled} ({c.CareLimitPercent}%)  |  Unsupported: {c.ChargeLimitUnsupported}\n" +
                    $"TravelMode: {c.TravelModeEnabled} ({c.TravelLimitPercent}%)  |  Choices: [{string.Join(", ", c.AvailableTravelChoices)}]%\n" +
                    $"EnergySaver: Active={st.IsEnergySaverActive}, EcoSync={c.EnergySaverEcoSync}, PowerModeSync={c.WindowsPowerModeSync} (Blocked={ctx.Store.Current.Capabilities.PowerModeSyncBlockedByOemService})";
            }
            catch (Exception ex) { batText.Text = $"Failed: {ex.Message}"; }
            finally { batBtn.IsEnabled = true; }
        };
        stack.Children.Add(Win11Ui.Card("Battery & power state", "Forces a fresh battery health readout and displays charge thresholds.", batBtn, FluentRegularIcon.BatteryCharge));
        stack.Children.Add(DevUi.MonoPanel(batText));

        // 4. ALS Lux Stream & Brightness Curves
        var luxText = DevUi.MonoBlock("Idle (toggle Live Lux to subscribe to ALS stream).");
        var luxSwitch = Win11Ui.Switch(false, on =>
        {
            luxSub?.Dispose();
            luxSub = null;
            if (on)
            {
                luxSub = ctx.Backend.SubscribeAmbientLux("DevConsole", lux => dq.TryEnqueue(() =>
                {
                    var cfg = ctx.Store.Current.Config;
                    luxText.Text =
                        $"Ambient Lux: {(float.IsNaN(lux) ? "NaN" : $"{lux:F1} lx")}  |  WinAdaptive: {ctx.Store.Current.State.IsAdaptiveBrightnessEnabledInWindows}\n" +
                        $"AutoBrightness: {cfg.AutoBrightnessEnabled} (Learn={cfg.AutoBrightnessLearning}, Revert={cfg.AutoBrightnessRevertMode ?? "always"}, Median={cfg.AutoBrightnessMedianSec}s, Hyst={cfg.AutoBrightnessHysteresis:F2})\n" +
                        $"AC Curve ({cfg.BrightnessCurveAc.Length} pts): {string.Join(", ", cfg.BrightnessCurveAc.Select(p => $"{p.Lux:F0}lx->{p.Percent:F0}%"))}\n" +
                        $"DC Curve ({cfg.BrightnessCurveBattery.Length} pts): {string.Join(", ", cfg.BrightnessCurveBattery.Select(p => $"{p.Lux:F0}lx->{p.Percent:F0}%"))}";
                }));
            }
        });
        stack.Children.Add(Win11Ui.Card("Ambient light sensor & curves", "Subscribes directly to the ref-counted ALS lux stream.", luxSwitch, FluentRegularIcon.WeatherSunny));
        stack.Children.Add(DevUi.MonoPanel(luxText));

        // 5. Input, Touchpad Haptics & Key Bindings
        stack.Children.Add(Win11Ui.SectionHeader("Input, touchpad & hotkeys"));
        var curSnap = ctx.Store.Current;
        var curCfg = curSnap.Config;
        var curCaps = curSnap.Capabilities;
        var hap = curSnap.State.TouchpadHaptics;
        var inputInfo = new StringBuilder();
        inputInfo.AppendLine($"Touchpad: Node={curCaps.HasTouchpadToggle}, Enabled={(curSnap.State.IsTouchpadEnabled?.ToString() ?? "—")}, KeepOff={curCfg.TouchpadKeepOff}, AapDisabled={(curCaps.PrecisionTouchpadAapDisabled?.ToString() ?? "—")}");
        inputInfo.AppendLine($"Edges: Supported={curCaps.HasTouchpadEdges}, On={curCfg.TouchpadEdgeSlidersEnabled}, Width={curCfg.TouchpadEdgeWidthMm}mm, Modifier='{curCfg.TouchpadEdgeSliderModifier}', Swipes={curCfg.TouchpadEdgeSwipesPerRange}, Swap={curCfg.TouchpadEdgeSwap}");
        inputInfo.AppendLine($"Haptics: {(hap is null ? "Unavailable" : $"Vib={hap.Vibration}, Pressure={hap.Pressure}, Slide={hap.SlideStrength}, EdgeMs={curCfg.TouchpadEdgeHapticsMs}")}");
        inputInfo.AppendLine($"5-finger pinch: {curCfg.FiveFingerPinchScreenshot}  |  Touchscreen: Node={curCaps.HasTouchscreenToggle}, Enabled={(curSnap.State.IsTouchscreenEnabled?.ToString() ?? "—")}");
        inputInfo.AppendLine($"Keys: MiClick={curCfg.MiClickAction ?? "none"}, MiDouble={curCfg.MiDoubleAction ?? "none"}, MiHold={curCfg.MiHoldAction ?? "none"}");
        inputInfo.AppendLine($"      Settings={curCfg.SettingsKeyAction ?? "none"}, AI={curCfg.AiKeyAction ?? "none"}, Proj={curCfg.ProjKeyAction ?? "none"}, Copilot={curCfg.CopilotKeyAction ?? "none"}, HeavyPress={curCfg.TouchpadHeavyPressAction ?? "none"}");
        stack.Children.Add(DevUi.MonoPanel(DevUi.MonoBlock(inputInfo.ToString().TrimEnd())));

        // 6. OEM Services & Firmware Versions
        stack.Children.Add(Win11Ui.SectionHeader("OEM services & firmware"));
        var fwText = DevUi.MonoBlock("Click \"Read versions\" to query OEM services and firmware versions.");
        var fwBtn = new Button { Content = "Read versions" };
        fwBtn.Click += async (_, _) =>
        {
            fwBtn.IsEnabled = false;
            try
            {
                var sb = new StringBuilder();
                var svcs = ctx.Store.Current.State.OemServices;
                sb.AppendLine(svcs.Length == 0
                    ? "OEM services: (none queried yet — open Drivers page or wait)"
                    : string.Join("\n", svcs.Select(s => $"Service {s.ServiceName}: State={s.State}, Start={s.StartType}")));
                var fw = await ctx.Backend.ReadFirmwareVersionsAsync();
                sb.AppendLine();
                sb.AppendLine(fw.Count == 0
                    ? "Firmware versions: (none returned)"
                    : string.Join("\n", fw.OrderBy(k => k.Key).Select(k => $"{k.Key}: {k.Value}")));
                fwText.Text = sb.ToString().TrimEnd();
            }
            catch (Exception ex) { fwText.Text = $"Failed: {ex.Message}"; }
            finally { fwBtn.IsEnabled = true; }
        };
        stack.Children.Add(Win11Ui.Card("OEM driver & firmware readout", "Queries Xiaomi service states and installed component versions.", fwBtn, FluentRegularIcon.WrenchScrewdriver));
        stack.Children.Add(DevUi.MonoPanel(fwText));

        return (stack, StopLive);
    }
}
