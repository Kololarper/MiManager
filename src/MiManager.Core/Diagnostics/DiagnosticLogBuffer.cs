using System.Text;

namespace MiManager.Diagnostics;

/// <summary>Structured entry recorded by Debug Mode for live diagnostics and report export.</summary>
public sealed record DiagnosticLogEntry(
    DateTimeOffset TimestampUtc,
    string Component,
    string Operation,
    string Result,
    string? Error = null)
{
    public string FormatLine()
    {
        string ts = TimestampUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss.fff");
        string err = string.IsNullOrWhiteSpace(Error) ? "" : $" | Error: {Error}";
        return $"[{ts}] [{Component}] {Operation} => {Result}{err}";
    }
}

/// <summary>
/// Thread-safe bounded ring buffer holding live Debug Mode diagnostic entries.
/// </summary>
public sealed class DiagnosticLogBuffer
{
    public const int DefaultCapacity = 250;

    private readonly int _capacity;
    private readonly object _gate = new();
    private readonly Queue<DiagnosticLogEntry> _entries;

    public static DiagnosticLogBuffer Shared { get; } = new();

    /// <summary>When enabled (backed by <c>ForkConfig.DebugModeEnabled</c>), verbose IPC/command/log traces are captured.</summary>
    public bool VerboseEnabled { get; set; }

    public event Action<DiagnosticLogEntry>? EntryAdded;

    public DiagnosticLogBuffer(int capacity = DefaultCapacity)
    {
        _capacity = Math.Max(16, capacity);
        _entries = new Queue<DiagnosticLogEntry>(_capacity);
    }

    public int Count
    {
        get { lock (_gate) return _entries.Count; }
    }

    public DiagnosticLogEntry Record(string component, string operation, string result, string? error = null)
    {
        var entry = new DiagnosticLogEntry(
            DateTimeOffset.UtcNow,
            string.IsNullOrWhiteSpace(component) ? "General" : component,
            string.IsNullOrWhiteSpace(operation) ? "Operation" : operation,
            string.IsNullOrWhiteSpace(result) ? "Info" : result,
            error);

        lock (_gate)
        {
            while (_entries.Count >= _capacity)
                _entries.Dequeue();
            _entries.Enqueue(entry);
        }

        try { EntryAdded?.Invoke(entry); } catch { /* never let UI subscribers break logging */ }
        return entry;
    }

    public IReadOnlyList<DiagnosticLogEntry> SnapshotNewestFirst()
    {
        lock (_gate)
            return [.. _entries.Reverse()];
    }

    public void Clear()
    {
        lock (_gate)
            _entries.Clear();
    }

    public string ExportReport(string headerInfo)
    {
        DiagnosticLogEntry[] snapshot;
        lock (_gate)
            snapshot = [.. _entries];

        var sb = new StringBuilder(4096);
        sb.AppendLine("=== Mi Manager Diagnostic Report ===");
        sb.AppendLine($"Generated: {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}");
        sb.AppendLine();
        if (!string.IsNullOrWhiteSpace(headerInfo))
        {
            sb.AppendLine(headerInfo.TrimEnd());
            sb.AppendLine();
        }

        sb.AppendLine($"=== Diagnostic Log ({snapshot.Length} entries) ===");
        foreach (var e in snapshot)
            sb.AppendLine(e.FormatLine());
        return sb.ToString();
    }
}
