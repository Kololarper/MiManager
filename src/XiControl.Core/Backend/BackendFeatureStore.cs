using System.Text.Json;
using XiControl.Config;
using XiControl.Extensions;

namespace XiControl.Backend;

internal sealed record BackendFeatureState
{
    public int SchemaVersion { get; init; } = 1;
    public bool EnergySaverEcoSync { get; init; } = true;
    public bool FiveFingerPinchScreenshot { get; init; } = true;
    public string TouchpadEdgeSliderModifier { get; init; } = "none";
    public bool AutoStartHardwareOnly { get; init; }
    public string ActivePanelProfile { get; init; } = "native";
    public bool ImportedFromForkConfig { get; init; }
}

/// <summary>
/// Single-writer persistence for backend-owned fork hardware watcher flags (<c>backend-extensions.json</c>).
/// Keeps <c>EnergySaverEcoSync</c> and <c>FiveFingerPinchScreenshot</c> isolated from GUI-owned
/// <c>extensions.json</c> without modifying untouched upstream <c>AppConfig</c>.
/// </summary>
internal sealed class BackendFeatureStore
{
    public const string FileName = "backend-extensions.json";

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    private readonly string _path;
    private readonly object _gate = new();
    private BackendFeatureState _state;

    public string FilePath => _path;

    public bool EnergySaverEcoSync
    {
        get { lock (_gate) return _state.EnergySaverEcoSync; }
    }

    public bool FiveFingerPinchScreenshot
    {
        get { lock (_gate) return _state.FiveFingerPinchScreenshot; }
    }

    public string TouchpadEdgeSliderModifier
    {
        get { lock (_gate) return _state.TouchpadEdgeSliderModifier; }
    }

    public bool AutoStartHardwareOnly
    {
        get { lock (_gate) return _state.AutoStartHardwareOnly; }
    }

    public string ActivePanelProfile
    {
        get { lock (_gate) return _state.ActivePanelProfile ?? "native"; }
    }

    public BackendFeatureStore(string? path = null)
    {
        _path = path ?? Path.Combine(AppPaths.DataDir, FileName);
        _state = LoadCore(_path);
    }

    /// <summary>
    /// Performs a one-time non-destructive import of <c>EnergySaverEcoSync</c> and
    /// <c>FiveFingerPinchScreenshot</c> from legacy <see cref="ForkConfig"/> (<c>extensions.json</c>).
    /// </summary>
    public bool ImportFromLegacyForkConfigIfNeeded(ForkConfig? forkCfg)
    {
        if (forkCfg is null) return false;
        lock (_gate)
        {
            if (_state.ImportedFromForkConfig || File.Exists(_path))
                return false;

            var imported = new BackendFeatureState
            {
                SchemaVersion = 1,
                EnergySaverEcoSync = forkCfg.EnergySaverEcoSync,
                FiveFingerPinchScreenshot = forkCfg.FiveFingerPinchScreenshot,
                ImportedFromForkConfig = true,
            };

            if (SaveCore(_path, imported))
            {
                _state = imported;
                Log.Write("BackendFeatureStore: imported EnergySaverEcoSync & FiveFingerPinchScreenshot from extensions.json -> backend-extensions.json");
                return true;
            }

            return false;
        }
    }

    public void SetEnergySaverEcoSync(bool enabled)
    {
        lock (_gate)
        {
            if (_state.EnergySaverEcoSync == enabled && _state.ImportedFromForkConfig)
                return;
            var next = _state with { EnergySaverEcoSync = enabled, ImportedFromForkConfig = true };
            if (SaveCore(_path, next))
                _state = next;
        }
    }

    public void SetFiveFingerPinchScreenshot(bool enabled)
    {
        lock (_gate)
        {
            if (_state.FiveFingerPinchScreenshot == enabled && _state.ImportedFromForkConfig)
                return;
            var next = _state with { FiveFingerPinchScreenshot = enabled, ImportedFromForkConfig = true };
            if (SaveCore(_path, next))
                _state = next;
        }
    }

    public void SetTouchpadEdgeSliderModifier(string? modifier)
    {
        string normalized = ModifierEdgeSliderController.NormalizeModifier(modifier);
        lock (_gate)
        {
            if (string.Equals(_state.TouchpadEdgeSliderModifier, normalized, StringComparison.OrdinalIgnoreCase)
                && _state.ImportedFromForkConfig)
                return;
            var next = _state with { TouchpadEdgeSliderModifier = normalized, ImportedFromForkConfig = true };
            if (SaveCore(_path, next))
                _state = next;
        }
    }

    public void SetAutoStartHardwareOnly(bool hardwareOnly)
    {
        lock (_gate)
        {
            if (_state.AutoStartHardwareOnly == hardwareOnly && _state.ImportedFromForkConfig)
                return;
            var next = _state with { AutoStartHardwareOnly = hardwareOnly, ImportedFromForkConfig = true };
            if (SaveCore(_path, next))
                _state = next;
        }
    }

    public void SetActivePanelProfile(string profileId)
    {
        string normalized = string.IsNullOrWhiteSpace(profileId) ? "native" : profileId.Trim();
        lock (_gate)
        {
            if (string.Equals(_state.ActivePanelProfile, normalized, StringComparison.OrdinalIgnoreCase)
                && _state.ImportedFromForkConfig)
                return;
            var next = _state with { ActivePanelProfile = normalized, ImportedFromForkConfig = true };
            if (SaveCore(_path, next))
                _state = next;
        }
    }

    private static BackendFeatureState LoadCore(string path)
    {
        try
        {
            if (!File.Exists(path))
                return new BackendFeatureState();

            string json = File.ReadAllText(path);
            if (string.IsNullOrWhiteSpace(json))
                return new BackendFeatureState();

            var parsed = JsonSerializer.Deserialize<BackendFeatureState>(json, JsonOpts);
            if (parsed is null)
            {
                _ = JsonFileSafety.QuarantineCorruptFile(path, "BackendFeatureStore");
                return new BackendFeatureState();
            }

            return parsed;
        }
        catch (JsonException ex)
        {
            Log.Ex("BackendFeatureStore.Load", ex);
            _ = JsonFileSafety.QuarantineCorruptFile(path, "BackendFeatureStore");
            return new BackendFeatureState();
        }
        catch (NotSupportedException ex)
        {
            Log.Ex("BackendFeatureStore.Load", ex);
            _ = JsonFileSafety.QuarantineCorruptFile(path, "BackendFeatureStore");
            return new BackendFeatureState();
        }
        catch (IOException ex)
        {
            Log.Ex("BackendFeatureStore.Load.Io", ex);
            return new BackendFeatureState();
        }
        catch (UnauthorizedAccessException ex)
        {
            Log.Ex("BackendFeatureStore.Load.Access", ex);
            return new BackendFeatureState();
        }
        catch (Exception ex)
        {
            Log.Ex("BackendFeatureStore.Load", ex);
            return new BackendFeatureState();
        }
    }

    private static bool SaveCore(string path, BackendFeatureState state)
    {
        try
        {
            string json = JsonSerializer.Serialize(state, JsonOpts);
            JsonFileSafety.AtomicWriteText(path, json);
            return true;
        }
        catch (Exception ex)
        {
            Log.Ex("BackendFeatureStore.Save", ex);
            return false;
        }
    }
}
