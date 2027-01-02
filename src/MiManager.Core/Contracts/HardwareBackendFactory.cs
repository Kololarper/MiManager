using MiManager.Backend;
using MiManager.Extensions;
using MiManager.SystemIntegration;

namespace MiManager.Contracts;

/// <summary>
/// Single public bootstrap factory for creating <see cref="IHardwareBackend"/> implementations
/// from the GUI composition root (<c>App.xaml.cs</c>) or headless Mi Hardware Service daemon (<c>MiHardwareService.exe</c>).
/// </summary>
public static class HardwareBackendFactory
{
    public static IHardwareBackend CreateInProcess(UiPreferencesService uiPreferences, bool deferInitialCaps = false)
    {
        ArgumentNullException.ThrowIfNull(uiPreferences);
        return new InProcessHardwareBackend(uiPreferences, deferInitialCaps: deferInitialCaps);
    }

    public static IHardwareBackend CreateNamedPipe(
        string? pipeName = null,
        Func<CancellationToken, Task>? ensureServerRunning = null,
        TimeSpan? commandTimeout = null) =>
        new NamedPipeHardwareBackend(pipeName, ensureServerRunning, commandTimeout);

    public static IDisposable StartPipeServer(
        IHardwareBackend backend,
        string? pipeName = null,
        Action<string>? onShutdownRequested = null)
    {
        ArgumentNullException.ThrowIfNull(backend);
        var server = new MmhpPipeServer(backend, pipeName, onShutdownRequested: onShutdownRequested);
        server.Start();
        return server;
    }

    public static void AttachWakeListener(IHardwareBackend backend, InstanceWake wake, bool showNow)
    {
        ArgumentNullException.ThrowIfNull(backend);
        ArgumentNullException.ThrowIfNull(wake);
        if (backend is InProcessHardwareBackend inProc)
            inProc.AttachWake(wake, showNow);
    }

    public static Task RequestGracefulShutdownAsync(
        IHardwareBackend backend,
        string reason = "Exit",
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(backend);
        if (backend is NamedPipeHardwareBackend pipe)
            return pipe.RequestServerShutdownAsync(reason, ct);
        return Task.CompletedTask;
    }
}
