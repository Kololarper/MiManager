namespace XiControl.Config;

/// <summary>
/// Mi Manager application data directory resolver with automatic one-time migration from legacy
/// <c>%APPDATA%\XiControl</c> into <c>%APPDATA%\Mi Manager</c> (preserving portable mode alongside the exe).
/// </summary>
public static class AppPaths
{
    public static readonly string[] MarkerNames = [".portable", "portable.txt"];

    private static readonly Lazy<Resolution> Resolved = new(ResolveCurrent,
        LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>Active data directory (<c>config.json</c>, <c>extensions.json</c>, <c>log.txt</c>).</summary>
    public static string DataDir => Resolved.Value.Dir;

    /// <summary>Running in portable mode beside the executable.</summary>
    public static bool Portable => Resolved.Value.Portable;

    /// <summary>Optional fallback reason when portable marker existed but folder was read-only.</summary>
    public static string? FallbackReason => Resolved.Value.FallbackReason;

    public static string? ExeDir =>
        Environment.ProcessPath is { } p ? Path.GetDirectoryName(p) : null;

    /// <summary>Standard Mi Manager per-user roaming data folder.</summary>
    public static string AppDataDir => Path.Combine(SessionUser.Current.AppData, "Mi Manager");

    /// <summary>Legacy XiControl roaming data folder used prior to 0.2.0 rebranding.</summary>
    public static string LegacyAppDataDir => Path.Combine(SessionUser.Current.AppData, "XiControl");

    public readonly record struct Resolution(string Dir, bool Portable, string? FallbackReason);

    public static Resolution Resolve(string? exeDir, string appDataDir,
        Func<string, bool> fileExists, Func<string, bool> canWrite)
    {
        if (string.IsNullOrEmpty(exeDir)) return new(appDataDir, false, null);

        bool hasConfig = fileExists(Path.Combine(exeDir, "config.json"));
        bool hasMarker = MarkerNames.Any(m => fileExists(Path.Combine(exeDir, m)));
        if (!hasConfig && !hasMarker) return new(appDataDir, false, null);

        if (!canWrite(exeDir))
            return new(appDataDir, false,
                $"Program directory is read-only ({exeDir}) — keeping settings in {appDataDir}");

        return new(exeDir, true, null);
    }

    private static Resolution ResolveCurrent()
    {
        try
        {
            var r = Resolve(ExeDir, AppDataDir, File.Exists, CanWrite);
            if (r.Portable)
            {
                SeedConfig(AppDataDir, r.Dir);
                if (!File.Exists(Path.Combine(r.Dir, "config.json")))
                    SeedConfig(LegacyAppDataDir, r.Dir);
            }
            else
            {
                MigrateLegacyData(LegacyAppDataDir, AppDataDir);
            }
            return r;
        }
        catch (Exception ex)
        {
            return new(AppDataDir, false, $"Failed to resolve data directory: {ex.Message}");
        }
    }

    internal static void MigrateLegacyData(string legacyDir, string targetDir)
    {
        try
        {
            if (!Directory.Exists(legacyDir)) return;
            Directory.CreateDirectory(targetDir);
            foreach (string name in new[] { "config.json", "extensions.json", "log.txt" })
            {
                string src = Path.Combine(legacyDir, name);
                string dst = Path.Combine(targetDir, name);
                if (File.Exists(src) && !File.Exists(dst))
                    File.Copy(src, dst);
            }
        }
        catch { /* non-fatal: fall back cleanly */ }
    }

    internal static bool CanWrite(string dir)
    {
        try
        {
            string probe = Path.Combine(dir, $".write-probe-{Environment.ProcessId}");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return true;
        }
        catch { return false; }
    }

    internal static void SeedConfig(string sourceDir, string portableDir)
    {
        try
        {
            string target = Path.Combine(portableDir, "config.json");
            string source = Path.Combine(sourceDir, "config.json");
            if (!File.Exists(target) && File.Exists(source)) File.Copy(source, target);
        }
        catch { /* ignore */ }
    }
}
