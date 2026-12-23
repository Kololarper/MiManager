using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace XiControl.SystemIntegration;

/// <summary>
/// Per-user Start Menu shortcut manager for Mi Manager (<c>Mi Manager.lnk</c>),
/// automatically retiring any legacy <c>XiControl.lnk</c> when enabled or repaired.
/// </summary>
public static class StartMenuShortcut
{
    public const string ShowArg = "--show";

    private const string LinkName = "Mi Manager.lnk";
    private const string LegacyLinkName = "XiControl.lnk";
    private static string LinkPath => Path.Combine(Config.SessionUser.Programs, LinkName);
    private static string LegacyLinkPath => Path.Combine(Config.SessionUser.Programs, LegacyLinkName);

    private static readonly Guid CLSID_ShellLink = new("00021401-0000-0000-C000-000000000046");
    private const int MaxPath = 1024;

    public static bool Exists() => File.Exists(LinkPath);

    public static bool Set(bool enabled)
    {
        try
        {
            if (enabled)
            {
                Write(Environment.ProcessPath!, LinkPath);
                if (File.Exists(LegacyLinkPath))
                    try { File.Delete(LegacyLinkPath); } catch { /* ignore */ }
            }
            else
            {
                File.Delete(LinkPath);
                if (File.Exists(LegacyLinkPath))
                    try { File.Delete(LegacyLinkPath); } catch { /* ignore */ }
            }
            return true;
        }
        catch (Exception ex) { Log.Ex("StartMenuShortcut.Set", ex); return false; }
    }

    public static void RepairIfBroken()
    {
        AdoptStray();
        if (Environment.ProcessPath is not { } exe) return;

        // Migrate legacy XiControl.lnk -> Mi Manager.lnk seamlessly
        if (!Exists() && File.Exists(LegacyLinkPath))
        {
            try
            {
                Write(exe, LinkPath);
                File.Delete(LegacyLinkPath);
                return;
            }
            catch (Exception ex) { Log.Ex("StartMenuShortcut.MigrateLegacy", ex); }
        }

        if (!Exists()) return;
        if (ReadLink(LinkPath)?.Target is not { Length: > 0 } target) return;

        bool alive = File.Exists(target);
        string? version = null;
        if (alive)
        {
            try { version = FileVersionInfo.GetVersionInfo(target).FileVersion; }
            catch (Exception ex) { Log.Ex("StartMenuShortcut.FileVersion", ex); return; }
        }
        if (!NeedsRepair(alive, version, System.Reflection.Assembly.GetExecutingAssembly().GetName().Version))
            return;

        Log.Write($"StartMenuShortcut: refreshing shortcut ({target} -> {exe})");
        try { Write(exe, LinkPath); }
        catch (Exception ex) { Log.Ex("StartMenuShortcut.Repair", ex); }
    }

    internal enum Stray { None, Move, Delete }

    internal static Stray StrayAction(bool strayExists, bool ownExists)
        => !strayExists ? Stray.None : ownExists ? Stray.Delete : Stray.Move;

    private static void AdoptStray()
    {
        try
        {
            if (Config.SessionUser.ProcessPrograms is not { } dir) return;
            string stray = Path.Combine(dir, LinkName);
            var action = StrayAction(File.Exists(stray), Exists());
            if (action == Stray.None) return;
            if (action == Stray.Move)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(LinkPath)!);
                File.Move(stray, LinkPath);
            }
            else File.Delete(stray);
        }
        catch (Exception ex) { Log.Ex("StartMenuShortcut.AdoptStray", ex); }
    }

    internal static bool NeedsRepair(bool targetExists, string? targetVersion, Version? current)
        => !targetExists || AutoStart.IsOutdated(targetVersion, current);

    internal static void Write(string exe, string linkPath)
    {
        var link = NewLink();
        try
        {
            link.SetPath(exe);
            link.SetArguments(ShowArg);
            link.SetWorkingDirectory(Path.GetDirectoryName(exe)!);
            Directory.CreateDirectory(Path.GetDirectoryName(linkPath)!);
            ((IPersistFile)link).Save(linkPath, true);
        }
        finally { Marshal.ReleaseComObject(link); }
    }

    internal static (string Target, string Args)? ReadLink(string linkPath)
    {
        var link = NewLink();
        try
        {
            ((IPersistFile)link).Load(linkPath, 0);
            var buf = new char[MaxPath];
            link.GetPath(buf, buf.Length, 0, 0);
            string target = Text(buf);
            link.GetArguments(buf, buf.Length);
            return (target, Text(buf));
        }
        catch (Exception ex) { Log.Ex("StartMenuShortcut.ReadLink", ex); return null; }
        finally { Marshal.ReleaseComObject(link); }

        static string Text(char[] b) => new string(b, 0, Math.Max(0, Array.IndexOf(b, '\0')));
    }

    private static IShellLinkW NewLink() =>
        (IShellLinkW)Activator.CreateInstance(Type.GetTypeFromCLSID(CLSID_ShellLink, throwOnError: true)!)!;

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] char[] pszFile, int cch,
                     nint pfd, uint fFlags);
        void f1(); void f2(); void f3(); void f4(); void f5();
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] char[] pszArgs, int cch);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void f9(); void f10(); void f11(); void f12(); void f13(); void f14(); void f15(); void f16();
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }
}
