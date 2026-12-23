using System.Text;

namespace MiManager.Installer.Core;

public enum LogLevel
{
    Info,
    Warn,
    Error
}

public sealed record InstallerLogEntry(DateTimeOffset Timestamp, LogLevel Level, string Message)
{
    public string FormatLine()
    {
        string tag = Level switch
        {
            LogLevel.Warn => "WARN",
            LogLevel.Error => "ERR ",
            _ => "INFO"
        };
        return $"[{Timestamp.ToLocalTime():HH:mm:ss.fff}] [{tag}] {Message}";
    }
}

public interface IInstallerLogger
{
    event Action<InstallerLogEntry>? LogAdded;
    void Info(string message);
    void Warn(string message);
    void Error(string message, Exception? ex = null);
    IReadOnlyList<InstallerLogEntry> GetEntries();
    string GetFullText();
    void SaveToFile(string path);
}

public sealed class InstallerLogger : IInstallerLogger
{
    private readonly object _gate = new();
    private readonly List<InstallerLogEntry> _entries = new();

    public event Action<InstallerLogEntry>? LogAdded;

    public void Info(string message) => Write(LogLevel.Info, message);
    public void Warn(string message) => Write(LogLevel.Warn, message);

    public void Error(string message, Exception? ex = null)
    {
        string text = ex is null ? message : $"{message} ({ex.GetType().Name}: {ex.Message})";
        Write(LogLevel.Error, text);
    }

    public void AppendRaw(InstallerLogEntry entry)
    {
        lock (_gate)
        {
            _entries.Add(entry);
        }
        LogAdded?.Invoke(entry);
    }

    private void Write(LogLevel level, string message)
    {
        var entry = new InstallerLogEntry(DateTimeOffset.UtcNow, level, message);
        AppendRaw(entry);
    }

    public IReadOnlyList<InstallerLogEntry> GetEntries()
    {
        lock (_gate)
        {
            return _entries.ToArray();
        }
    }

    public string GetFullText()
    {
        lock (_gate)
        {
            var sb = new StringBuilder(_entries.Count * 96);
            foreach (var entry in _entries)
                sb.AppendLine(entry.FormatLine());
            return sb.ToString();
        }
    }

    public void SaveToFile(string path)
    {
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        File.WriteAllText(path, GetFullText(), Encoding.UTF8);
    }
}
