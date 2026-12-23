using System.Diagnostics;
using XiControl.SystemIntegration;

namespace XiControl.Services;

/// <summary>
/// GUI-local unprivileged desktop shell launcher wrapping <see cref="ShellOpen"/> and <see cref="KeyActions"/>.
/// Allows <c>XiControl.WinUI</c> to open URLs, folders, text files, and user commands without importing
/// <c>XiControl.SystemIntegration</c> directly.
/// </summary>
public static class DesktopLaunchService
{
    public static void OpenUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        ShellOpen.OpenUrl(url);
    }

    public static void OpenFolder(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            Directory.CreateDirectory(path);
            if (ShellOpen.RunViaShell("explorer.exe", path, null))
                return;
            Process.Start(new ProcessStartInfo("explorer.exe", path) { UseShellExecute = true });
        }
        catch (Exception ex) { Log.Ex("DesktopLaunchService.OpenFolder", ex); }
    }

    public static void OpenTextFile(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return;
        try
        {
            string? dir = Path.GetDirectoryName(filePath);
            if (ShellOpen.RunViaShell("notepad.exe", $"\"{filePath}\"", dir))
                return;
            Process.Start(new ProcessStartInfo(filePath) { UseShellExecute = true });
        }
        catch (Exception ex) { Log.Ex("DesktopLaunchService.OpenTextFile", ex); }
    }

    public static void LaunchExecutable(string exePath, string? args = null)
    {
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath)) return;
        try
        {
            string? dir = Path.GetDirectoryName(exePath);
            Process.Start(new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = args ?? "",
                WorkingDirectory = string.IsNullOrWhiteSpace(dir) ? "" : dir,
                UseShellExecute = true,
            });
        }
        catch (Exception ex) { Log.Ex("DesktopLaunchService.LaunchExecutable", ex); }
    }

    public static void LaunchCustomCommand(string? command)
    {
        if (string.IsNullOrWhiteSpace(command)) return;
        KeyActions.LaunchCommand(command);
    }
}
