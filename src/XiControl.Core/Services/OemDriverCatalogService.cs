using XiControl.SystemIntegration;

namespace XiControl.Services;

/// <summary>
/// GUI-local unprivileged OEM driver catalog checker wrapping upstream <see cref="OemDriverCheck"/>.
/// Keeps outbound HTTPS driver queries out of the hardware backend so Phase 4's elevated MMHP process
/// remains strictly zero-network; local firmware version strings are injected via delegate.
/// </summary>
public sealed class OemDriverCatalogService
{
    public const string DeviceServiceName = OemService.DeviceService;
    public const string BaseServiceName = OemService.BaseService;
    public const string TouchpadFirmwareModule = OemProtocol.TouchpadFirmware;
    public const string PanelFirmwareModule = OemProtocol.PanelFirmware;
    public const string TouchpadPartSeparator = DriverMatch.PartSeparator;

    private readonly object _stateLock = new();
    private DriverCheckResult _current = DriverCheckResult.None;
    private int _inFlight;

    public static bool IsFirmwareModule(string module) => OemProtocol.IsFirmware(module);

    public DriverCheckResult Current
    {
        get { lock (_stateLock) return _current; }
    }

    public event Action<DriverCheckResult>? Changed;

    public async Task<DriverCheckResult> CheckDriversAsync(
        Func<CancellationToken, ValueTask<IReadOnlyDictionary<string, string>>> readFirmwareVersionsAsync,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(readFirmwareVersionsAsync);
        if (Interlocked.Exchange(ref _inFlight, 1) == 1)
            return Current;

        DriverCheckResult previous;
        lock (_stateLock)
        {
            previous = _current;
            _current = previous with { Status = DriverCheckStatus.Running };
        }
        Changed?.Invoke(Current);

        try
        {
            IReadOnlyDictionary<string, string> fwVersions;
            try
            {
                fwVersions = await readFirmwareVersionsAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Log.Ex("OemDriverCatalogService.ReadFirmware", ex);
                fwVersions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            }

            var result = await Task.Run(
                () => OemDriverCheck.RunAsync(mod => fwVersions.TryGetValue(mod, out var v) ? v : null),
                ct).ConfigureAwait(false);

            lock (_stateLock) _current = result;
            Changed?.Invoke(result);
            return result;
        }
        catch (Exception ex)
        {
            Log.Ex("OemDriverCatalogService.CheckDrivers", ex);
            var failed = previous with { Status = DriverCheckStatus.Failed, CheckedAt = DateTime.Now };
            lock (_stateLock) _current = failed;
            Changed?.Invoke(failed);
            return failed;
        }
        finally
        {
            Volatile.Write(ref _inFlight, 0);
        }
    }
}
