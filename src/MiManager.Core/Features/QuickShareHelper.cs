using System.Diagnostics;
using Microsoft.Win32;
using MiManager.Config;
using MiManager.SystemIntegration;

namespace MiManager.Extensions;

public enum QuickShareProvider
{
    None,
    GoogleQuickShare,
    SamsungQuickShare,
}

public sealed record QuickShareProviderInfo(
    QuickShareProvider Provider,
    string DisplayName,
    string? Version,
    string LaunchTarget,
    bool IsAppUserModelId);

public sealed record QuickShareDetectionResult(
    QuickShareProviderInfo? Google,
    QuickShareProviderInfo? Samsung)
{
    public bool HasAny => Google is not null || Samsung is not null;
    public bool HasBoth => Google is not null && Samsung is not null;

    public QuickShareProviderInfo? ResolveActive(string? preferredProvider)
    {
        if (HasBoth)
        {
            return string.Equals(preferredProvider, "samsung", StringComparison.OrdinalIgnoreCase)
                ? Samsung
                : Google;
        }
        return Google ?? Samsung;
    }
}

/// <summary>
/// Auto-detects Google Quick Share / Nearby Share (registry uninstall + default directory fallback)
/// and Samsung Quick Share (AppModel package identity + LocalAppData fallback), caches results
/// for 30 seconds, and launches the selected provider non-elevated via Explorer.
/// </summary>
public static class QuickShareHelper
{
    public const string OfficialDownloadUrl = "https://www.android.com/better-together/quick-share-app/";
    private static readonly string[] SamsungPkgPrefixes =
    [
        "SAMSUNGELECTRONICSCoLtd.SamsungQuickShare",
        "SAMSUNGELECTRONICSCO.LTD.QuickShare",
    ];
    private const long CacheTtlMs = 30_000;

    private static readonly object CacheLock = new();
    private static QuickShareDetectionResult? _cached;
    private static long _cachedAtTick;

    public static QuickShareDetectionResult Detect(bool forceRefresh = false)
    {
        lock (CacheLock)
        {
            long now = Environment.TickCount64;
            if (!forceRefresh && _cached is not null && now - _cachedAtTick < CacheTtlMs)
                return _cached;
        }

        QuickShareDetectionResult result;
        try
        {
            var googleCandidates = new List<(string ExePath, string? RegVersion)>();
            CollectGoogleUninstallEntries(googleCandidates);

            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            string local = ResolveInteractiveLocalAppData();

            void AddFallbackDir(string? baseDir)
            {
                if (string.IsNullOrWhiteSpace(baseDir)) return;
                googleCandidates.Add((Path.Combine(baseDir, "Google", "NearbyShare", "nearby_share.exe"), null));
                googleCandidates.Add((Path.Combine(baseDir, "Google", "NearbyShare", "nearby_share_launcher.exe"), null));
            }
            AddFallbackDir(pf);
            AddFallbackDir(pf86);
            AddFallbackDir(local);
            googleCandidates.Add((@"C:\Program Files\Google\NearbyShare\nearby_share.exe", null));
            googleCandidates.Add((@"C:\Program Files\Google\NearbyShare\nearby_share_launcher.exe", null));

            var samsungEntries = new List<string>();
            CollectSamsungPackages(samsungEntries, local);

            result = DetectFrom(googleCandidates, samsungEntries, File.Exists, ReadFileVersionSafe);
        }
        catch (Exception ex)
        {
            Log.Ex("QuickShareHelper.Detect", ex);
            result = new QuickShareDetectionResult(null, null);
        }

        lock (CacheLock)
        {
            _cached = result;
            _cachedAtTick = Environment.TickCount64;
        }
        return result;
    }

    internal static QuickShareDetectionResult DetectFrom(
        IEnumerable<(string ExePath, string? RegVersion)> googleCandidates,
        IEnumerable<string> samsungPackageNamesOrFamilies,
        Func<string, bool>? fileExists = null,
        Func<string, string?>? readVersion = null)
    {
        Func<string, bool> exists = fileExists ?? File.Exists;
        Func<string, string?> getVer = readVersion ?? (_ => null);

        QuickShareProviderInfo? google = null;
        foreach (var (exePath, regVer) in googleCandidates)
        {
            if (string.IsNullOrWhiteSpace(exePath) || !exists(exePath))
                continue;

            string? ver = !string.IsNullOrWhiteSpace(regVer) ? regVer : getVer(exePath);
            google = new QuickShareProviderInfo(
                QuickShareProvider.GoogleQuickShare,
                "Google Quick Share",
                NormalizeVersion(ver),
                exePath,
                IsAppUserModelId: false);
            break;
        }

        QuickShareProviderInfo? samsung = ParseBestSamsungPackage(samsungPackageNamesOrFamilies);
        return new QuickShareDetectionResult(google, samsung);
    }

    private static string? MatchSamsungPrefix(string raw)
    {
        foreach (string prefix in SamsungPkgPrefixes)
        {
            if (raw.StartsWith(prefix + "_", StringComparison.OrdinalIgnoreCase))
                return prefix;
        }
        return null;
    }

    private static QuickShareProviderInfo? ParseBestSamsungPackage(IEnumerable<string> entries)
    {
        string? bestPfn = null;
        Version? bestVer = null;
        string? bestVerStr = null;

        foreach (string raw in entries)
        {
            if (string.IsNullOrWhiteSpace(raw))
                continue;
            string? matchedPrefix = MatchSamsungPrefix(raw);
            if (matchedPrefix is null)
                continue;

            int dblUnderscore = raw.IndexOf("__", StringComparison.Ordinal);
            string pfn;
            string? verStr = null;
            Version? parsedVer = null;

            if (dblUnderscore > 0 && dblUnderscore + 2 < raw.Length)
            {
                string pubId = raw[(dblUnderscore + 2)..];
                pfn = $"{matchedPrefix}_{pubId}";
                string[] parts = raw[..dblUnderscore].Split('_');
                if (parts.Length >= 2 && Version.TryParse(parts[1], out var v))
                {
                    parsedVer = v;
                    verStr = v.ToString();
                }
            }
            else
            {
                pfn = raw;
            }

            if (bestPfn is null || (parsedVer is not null && (bestVer is null || parsedVer > bestVer)))
            {
                bestPfn = pfn;
                bestVer = parsedVer;
                bestVerStr = verStr;
            }
        }

        if (bestPfn is null) return null;

        return new QuickShareProviderInfo(
            QuickShareProvider.SamsungQuickShare,
            "Samsung Quick Share",
            bestVerStr,
            $"shell:AppsFolder\\{bestPfn}!App",
            IsAppUserModelId: true);
    }

    internal static string ResolveInteractiveLocalAppData(Func<string, string>? expand = null, string? processFallback = null)
    {
        try
        {
            string expanded = (expand ?? SessionUser.Expand)("%LOCALAPPDATA%");
            if (!string.IsNullOrWhiteSpace(expanded) && !expanded.Contains('%'))
                return expanded;
        }
        catch { /* ignore */ }
        return processFallback ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    }

    private static void CollectGoogleUninstallEntries(List<(string ExePath, string? RegVersion)> list)
    {
        const string subPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

        // Query HKLM (64-bit & 32-bit) + interactive desktop user's HKCU via SessionUser.OpenUserKey
        static IEnumerable<RegistryKey?> EnumerateRoots()
        {
            RegistryKey? lm64 = null, lm32 = null, cu = null;
            try { lm64 = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64).OpenSubKey(subPath); } catch { }
            yield return lm64;
            try { lm32 = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32).OpenSubKey(subPath); } catch { }
            yield return lm32;
            try { cu = SessionUser.OpenUserKey(subPath); } catch { }
            yield return cu;
        }

        foreach (var root in EnumerateRoots())
        {
            using var uninstall = root;
            if (uninstall is null) continue;
            try
            {
                foreach (string name in uninstall.GetSubKeyNames())
                {
                    using var app = uninstall.OpenSubKey(name);
                    if (app is null) continue;

                    string? display = app.GetValue("DisplayName") as string;
                    string? publisher = app.GetValue("Publisher") as string;
                    if (string.IsNullOrWhiteSpace(display)) continue;

                    bool isQuickShareName =
                        display.Contains("Quick Share", StringComparison.OrdinalIgnoreCase) ||
                        display.Contains("Nearby Share", StringComparison.OrdinalIgnoreCase);
                    bool isGooglePub = publisher?.Contains("Google", StringComparison.OrdinalIgnoreCase) == true;
                    if (!isQuickShareName || !isGooglePub) continue;

                    string? ver = app.GetValue("DisplayVersion") as string;
                    string? loc = app.GetValue("InstallLocation") as string;
                    string? icon = app.GetValue("DisplayIcon") as string;

                    if (!string.IsNullOrWhiteSpace(loc))
                    {
                        string trimmed = loc.Trim().Trim('"');
                        list.Add((Path.Combine(trimmed, "nearby_share.exe"), ver));
                        list.Add((Path.Combine(trimmed, "nearby_share_launcher.exe"), ver));
                    }
                    if (!string.IsNullOrWhiteSpace(icon))
                    {
                        string cleanIcon = icon.Split(',')[0].Trim().Trim('"');
                        if (cleanIcon.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                            list.Add((cleanIcon, ver));
                    }
                }
            }
            catch { /* ignore restricted keys */ }
        }
    }

    private static void CollectSamsungPackages(List<string> entries, string? localAppData)
    {
        try
        {
            // Query interactive session user's AppModel repository (essential under Administrator Protection / different admin elevation)
            using var key = SessionUser.OpenUserKey(
                @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages");
            if (key is not null)
            {
                foreach (string sub in key.GetSubKeyNames())
                {
                    if (MatchSamsungPrefix(sub) is not null)
                        entries.Add(sub);
                }
            }
        }
        catch { /* ignore */ }

        try
        {
            if (!string.IsNullOrEmpty(localAppData))
            {
                string pkgRoot = Path.Combine(localAppData, "Packages");
                if (Directory.Exists(pkgRoot))
                {
                    foreach (string prefix in SamsungPkgPrefixes)
                    {
                        foreach (string dir in Directory.EnumerateDirectories(pkgRoot, prefix + "_*"))
                        {
                            string name = Path.GetFileName(dir);
                            if (!string.IsNullOrEmpty(name))
                                entries.Add(name);
                        }
                    }
                }
            }
        }
        catch { /* ignore */ }
    }

    private static string? ReadFileVersionSafe(string path)
    {
        try
        {
            var vi = FileVersionInfo.GetVersionInfo(path);
            return !string.IsNullOrWhiteSpace(vi.FileVersion) ? vi.FileVersion : vi.ProductVersion;
        }
        catch
        {
            return null;
        }
    }

    private static string? NormalizeVersion(string? raw) =>
        string.IsNullOrWhiteSpace(raw) ? null : raw.Trim().Split('+')[0];

    public static void Launch(QuickShareProviderInfo info)
    {
        try
        {
            // Grant foreground activation rights to the launched or already-running Quick Share process.
            try { AllowSetForegroundWindow(ASFW_ANY); } catch { /* best effort */ }

            // Always launch via desktop Explorer shell (medium IL) to preserve drag-and-drop when elevated
            if (info.IsAppUserModelId)
            {
                if (!ShellOpen.RunViaShell("explorer.exe", info.LaunchTarget, null))
                    Process.Start(new ProcessStartInfo("explorer.exe", info.LaunchTarget) { UseShellExecute = true });
            }
            else
            {
                string? workDir = Path.GetDirectoryName(info.LaunchTarget);
                if (!ShellOpen.RunViaShell(info.LaunchTarget, null, workDir))
                {
                    Process.Start(new ProcessStartInfo(info.LaunchTarget)
                    {
                        UseShellExecute = true,
                        WorkingDirectory = workDir ?? "",
                    });
                }
            }

            // Ensure Quick Share always comes cleanly in front of other apps (including already-running/minimized instances).
            BringQuickShareToFrontAsync();
        }
        catch (Exception ex)
        {
            Log.Ex("QuickShareHelper.Launch", ex);
        }
    }

    private const uint ASFW_ANY = 0xFFFFFFFF;
    private const int SW_SHOW = 5;
    private const int SW_RESTORE = 9;
    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_TOOLWINDOW = 0x00000080L;
    private static readonly nint HWND_TOPMOST = new(-1);
    private static readonly nint HWND_NOTOPMOST = new(-2);
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_SHOWWINDOW = 0x0040;

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    private delegate bool EnumWindowsProc(nint hwnd, nint lParam);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(uint dwProcessId);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, nint lParam);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint hwnd);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool IsIconic(nint hwnd);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool ShowWindow(nint hwnd, int nCmdShow);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint hwnd);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool BringWindowToTop(nint hwnd);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern nint SetActiveWindow(nint hwnd);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetWindowRect(nint hwnd, out RECT lpRect);

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern nint GetWindowLongPtrW(nint hwnd, int nIndex);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint hwnd, nint hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int GetWindowText(nint hwnd, System.Text.StringBuilder text, int maxCount);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hwnd, out uint processId);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    private static void BringQuickShareToFrontAsync()
    {
        _ = Task.Run(async () =>
        {
            nint target = nint.Zero;
            for (int attempt = 0; attempt < 40; attempt++)
            {
                target = FindQuickShareWindow();
                if (target != nint.Zero)
                    break;
                await Task.Delay(150).ConfigureAwait(false);
            }
            if (target == nint.Zero) return;

            // Lift immediately, then verify/re-pulse after Mi Manager's Quick Settings finishes closing.
            for (int pulse = 0; pulse < 3; pulse++)
            {
                ForceForeground(target);
                await Task.Delay(220).ConfigureAwait(false);
                if (GetForegroundWindow() == target)
                    return;
            }
        });
    }

    private static nint FindQuickShareWindow()
    {
        uint selfPid = (uint)Environment.ProcessId;
        nint bestHwnd = nint.Zero;
        long bestArea = 0;

        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd)) return true;

            long exStyle = (long)GetWindowLongPtrW(hwnd, GWL_EXSTYLE);
            if ((exStyle & WS_EX_TOOLWINDOW) != 0) return true;

            bool iconic = IsIconic(hwnd);
            long area = 1;
            if (!iconic)
            {
                if (!GetWindowRect(hwnd, out var rc)) return true;
                int w = rc.Right - rc.Left;
                int h = rc.Bottom - rc.Top;
                if (w < 200 || h < 150) return true;
                area = (long)w * h;
            }

            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == selfPid) return true;

            string pn;
            try
            {
                using var p = Process.GetProcessById((int)pid);
                pn = p.ProcessName;
            }
            catch { return true; }

            bool matchesProc =
                pn.Contains("nearby_share", StringComparison.OrdinalIgnoreCase) ||
                pn.Contains("QuickShare", StringComparison.OrdinalIgnoreCase);

            bool matchesTitle = false;
            if (!matchesProc &&
                !pn.Equals("explorer", StringComparison.OrdinalIgnoreCase) &&
                !pn.Contains("chrome", StringComparison.OrdinalIgnoreCase) &&
                !pn.Contains("msedge", StringComparison.OrdinalIgnoreCase) &&
                !pn.Contains("firefox", StringComparison.OrdinalIgnoreCase) &&
                !pn.Contains("brave", StringComparison.OrdinalIgnoreCase) &&
                !pn.Contains("opera", StringComparison.OrdinalIgnoreCase) &&
                !pn.Contains("vivaldi", StringComparison.OrdinalIgnoreCase))
            {
                var sb = new System.Text.StringBuilder(256);
                GetWindowText(hwnd, sb, sb.Capacity);
                string title = sb.ToString();
                matchesTitle =
                    title.Contains("Quick Share", StringComparison.OrdinalIgnoreCase) ||
                    title.Contains("Nearby Share", StringComparison.OrdinalIgnoreCase);
            }

            if ((matchesProc || matchesTitle) && area > bestArea)
            {
                bestArea = area;
                bestHwnd = hwnd;
            }
            return true;
        }, nint.Zero);
        return bestHwnd;
    }

    private static void ForceForeground(nint hwnd)
    {
        try
        {
            ShowWindow(hwnd, IsIconic(hwnd) ? SW_RESTORE : SW_SHOW);

            uint targetThread = GetWindowThreadProcessId(hwnd, out _);
            uint fgThread = GetWindowThreadProcessId(GetForegroundWindow(), out _);
            uint curThread = GetCurrentThreadId();

            bool attachedFg = fgThread != 0 && fgThread != curThread && AttachThreadInput(curThread, fgThread, true);
            bool attachedTarget = targetThread != 0 && targetThread != curThread && AttachThreadInput(curThread, targetThread, true);
            try
            {
                // Pulse TOPMOST -> NOTOPMOST while attached to lift cleanly above every window without leaving it pinned.
                SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
                BringWindowToTop(hwnd);
                SetForegroundWindow(hwnd);
                SetActiveWindow(hwnd);
                SetWindowPos(hwnd, HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
            }
            finally
            {
                if (attachedTarget) AttachThreadInput(curThread, targetThread, false);
                if (attachedFg) AttachThreadInput(curThread, fgThread, false);
            }
        }
        catch { /* best effort */ }
    }
}
