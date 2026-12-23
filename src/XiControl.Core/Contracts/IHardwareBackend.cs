using XiControl.Host;

namespace XiControl.Contracts;

/// <summary>
/// Hard boundary contract separating GUI presentation from hardware/backend implementation details.
/// Designed so Phase 4 can swap <c>InProcessHardwareBackend</c> for a Named Pipe client without rewriting WinUI.
/// </summary>
public interface IHardwareBackend : IAsyncDisposable, IDisposable
{
    /// <summary>Latest atomic snapshot of capabilities, live hardware state, and hardware configuration.</summary>
    BackendSnapshot CurrentSnapshot { get; }

    /// <summary>Latest cached telemetry sample for zero-cost synchronous UI seeding.</summary>
    TelemetrySample LatestTelemetrySample { get; }

    /// <summary>Unsolicited backend-to-GUI events (snapshot changes, OSDs, edge sliders, tray updates, shell actions).</summary>
    event Action<BackendEvent>? EventReceived;

    /// <summary>Starts hardware watchers, guards, hotkeys, and initial state probe.</summary>
    Task StartAsync(CancellationToken ct = default);

    /// <summary>Executes a typed, validated hardware or configuration command in FIFO or coalesced order.</summary>
    ValueTask<HardwareCommandResult> ExecuteAsync(HardwareCommand command, CancellationToken ct = default);

    /// <summary>Ref-counted, field-mask-gated telemetry stream (0 Hz when idle or session locked).</summary>
    IDisposable SubscribeTelemetry(
        string consumerName,
        TelemetryFields fields,
        TimeSpan interval,
        Action<TelemetrySample> onSample);

    /// <summary>One-shot cached-or-fresh telemetry sample (1,200 ms freshness window).</summary>
    ValueTask<TelemetrySample> ReadTelemetryOnDemandAsync(
        TelemetryFields fields,
        CancellationToken ct = default);

    /// <summary>Ref-counted ambient light sensor (ALS) lux stream (0 Hz when zero subscribers).</summary>
    IDisposable SubscribeAmbientLux(string consumerName, Action<float> onLuxChanged);

    /// <summary>Queries cached/on-demand slow hardware reports off the UI thread.</summary>
    ValueTask<BatteryHealthSnapshot> GetBatteryHealthAsync(bool forceRefresh = false, CancellationToken ct = default);
    ValueTask<IReadOnlyList<ThermalDomainSnapshot>> GetThermalDomainsAsync(CancellationToken ct = default);
    ValueTask<IReadOnlyDictionary<string, string>> ReadFirmwareVersionsAsync(CancellationToken ct = default);
    ValueTask<OemServiceSnapshot> GetOemServiceAsync(string serviceName, CancellationToken ct = default);

    /// <summary>
    /// Non-blocking UI surface visibility hint (e.g. QuickPanelOpen) so hardware key routing and OSD
    /// suppression preserve exact 0.3.x behaviour without synchronous reverse callbacks into WinUI.
    /// </summary>
    void NotifyUiSurfaceState(UiSurfaceState surfaceState);
}
