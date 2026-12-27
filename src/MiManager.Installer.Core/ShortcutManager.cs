using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace MiManager.Installer.Core;

public interface IShortcutManager
{
    void CreateOrUpdateAppShortcuts(string installDirectory, PayloadManifest manifest, UserSessionContext user);
    void RemoveAppShortcuts(UserSessionContext user);
}

public sealed class ComShortcutManager : IShortcutManager
{
    private const string LegacyShortcutName = "XiControl.lnk";
    private const string PrimaryShortcutName = "Mi Manager.lnk";
    private static readonly Guid ClsidShellLink = new("00021401-0000-0000-C000-000000000046");

    private readonly IInstallerLogger _log;

    public ComShortcutManager(IInstallerLogger log) => _log = log;

    public void CreateOrUpdateAppShortcuts(string installDirectory, PayloadManifest manifest, UserSessionContext user)
    {
        if (string.IsNullOrWhiteSpace(user.StartMenuProgramsDir))
        {
            _log.Warn("Start Menu Programs directory was empty; skipping Start Menu shortcut creation.");
            return;
        }

        var guiComponent = manifest.Components.FirstOrDefault(c => c.Kind == ComponentKind.DesktopGui);
        string exeName = guiComponent?.RelativeExecutable ?? "MiManager.exe";
        string args = guiComponent?.LaunchArguments ?? "--show";
        string linkName = string.IsNullOrWhiteSpace(guiComponent?.StartupTargetName)
            ? PrimaryShortcutName
            : guiComponent.StartupTargetName!;

        string exePath = Path.Combine(installDirectory, exeName);
        string linkPath = Path.Combine(user.StartMenuProgramsDir, linkName);
        string legacyPath = Path.Combine(user.StartMenuProgramsDir, LegacyShortcutName);

        WriteShortcut(exePath, args, installDirectory, exePath, linkPath);
        _log.Info($"Created Start Menu shortcut '{linkPath}' -> '{exePath} {args}'.");

        if (File.Exists(legacyPath))
        {
            try
            {
                File.Delete(legacyPath);
                _log.Info($"Removed legacy shortcut '{legacyPath}'.");
            }
            catch (Exception ex)
            {
                _log.Warn($"Could not remove legacy shortcut '{legacyPath}': {ex.Message}");
            }
        }

        NotifyShellIconCache();
    }

    private static void NotifyShellIconCache()
    {
        try
        {
            const int SHCNE_ASSOCCHANGED = 0x08000000;
            const uint SHCNF_IDLIST = 0x0000;
            SHChangeNotify(SHCNE_ASSOCCHANGED, SHCNF_IDLIST, nint.Zero, nint.Zero);
        }
        catch { /* non-fatal */ }
    }

    public void RemoveAppShortcuts(UserSessionContext user)
    {
        if (string.IsNullOrWhiteSpace(user.StartMenuProgramsDir)) return;

        foreach (string name in new[] { PrimaryShortcutName, LegacyShortcutName })
        {
            string path = Path.Combine(user.StartMenuProgramsDir, name);
            if (!File.Exists(path)) continue;
            try
            {
                File.Delete(path);
                _log.Info($"Removed Start Menu shortcut '{path}'.");
            }
            catch (Exception ex)
            {
                _log.Warn($"Failed to remove shortcut '{path}': {ex.Message}");
            }
        }
    }

    private static void WriteShortcut(string targetExe, string arguments, string workingDir, string iconLocation, string linkPath)
    {
        var link = (IShellLinkW)Activator.CreateInstance(Type.GetTypeFromCLSID(ClsidShellLink, throwOnError: true)!)!;
        try
        {
            link.SetPath(targetExe);
            link.SetArguments(arguments);
            link.SetWorkingDirectory(workingDir);
            link.SetDescription("Mi Manager — Xiaomi & Redmi Laptop Control");
            link.SetIconLocation(iconLocation, 0);

            string? dir = Path.GetDirectoryName(linkPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            ((IPersistFile)link).Save(linkPath, true);
        }
        finally
        {
            Marshal.ReleaseComObject(link);
        }
    }

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int wEventId, uint uFlags, nint dwItem1, nint dwItem2);

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] char[] pszFile, int cch, nint pfd, uint fFlags);
        void GetIDList(out nint ppidl);
        void SetIDList(nint pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] char[] pszName, int cch);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] char[] pszDir, int cch);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] char[] pszArgs, int cch);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] char[] pszIconPath, int cch, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        void Resolve(nint hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }
}
