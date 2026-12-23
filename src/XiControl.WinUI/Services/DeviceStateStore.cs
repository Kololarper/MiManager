using XiControl.Contracts;
using XiControl.SystemIntegration;

namespace XiControl.WinUI.Services;

/// <summary>
/// Client-side observable projection of <see cref="IHardwareBackend"/>'s immutable <see cref="BackendSnapshot"/>.
/// Guarantees monotonically increasing revisions and dispatches UI-thread <see cref="Changed"/> notifications.
/// </summary>
public sealed class DeviceStateStore : IDisposable
{
    private readonly IHardwareBackend _backend;
    private BackendSnapshot _current;
    private volatile bool _disposed;

    public BackendSnapshot Current => Volatile.Read(ref _current);

    public event Action<BackendSnapshot, SnapshotChangeFlags>? Changed;

    public DeviceStateStore(IHardwareBackend backend)
    {
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));
        _current = backend.CurrentSnapshot;
        _backend.EventReceived += OnBackendEvent;
    }

    private void OnBackendEvent(BackendEvent evt)
    {
        if (_disposed || evt is not SnapshotChangedEvent snapEvt)
            return;

        BackendSnapshot prev;
        while (true)
        {
            prev = Volatile.Read(ref _current);
            if (snapEvt.Snapshot.Revision <= prev.Revision)
                return;
            if (Interlocked.CompareExchange(ref _current, snapEvt.Snapshot, prev) == prev)
                break;
        }

        var next = snapEvt.Snapshot;
        var flags = snapEvt.ChangedDomains;
        UiDispatcher.Post(() =>
        {
            if (!_disposed)
                Changed?.Invoke(next, flags);
        });
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _backend.EventReceived -= OnBackendEvent;
    }
}
