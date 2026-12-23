using System.Buffers.Binary;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Serialization;
using XiControl.Host;

namespace XiControl.Contracts;

/// <summary>Shared constants and ACL helpers for the local Named Pipe IPC channel between GUI and MMHP.</summary>
public static class IpcConstants
{
    public const int ProtocolVersion = 1;
    public const int MaxFrameBytes = 256 * 1024;
    public const string PipeNamePrefix = "MiManager.MMHP.";
    public const string HardwareMutexPrefix = "Local\\MiManager.MMHP.";
    public const string GuiMutexPrefix = "Local\\MiManager.GUI.";
    public const string ShutdownEventPrefix = "Local\\MiManager.Shutdown.";
    public const string LegacyHardwareMutex = @"Global\XiControlMutex";
    public const string HardwareExeName = "MiHardwareService.exe";
    public const string ScheduledTaskPrefix = "MiManager_MMHP_";
    public const string InProcElevatedArg = "--inproc-elevated";
    public const string HeadlessArg = "--headless";
    public const string EphemeralArg = "--ephemeral";
    public const string PipeArg = "--pipe";
    public const int DefaultCommandTimeoutMs = 3_000;

    public static string GetPipeNameForUser(string userSid)
    {
        string safe = string.IsNullOrWhiteSpace(userSid)
            ? "default"
            : new string([.. userSid.Where(c => char.IsLetterOrDigit(c) || c is '-' or '_')]);
        return PipeNamePrefix + safe;
    }

    public static string GetCurrentUserSidString()
    {
        try
        {
            return WindowsIdentity.GetCurrent().User?.Value ?? "default";
        }
        catch
        {
            return "default";
        }
    }

    public static string GetCurrentUserPipeName() => GetPipeNameForUser(GetCurrentUserSidString());

    public static string GetScheduledTaskName(string userSid) => ScheduledTaskPrefix + userSid;

    /// <summary>
    /// Builds a strict <see cref="PipeSecurity"/> DACL granting <c>FullControl</c> only to the interactive
    /// user SID, <c>BuiltinAdministrators</c>, and <c>LocalSystem</c>.
    /// Explicitly omits <c>Everyone</c> and <c>Anonymous</c>.
    /// </summary>
    public static PipeSecurity BuildDefaultPipeSecurity(SecurityIdentifier? userSid = null)
    {
        var security = new PipeSecurity();
        var effectiveSid = userSid ?? WindowsIdentity.GetCurrent().User;
        if (effectiveSid is not null)
        {
            security.AddAccessRule(new PipeAccessRule(
                effectiveSid,
                PipeAccessRights.FullControl,
                AccessControlType.Allow));
        }

        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            PipeAccessRights.FullControl,
            AccessControlType.Allow));

        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            PipeAccessRights.FullControl,
            AccessControlType.Allow));

        return security;
    }
}

/// <summary>
/// Closed, source-gen JSON serializable message hierarchy for GUI ↔ MMHP Named Pipe communication.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "$msg")]
[JsonDerivedType(typeof(IpcHelloRequest), "hello")]
[JsonDerivedType(typeof(IpcWelcomeResponse), "welcome")]
[JsonDerivedType(typeof(IpcCommandRequest), "cmd_req")]
[JsonDerivedType(typeof(IpcCommandResponse), "cmd_res")]
[JsonDerivedType(typeof(IpcTelemetrySubscribeRequest), "tel_sub")]
[JsonDerivedType(typeof(IpcTelemetryReadRequest), "tel_read_req")]
[JsonDerivedType(typeof(IpcTelemetryReadResponse), "tel_read_res")]
[JsonDerivedType(typeof(IpcTelemetryTickPush), "tel_tick")]
[JsonDerivedType(typeof(IpcAmbientLuxSubscribeRequest), "lux_sub")]
[JsonDerivedType(typeof(IpcAmbientLuxPush), "lux_tick")]
[JsonDerivedType(typeof(IpcBatteryHealthRequest), "bat_req")]
[JsonDerivedType(typeof(IpcBatteryHealthResponse), "bat_res")]
[JsonDerivedType(typeof(IpcThermalDomainsRequest), "therm_req")]
[JsonDerivedType(typeof(IpcThermalDomainsResponse), "therm_res")]
[JsonDerivedType(typeof(IpcFirmwareVersionsRequest), "fw_req")]
[JsonDerivedType(typeof(IpcFirmwareVersionsResponse), "fw_res")]
[JsonDerivedType(typeof(IpcOemServiceRequest), "oem_req")]
[JsonDerivedType(typeof(IpcOemServiceResponse), "oem_res")]
[JsonDerivedType(typeof(IpcUiSurfaceStateNotice), "surface_state")]
[JsonDerivedType(typeof(IpcEventPush), "evt_push")]
[JsonDerivedType(typeof(IpcPingRequest), "ping")]
[JsonDerivedType(typeof(IpcPongResponse), "pong")]
[JsonDerivedType(typeof(IpcShutdownRequest), "shutdown")]
public abstract record IpcMessage;

public sealed record IpcHelloRequest(int ProtocolVersion, string ClientVersion) : IpcMessage;
public sealed record IpcWelcomeResponse(
    int ProtocolVersion,
    string ServerVersion,
    BackendSnapshot InitialSnapshot,
    TelemetrySample LatestTelemetry) : IpcMessage;

public sealed record IpcCommandRequest(long RequestId, HardwareCommand Command) : IpcMessage;
public sealed record IpcCommandResponse(long RequestId, HardwareCommandResult Result) : IpcMessage;

public sealed record IpcTelemetrySubscribeRequest(TelemetryFields Fields, int IntervalMs) : IpcMessage;
public sealed record IpcTelemetryReadRequest(long RequestId, TelemetryFields Fields) : IpcMessage;
public sealed record IpcTelemetryReadResponse(long RequestId, TelemetrySample Sample) : IpcMessage;
public sealed record IpcTelemetryTickPush(TelemetrySample Sample) : IpcMessage;

public sealed record IpcAmbientLuxSubscribeRequest(bool Enabled) : IpcMessage;
public sealed record IpcAmbientLuxPush(float Lux) : IpcMessage;

public sealed record IpcBatteryHealthRequest(long RequestId, bool ForceRefresh) : IpcMessage;
public sealed record IpcBatteryHealthResponse(long RequestId, BatteryHealthSnapshot Report) : IpcMessage;

public sealed record IpcThermalDomainsRequest(long RequestId) : IpcMessage;
public sealed record IpcThermalDomainsResponse(long RequestId, ThermalDomainSnapshot[] Domains) : IpcMessage;

public sealed record IpcFirmwareVersionsRequest(long RequestId) : IpcMessage;
public sealed record IpcFirmwareVersionsResponse(long RequestId, Dictionary<string, string> Versions) : IpcMessage;

public sealed record IpcOemServiceRequest(long RequestId, string ServiceName) : IpcMessage;
public sealed record IpcOemServiceResponse(long RequestId, OemServiceSnapshot Service) : IpcMessage;

public sealed record IpcUiSurfaceStateNotice(UiSurfaceState SurfaceState) : IpcMessage;
public sealed record IpcEventPush(BackendEvent Event) : IpcMessage;

public sealed record IpcPingRequest(long RequestId) : IpcMessage;
public sealed record IpcPongResponse(long RequestId) : IpcMessage;

public sealed record IpcShutdownRequest(string Reason) : IpcMessage;

/// <summary>
/// Length-prefixed (4-byte LE uint32, capped at <see cref="IpcConstants.MaxFrameBytes"/>) UTF-8 JSON framing codec.
/// </summary>
public static class IpcFrameCodec
{
    public static async Task WriteFrameAsync(Stream stream, IpcMessage message, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(message);

        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(message, ContractJsonContext.Default.IpcMessage);
        if (payload.Length == 0 || payload.Length > IpcConstants.MaxFrameBytes)
            throw new InvalidDataException($"IPC frame size {payload.Length} exceeds limit {IpcConstants.MaxFrameBytes}.");

        byte[] header = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(header, (uint)payload.Length);

        await stream.WriteAsync(header, ct).ConfigureAwait(false);
        await stream.WriteAsync(payload, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    public static async Task<IpcMessage?> ReadFrameAsync(Stream stream, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(stream);

        byte[] header = new byte[4];
        int headerRead = await ReadExactOrEofAsync(stream, header, ct).ConfigureAwait(false);
        if (headerRead == 0)
            return null;
        if (headerRead < 4)
            throw new EndOfStreamException("Truncated IPC frame header.");

        uint length = BinaryPrimitives.ReadUInt32LittleEndian(header);
        if (length == 0 || length > IpcConstants.MaxFrameBytes)
            throw new InvalidDataException($"Invalid IPC frame length: {length} (max {IpcConstants.MaxFrameBytes}).");

        byte[] payload = new byte[length];
        await ReadExactAsync(stream, payload, ct).ConfigureAwait(false);

        return JsonSerializer.Deserialize(payload, ContractJsonContext.Default.IpcMessage)
            ?? throw new InvalidDataException("Deserialized null IPC message.");
    }

    private static async Task<int> ReadExactOrEofAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        int offset = 0;
        while (offset < buffer.Length)
        {
            int n = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), ct).ConfigureAwait(false);
            if (n == 0)
                return offset;
            offset += n;
        }
        return offset;
    }

    private static async Task ReadExactAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        int offset = 0;
        while (offset < buffer.Length)
        {
            int n = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), ct).ConfigureAwait(false);
            if (n == 0)
                throw new EndOfStreamException($"Unexpected EOF reading IPC frame payload ({offset}/{buffer.Length}).");
            offset += n;
        }
    }
}
