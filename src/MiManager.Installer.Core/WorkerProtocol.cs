using System.Text.Json.Serialization;

namespace MiManager.Installer.Core;

public sealed class WorkerRequest
{
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public InstallerOperation Operation { get; set; }
    public string? TargetDirectory { get; set; }
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public AlreadyInstalledMode AlreadyInstalledMode { get; set; } = AlreadyInstalledMode.InPlaceUpdate;
    public bool CleanUserConfig { get; set; }
    public bool RemoveUserConfiguration { get; set; }
    public bool DeferSelfDeletion { get; set; }
    public string? SetupExecutablePath { get; set; }
    public UserSessionContext User { get; set; } = new();
}

public sealed class WorkerMessage
{
    public string Kind { get; set; } = ""; // "log" | "progress" | "result" | "cancel"
    public DateTimeOffset? Timestamp { get; set; }
    public string? Level { get; set; }
    public string? Stage { get; set; }
    public string? Message { get; set; }
    public int? Percent { get; set; }
    public InstallerResult? Result { get; set; }
}
