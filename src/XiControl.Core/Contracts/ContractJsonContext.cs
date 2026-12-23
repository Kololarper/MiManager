using System.Text.Json.Serialization;

namespace XiControl.Contracts;

/// <summary>
/// Source-generated <c>System.Text.Json</c> serialization context for Phase 2 contracts (Phase 4 IPC wire readiness).
/// Explicitly enables <see cref="JsonNumberHandling.AllowNamedFloatingPointLiterals"/> so <c>float.NaN</c>
/// telemetry and ALS lux readings serialize and deserialize safely without throwing <c>JsonException</c>.
/// </summary>
[JsonSourceGenerationOptions(
    WriteIndented = false,
    UseStringEnumConverter = true,
    NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
    PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(BackendSnapshot))]
[JsonSerializable(typeof(CapabilitiesSnapshot))]
[JsonSerializable(typeof(HardwareStateSnapshot))]
[JsonSerializable(typeof(HardwareConfigSnapshot))]
[JsonSerializable(typeof(UiSurfaceState))]
[JsonSerializable(typeof(HardwareCommand))]
[JsonSerializable(typeof(HardwareCommandResult))]
[JsonSerializable(typeof(BackendEvent))]
[JsonSerializable(typeof(TelemetrySample))]
[JsonSerializable(typeof(BatteryHealthSnapshot))]
[JsonSerializable(typeof(ThermalDomainSnapshot))]
[JsonSerializable(typeof(OemServiceSnapshot))]
[JsonSerializable(typeof(TouchpadHapticsSnapshot))]
[JsonSerializable(typeof(IpcMessage))]
public partial class ContractJsonContext : JsonSerializerContext
{
}
