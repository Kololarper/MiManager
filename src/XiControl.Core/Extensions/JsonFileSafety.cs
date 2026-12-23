using System.Text;

namespace XiControl.Extensions;

/// <summary>
/// Crash-safe atomic JSON file writer (<c>.tmp</c> + <see cref="File.Move(string,string,bool)"/>)
/// and non-destructive corrupt-file quarantine helper (<c>.corrupt.&lt;timestamp&gt;.json</c>).
/// </summary>
public static class JsonFileSafety
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static void AtomicWriteText(string path, string content)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        string tmp = $"{path}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize: 4096, FileOptions.WriteThrough))
            using (var writer = new StreamWriter(fs, Utf8NoBom))
            {
                writer.Write(content);
                writer.Flush();
                fs.Flush(flushToDisk: true);
            }
            File.Move(tmp, path, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* best effort */ }
            throw;
        }
    }

    /// <summary>
    /// Moves a malformed non-whitespace configuration file aside to
    /// <c>&lt;name&gt;.corrupt.&lt;yyyyMMdd-HHmmssfff&gt;&lt;ext&gt;</c> before defaults are restored,
    /// preserving user diagnostic and recovery evidence instead of silently overwriting it.
    /// </summary>
    public static string? QuarantineCorruptFile(string path, string componentName)
    {
        try
        {
            if (!File.Exists(path)) return null;

            string raw;
            try
            {
                raw = File.ReadAllText(path);
            }
            catch (IOException ex)
            {
                Log.Ex($"{componentName}.QuarantineCorruptFile.Read", ex);
                return null;
            }
            catch (UnauthorizedAccessException ex)
            {
                Log.Ex($"{componentName}.QuarantineCorruptFile.Read", ex);
                return null;
            }

            if (string.IsNullOrWhiteSpace(raw))
                return null;

            string dir = Path.GetDirectoryName(path) ?? ".";
            string stem = Path.GetFileNameWithoutExtension(path);
            string ext = Path.GetExtension(path);
            string stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff");
            string quarantinePath = Path.Combine(dir, $"{stem}.corrupt.{stamp}{ext}");

            int suffix = 1;
            while (File.Exists(quarantinePath))
            {
                quarantinePath = Path.Combine(dir, $"{stem}.corrupt.{stamp}-{suffix}{ext}");
                suffix++;
            }

            File.Move(path, quarantinePath);
            Log.Write($"{componentName}: quarantined corrupt JSON '{path}' -> '{quarantinePath}'");
            return quarantinePath;
        }
        catch (Exception ex)
        {
            Log.Ex($"{componentName}.QuarantineCorruptFile", ex);
            return null;
        }
    }
}
