using Microsoft.Win32;

namespace XiControl.SystemIntegration;

public interface IPowerEvents : IDisposable
{
    event Action<PowerModes>? PowerModeChanged;
    event Action? SessionEnding;
    bool IsOnline { get; }
    float BatteryLifePercent { get; }
}

public interface IDisplayEvents
{
    event Action? DisplaySettingsChanged;
}

public static class PowerLine
{
    public static bool IsOnline(PowerLineStatus status) => status != PowerLineStatus.Offline;
    public static bool IsOnline() => IsOnline(PowerStatus.Read().LineStatus);
}

/// <summary>
/// WinForms-free implementation of upstream SystemEventsSource: delivers Suspend & SessionEnding
/// synchronously (so EC charge limit re-arms before sleep/shutdown) and marshals Resume/StatusChange
/// and DisplaySettingsChanged onto the UI thread via <see cref="UiDispatcher"/>.
/// </summary>
public sealed class SystemEventsSource : IPowerEvents, IDisplayEvents
{
    public event Action<PowerModes>? PowerModeChanged;
    public event Action? SessionEnding;
    public event Action? DisplaySettingsChanged;

    private bool _disposed;

    public bool IsOnline => PowerLine.IsOnline();
    public float BatteryLifePercent => PowerStatus.Read().BatteryLifePercent;

    public SystemEventsSource()
    {
        SystemEvents.PowerModeChanged += OnPower;
        SystemEvents.SessionEnding += OnSession;
        SystemEvents.DisplaySettingsChanged += OnDisplay;
    }

    private void OnPower(object? s, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Suspend)
            PowerModeChanged?.Invoke(e.Mode);
        else
            UiDispatcher.Post(() => PowerModeChanged?.Invoke(e.Mode));
    }

    private void OnSession(object? s, SessionEndingEventArgs e) => SessionEnding?.Invoke();

    private void OnDisplay(object? s, EventArgs e) => UiDispatcher.Post(() => DisplaySettingsChanged?.Invoke());

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        SystemEvents.PowerModeChanged -= OnPower;
        SystemEvents.SessionEnding -= OnSession;
        SystemEvents.DisplaySettingsChanged -= OnDisplay;
    }
}
