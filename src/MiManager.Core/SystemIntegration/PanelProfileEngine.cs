using System.Globalization;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using MiManager.Config;

namespace MiManager.SystemIntegration;

/// <summary>Represents a selectable hardware 3D LUT screen mode or user-imported profile.</summary>
public sealed record PanelProfileItem(
    string Id,
    string DisplayName,
    string SourceKind, // "builtin" | "local" | "xiaomi"
    string? FilePath = null);

/// <summary>Parsed 17×17×17 RGB floating-point 3D LUT (4,913 triplets = 14,739 floats in [0, 1]).</summary>
public sealed record Lut3DData(int Size, float[] RgbTriplets, string SourceName)
{
    public const int ExpectedDimension = 17;
    public const int ExpectedEntryCount = ExpectedDimension * ExpectedDimension * ExpectedDimension; // 4913
}

/// <summary>
/// Hardware Panel Profiles engine:
/// <list type="bullet">
///   <item>Reads the active internal panel's EDID ID (e.g. <c>EDO4503</c>) from <c>root\wmi:WmiMonitorID</c>.</item>
///   <item>Parses plain-text <c>.m3d</c> 17×17×17 3D LUT files (no proprietary vendor assets bundled in repo).</item>
///   <item>Generates clean built-in mathematical 3D LUT presets (Native, Eye Care, Reading, Coding, Vivid).</item>
///   <item>Applies/resets 3D LUTs directly on Intel GPUs via IGCL <c>ControlLib.dll</c> (<c>ctlPixelTransformationSetConfig</c>).</item>
///   <item>Installs/sets standard <c>.icc</c>/<c>.icm</c> color profiles via Windows Color System (<c>mscms.dll</c>).</item>
/// </list>
/// </summary>
public static class PanelProfileEngine
{
    public const string NativeId = "native";
    public const string SrgbId = "srgb";
    public const string P3Id = "p3";
    public const string EyeCareId = "eyecare";
    public const string ReadingId = "reading";
    public const string CodingId = "coding";
    public const string VividId = "vivid";
    public const string HdrId = "hdr";

    public static string UserProfilesDirectory => Path.Combine(AppPaths.DataDir, "PanelProfiles");

    public static string ReadInternalPanelId()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\wmi", "SELECT InstanceName, ManufacturerName, ProductCodeID, Active FROM WmiMonitorID WHERE Active = True");
            foreach (ManagementObject obj in searcher.Get())
            {
                using (obj)
                {
                    string mfg = DecodeAsciiBytes(obj["ManufacturerName"] as ushort[]);
                    string prod = DecodeAsciiBytes(obj["ProductCodeID"] as ushort[]);
                    string combined = (mfg + prod).Trim();
                    if (!string.IsNullOrWhiteSpace(combined))
                        return combined.ToUpperInvariant();
                }
            }
        }
        catch (Exception ex)
        {
            Log.Write($"PanelProfiles: WmiMonitorID query failed — {ex.Message}");
        }
        return "";
    }

    private static string DecodeAsciiBytes(ushort[]? raw)
    {
        if (raw is null || raw.Length == 0) return "";
        var sb = new StringBuilder(raw.Length);
        foreach (ushort u in raw)
        {
            if (u == 0) break;
            if (u < 128) sb.Append((char)u);
        }
        return sb.ToString();
    }

    /// <summary>
    /// Returns a clean, deduplicated Xiaomi-style profile list (Native, sRGB, P3, Coding, eBook, Eye Protection, Vivid, HDR).
    /// Behind the scenes, prefers panel-matched local/Xiaomi <c>.m3d</c> &amp; <c>.icc</c> files over built-in presets,
    /// without cluttering the dropdown with raw filenames.
    /// </summary>
    public static IReadOnlyList<PanelProfileItem> DiscoverProfiles(string? panelId = null)
    {
        string pid = (panelId ?? "").Trim().ToUpperInvariant();
        var m3dFiles = new List<(string Path, string Name, string Source)>();
        var iccFiles = new List<(string Path, string Name, string Source)>();

        void ScanFolder(string folder, string sourceKind)
        {
            if (!Directory.Exists(folder)) return;
            try
            {
                foreach (string file in Directory.EnumerateFiles(folder, "*.m3d", SearchOption.TopDirectoryOnly).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                    m3dFiles.Add((file, Path.GetFileNameWithoutExtension(file), sourceKind));
                foreach (string ext in new[] { "*.icc", "*.icm" })
                    foreach (string file in Directory.EnumerateFiles(folder, ext, SearchOption.TopDirectoryOnly).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                        iccFiles.Add((file, Path.GetFileNameWithoutExtension(file), sourceKind));
            }
            catch (Exception ex)
            {
                Log.Write($"PanelProfiles: failed scanning '{folder}' — {ex.Message}");
            }
        }

        // User-imported folder takes priority over Xiaomi PC Manager's install folder
        ScanFolder(UserProfilesDirectory, "local");
        foreach (string candidate in GetXiaomiIccCandidates())
            ScanFolder(candidate, "xiaomi");

        var matchedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        (string Path, string Source)? PickM3d(params Func<string, bool>[] predicates)
        {
            foreach (var pred in predicates)
            {
                var hit = m3dFiles.FirstOrDefault(f => pred(f.Name));
                if (hit.Path is not null)
                {
                    matchedPaths.Add(hit.Path);
                    return (hit.Path, hit.Source);
                }
            }
            return null;
        }

        (string Path, string Source)? PickIcc(params Func<string, bool>[] predicates)
        {
            foreach (var pred in predicates)
            {
                var hit = iccFiles.FirstOrDefault(f => pred(f.Name));
                if (hit.Path is not null)
                {
                    matchedPaths.Add(hit.Path);
                    return (hit.Path, hit.Source);
                }
            }
            return null;
        }

        bool IsOtherPanel(string name)
        {
            bool isPanelSpecific = name.StartsWith("EBOOK_", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("AMD_EBOOK_", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("Protect01_SDR_", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("Protect99_SDR_", StringComparison.OrdinalIgnoreCase);
            return isPanelSpecific && !string.IsNullOrEmpty(pid) && !name.Contains(pid, StringComparison.OrdinalIgnoreCase);
        }

        // Resolve panel-specific Xiaomi/local files behind each clean mode name
        var srgbHit = PickIcc(
            n => n.Contains("D65P3TosRGBCali", StringComparison.OrdinalIgnoreCase),
            n => n.Equals("xiaomi_sRGB_base", StringComparison.OrdinalIgnoreCase),
            n => n.Contains("sRGB_base", StringComparison.OrdinalIgnoreCase),
            n => n.Contains("sRGB", StringComparison.OrdinalIgnoreCase));

        var p3Hit = PickIcc(
            n => n.Equals("xiaomi_D65P3_base", StringComparison.OrdinalIgnoreCase),
            n => n.Contains("D65P3", StringComparison.OrdinalIgnoreCase));

        var codingHit = PickM3d(
            n => n.Equals("Coding", StringComparison.OrdinalIgnoreCase),
            n => n.Contains("Coding", StringComparison.OrdinalIgnoreCase) && !n.StartsWith("AMD_", StringComparison.OrdinalIgnoreCase));

        var ebookHit = PickM3d(
            n => !string.IsNullOrEmpty(pid) && n.Equals($"EBOOK_{pid}", StringComparison.OrdinalIgnoreCase),
            n => !string.IsNullOrEmpty(pid) && n.Contains("EBOOK", StringComparison.OrdinalIgnoreCase) && n.Contains(pid, StringComparison.OrdinalIgnoreCase));

        var eyeHit = PickM3d(
            n => !string.IsNullOrEmpty(pid) && n.Equals($"Protect01_SDR_{pid}", StringComparison.OrdinalIgnoreCase),
            n => !string.IsNullOrEmpty(pid) && n.Equals($"Protect00_SDR_{pid}", StringComparison.OrdinalIgnoreCase),
            n => n.Equals("Protect00_SDR_Intel", StringComparison.OrdinalIgnoreCase),
            n => !string.IsNullOrEmpty(pid) && n.Contains("Protect", StringComparison.OrdinalIgnoreCase) && n.Contains(pid, StringComparison.OrdinalIgnoreCase));

        var hdrHit = !string.IsNullOrEmpty(pid)
            ? PickIcc(n => n.Equals($"{pid}_HDR", StringComparison.OrdinalIgnoreCase))
            : null;

        // Also mark known generic variants matched/ignored so they never clutter the dropdown
        foreach (var f in m3dFiles)
        {
            if (f.Name.StartsWith("Protect", StringComparison.OrdinalIgnoreCase) ||
                f.Name.StartsWith("EBOOK_", StringComparison.OrdinalIgnoreCase) ||
                f.Name.StartsWith("AMD_", StringComparison.OrdinalIgnoreCase))
                matchedPaths.Add(f.Path);
        }

        var list = new List<PanelProfileItem>
        {
            new(NativeId, "Native", "builtin"),
        };

        if (srgbHit is { } srgb)
            list.Add(new(SrgbId, "sRGB", srgb.Source, srgb.Path));
        if (p3Hit is { } p3)
            list.Add(new(P3Id, "P3", p3.Source, p3.Path));

        list.Add(codingHit is { } cod
            ? new(CodingId, "Coding", cod.Source, cod.Path)
            : new(CodingId, "Coding", "builtin"));

        list.Add(ebookHit is { } eb
            ? new(ReadingId, "eBook", eb.Source, eb.Path)
            : new(ReadingId, "eBook", "builtin"));

        list.Add(eyeHit is { } eye
            ? new(EyeCareId, "Eye Protection", eye.Source, eye.Path)
            : new(EyeCareId, "Eye Protection", "builtin"));

        list.Add(new(VividId, "Vivid", "builtin"));

        if (hdrHit is { } hdr)
            list.Add(new(HdrId, "HDR", hdr.Source, hdr.Path));

        // Append any truly custom user-added .m3d files that don't match known Xiaomi patterns
        var seenCustom = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in m3dFiles)
        {
            if (matchedPaths.Contains(f.Path) || IsOtherPanel(f.Name)) continue;
            if (!seenCustom.Add(f.Name)) continue;
            list.Add(new($"file:{f.Path}", f.Name.Replace('_', ' '), f.Source, f.Path));
        }

        return list;
    }

    public static IReadOnlyList<string> DiscoverLocalIccFiles(string? panelId = null)
    {
        var results = new List<string>();
        string pid = (panelId ?? "").Trim().ToUpperInvariant();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Scan(string folder)
        {
            if (!Directory.Exists(folder)) return;
            try
            {
                foreach (string ext in new[] { "*.icc", "*.icm" })
                {
                    foreach (string file in Directory.EnumerateFiles(folder, ext, SearchOption.TopDirectoryOnly))
                    {
                        string name = Path.GetFileName(file);
                        if (!seen.Add(name)) continue;
                        if (name.EndsWith("_HDR.icc", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(pid) && !name.Contains(pid, StringComparison.OrdinalIgnoreCase))
                            continue;
                        results.Add(file);
                    }
                }
            }
            catch { /* ignore */ }
        }

        Scan(UserProfilesDirectory);
        foreach (string candidate in GetXiaomiIccCandidates())
            Scan(candidate);
        return results;
    }

    private static IEnumerable<string> GetXiaomiIccCandidates()
    {
        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        yield return Path.Combine(pf, "MI", "XiaomiPCManager", "modules", "svrc", "icc");
        yield return Path.Combine(pf, "Xiaomi", "XiaomiPCManager", "modules", "svrc", "icc");
    }

    /// <summary>Copies a user-selected <c>.m3d</c>, <c>.icc</c>, or <c>.icm</c> file into <see cref="UserProfilesDirectory"/>.</summary>
    public static string? ImportProfileFile(string sourcePath)
    {
        if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
            return null;
        string ext = Path.GetExtension(sourcePath);
        if (!ext.Equals(".m3d", StringComparison.OrdinalIgnoreCase) &&
            !ext.Equals(".icc", StringComparison.OrdinalIgnoreCase) &&
            !ext.Equals(".icm", StringComparison.OrdinalIgnoreCase))
            return null;

        Directory.CreateDirectory(UserProfilesDirectory);
        string dest = Path.Combine(UserProfilesDirectory, Path.GetFileName(sourcePath));
        File.Copy(sourcePath, dest, overwrite: true);
        Log.Write($"PanelProfiles: imported '{Path.GetFileName(dest)}'");
        return dest;
    }

    /// <summary>Parses a plain-text Xiaomi <c>.m3d</c> 17×17×17 floating-point RGB 3D LUT file.</summary>
    public static Lut3DData? ParseM3dFile(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            return ParseM3dText(File.ReadAllText(path), Path.GetFileNameWithoutExtension(path));
        }
        catch (Exception ex)
        {
            Log.Write($"PanelProfiles: failed parsing '{path}' — {ex.Message}");
            return null;
        }
    }

    public static Lut3DData? ParseM3dText(string text, string sourceName = "custom")
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var values = new List<float>(Lut3DData.ExpectedEntryCount * 3);

        using var reader = new StringReader(text);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            string trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith("XIAOMI", StringComparison.OrdinalIgnoreCase) || trimmed.StartsWith('#'))
                continue;

            string[] parts = trimmed.Split(['\t', ' ', ','], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 3) continue;

            if (float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float r) &&
                float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float g) &&
                float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float b))
            {
                values.Add(Math.Clamp(r, 0f, 1f));
                values.Add(Math.Clamp(g, 0f, 1f));
                values.Add(Math.Clamp(b, 0f, 1f));
            }
        }

        if (values.Count != Lut3DData.ExpectedEntryCount * 3)
            return null;

        return new Lut3DData(Lut3DData.ExpectedDimension, [.. values], sourceName);
    }

    /// <summary>Generates a clean mathematical 17×17×17 RGB 3D LUT for built-in presets (no proprietary assets).</summary>
    public static Lut3DData BuildPresetLut(string profileId)
    {
        const int n = Lut3DData.ExpectedDimension;
        var data = new float[n * n * n * 3];
        string id = (profileId ?? NativeId).Trim().ToLowerInvariant();
        int idx = 0;

        for (int bi = 0; bi < n; bi++)
        {
            float bIn = bi / (float)(n - 1);
            for (int gi = 0; gi < n; gi++)
            {
                float gIn = gi / (float)(n - 1);
                for (int ri = 0; ri < n; ri++)
                {
                    float rIn = ri / (float)(n - 1);
                    float r = rIn, g = gIn, b = bIn;

                    switch (id)
                    {
                        case EyeCareId:
                            // Gentle warm blue-light reduction
                            g *= 0.94f;
                            b *= 0.80f;
                            break;

                        case ReadingId:
                            // Soft warm muted paper / eBook tone
                            float luma = 0.299f * r + 0.587f * g + 0.114f * b;
                            r = Lerp(r, luma, 0.35f) * 1.00f;
                            g = Lerp(g, luma, 0.35f) * 0.91f;
                            b = Lerp(b, luma, 0.35f) * 0.72f;
                            break;

                        case CodingId:
                            // Mild crisp contrast curve with cool-neutral white point
                            r = SmoothContrast(r, 1.06f);
                            g = SmoothContrast(g, 1.06f);
                            b = SmoothContrast(b, 1.06f);
                            break;

                        case VividId:
                            // Subtle saturation boost
                            float lum = 0.299f * r + 0.587f * g + 0.114f * b;
                            r = Lerp(lum, r, 1.18f);
                            g = Lerp(lum, g, 1.18f);
                            b = Lerp(lum, b, 1.18f);
                            break;
                    }

                    data[idx++] = Math.Clamp(r, 0f, 1f);
                    data[idx++] = Math.Clamp(g, 0f, 1f);
                    data[idx++] = Math.Clamp(b, 0f, 1f);
                }
            }
        }

        return new Lut3DData(n, data, id);
    }

    private static float Lerp(float a, float b, float t) => a + (b - a) * t;
    private static float SmoothContrast(float v, float k) => Math.Clamp((v - 0.5f) * k + 0.5f, 0f, 1f);

    /// <summary>Checks whether Intel IGCL <c>ControlLib.dll</c> exposes at least one display output.</summary>
    public static bool IsIgclAvailable()
    {
        IntPtr api = IntPtr.Zero;
        try
        {
            if (!InitIgcl(out api)) return false;
            var outputs = EnumerateOutputs(api);
            return outputs.Count > 0;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return false;
        }
        finally
        {
            if (api != IntPtr.Zero)
                try { ctlClose(api); } catch { /* ignore */ }
        }
    }

    /// <summary>
    /// Applies a clean mode ID (<c>"native"</c>, <c>"srgb"</c>, <c>"p3"</c>, <c>"coding"</c>, <c>"reading"</c>,
    /// <c>"eyecare"</c>, <c>"vivid"</c>, <c>"hdr"</c>) or custom <c>"file:&lt;path.m3d&gt;"</c>.
    /// Automatically prefers panel-matched local/Xiaomi <c>.m3d</c> / <c>.icc</c> files behind the scenes.
    /// </summary>
    public static bool ApplyProfile(string profileId)
    {
        string id = string.IsNullOrWhiteSpace(profileId) ? NativeId : profileId.Trim();
        if (string.Equals(id, NativeId, StringComparison.OrdinalIgnoreCase))
            return ApplyLut(BuildPresetLut(NativeId), disableCustom: true);

        if (id.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            string filePath = id[5..];
            var customLut = ParseM3dFile(filePath);
            if (customLut is null)
            {
                Log.Write($"PanelProfiles: could not load .m3d file '{filePath}'");
                return false;
            }
            return ApplyLut(customLut, disableCustom: false);
        }

        string panelId = ReadInternalPanelId();
        var item = DiscoverProfiles(panelId).FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));
        if (item?.FilePath is { Length: > 0 } resolvedPath && File.Exists(resolvedPath))
        {
            if (resolvedPath.EndsWith(".icc", StringComparison.OrdinalIgnoreCase) ||
                resolvedPath.EndsWith(".icm", StringComparison.OrdinalIgnoreCase))
            {
                // Restore default 3D LUT first so a previous LUT mode doesn't stay stacked on top of sRGB/P3/HDR.
                _ = ApplyLut(BuildPresetLut(NativeId), disableCustom: true);
                return InstallAndApplyColorProfile(resolvedPath);
            }

            if (ParseM3dFile(resolvedPath) is { } localLut)
                return ApplyLut(localLut, disableCustom: false);
        }

        return ApplyLut(BuildPresetLut(id), disableCustom: false);
    }

    /// <summary>Installs, associates, and sets a Windows <c>.icc</c> / <c>.icm</c> color profile as default on the internal display via <c>mscms.dll</c>.</summary>
    public static bool InstallAndApplyColorProfile(string profilePath)
    {
        if (string.IsNullOrWhiteSpace(profilePath) || !File.Exists(profilePath))
            return false;
        try
        {
            string fileName = Path.GetFileName(profilePath);
            if (!InstallColorProfileW(null, profilePath))
            {
                int err = Marshal.GetLastWin32Error();
                // 183 = ERROR_ALREADY_EXISTS (safe to continue and associate/set default)
                if (err != 183)
                    Log.Write($"PanelProfiles: InstallColorProfileW failed for '{fileName}' (err={err})");
            }

            string? deviceKey = GetActiveInternalMonitorDeviceKey();
            if (string.IsNullOrWhiteSpace(deviceKey))
            {
                Log.Write($"PanelProfiles: installed '{fileName}' but could not resolve internal monitor device key");
                return false;
            }

            const uint WCS_PROFILE_MANAGEMENT_SCOPE_CURRENT_USER = 1;
            const uint CPT_ICC = 0;
            const uint CPST_RGB_WORKING_SPACE = 0;
            bool assoc = WcsAssociateColorProfileWithDevice(WCS_PROFILE_MANAGEMENT_SCOPE_CURRENT_USER, fileName, deviceKey);
            bool setDef = WcsSetDefaultColorProfile(WCS_PROFILE_MANAGEMENT_SCOPE_CURRENT_USER, deviceKey, CPT_ICC, CPST_RGB_WORKING_SPACE, 0, fileName);
            Log.Write($"PanelProfiles: ICC '{fileName}' -> device='{deviceKey}' assoc={assoc} setDefault={setDef}");
            return assoc || setDef;
        }
        catch (Exception ex)
        {
            Log.Write($"PanelProfiles: ICC apply error — {ex.Message}");
            return false;
        }
    }

    private static string? GetActiveInternalMonitorDeviceKey()
    {
        try
        {
            var disp = new DISPLAY_DEVICEW { cb = Marshal.SizeOf<DISPLAY_DEVICEW>() };
            for (uint i = 0; EnumDisplayDevicesW(null, i, ref disp, 0); i++)
            {
                if ((disp.StateFlags & 0x00000001) == 0) continue; // DISPLAY_DEVICE_ATTACHED_TO_DESKTOP
                var mon = new DISPLAY_DEVICEW { cb = Marshal.SizeOf<DISPLAY_DEVICEW>() };
                if (EnumDisplayDevicesW(disp.DeviceName, 0, ref mon, 0x00000001 /* EDD_GET_DEVICE_INTERFACE_NAME */) &&
                    !string.IsNullOrWhiteSpace(mon.DeviceID))
                {
                    return mon.DeviceID;
                }
                if (EnumDisplayDevicesW(disp.DeviceName, 0, ref mon, 0) &&
                    !string.IsNullOrWhiteSpace(mon.DeviceKey))
                {
                    return mon.DeviceKey;
                }
            }
        }
        catch (Exception ex)
        {
            Log.Write($"PanelProfiles: EnumDisplayDevicesW failed — {ex.Message}");
        }
        return null;
    }

    private static bool ApplyLut(Lut3DData lut, bool disableCustom)
    {
        IntPtr api = IntPtr.Zero;
        IntPtr lutMem = IntPtr.Zero;
        IntPtr blockMem = IntPtr.Zero;
        try
        {
            if (!InitIgcl(out api))
            {
                Log.Write("PanelProfiles: Intel IGCL unavailable — cannot apply 3D LUT");
                return false;
            }

            var outputs = EnumerateOutputs(api);
            if (outputs.Count == 0)
            {
                Log.Write("PanelProfiles: IGCL returned no display outputs");
                return false;
            }

            // Locate the first output that exposes a CTL_PIXTX_BLOCK_TYPE_3D_LUT (type=2) block
            IntPtr targetOut = IntPtr.Zero;
            uint lutBlockId = 0;
            uint hwSamples = 0;
            foreach (IntPtr output in outputs)
            {
                if (TryFind3DLutBlock(output, out lutBlockId, out hwSamples))
                {
                    targetOut = output;
                    break;
                }
            }

            if (targetOut == IntPtr.Zero)
            {
                Log.Write("PanelProfiles: no IGCL display output reports a 3D LUT block");
                return false;
            }

            if (disableCustom)
            {
                var reset = new CtlPixTxPipeSetConfig
                {
                    Size = (uint)Marshal.SizeOf<CtlPixTxPipeSetConfig>(),
                    Version = 0,
                    OperationType = 1, // CTL_PIXTX_CONFIG_OPERTAION_TYPE_RESTORE_DEFAULT
                    Flags = 0,
                    NumBlocks = 0,
                    pBlockConfigs = IntPtr.Zero,
                };
                int rcReset = ctlPixelTransformationSetConfig(targetOut, ref reset);
                if (rcReset == 0)
                {
                    Log.Write("PanelProfiles: restored default display pipeline (Native)");
                    return true;
                }
                Log.Write($"PanelProfiles: restore default failed (0x{rcReset:X8})");
                return false;
            }

            // Convert float RGB triplets to IGCL's ctl_pixtx_3dlut_sample_t (double R, double G, double B)
            var samples = new double[lut.RgbTriplets.Length];
            for (int i = 0; i < lut.RgbTriplets.Length; i++)
                samples[i] = lut.RgbTriplets[i];

            lutMem = Marshal.AllocHGlobal(samples.Length * sizeof(double));
            Marshal.Copy(samples, 0, lutMem, samples.Length);

            int bsz = Marshal.SizeOf<CtlPixTxBlockConfig>();
            var block = new CtlPixTxBlockConfig
            {
                Size = (uint)bsz,
                Version = 0,
                BlockId = lutBlockId,
                BlockType = 2, // CTL_PIXTX_BLOCK_TYPE_3D_LUT
                Config = new CtlPixTxConfig
                {
                    ThreeDLut = new CtlPixTx3DLutConfig
                    {
                        Size = (uint)Marshal.SizeOf<CtlPixTx3DLutConfig>(),
                        Version = 0,
                        NumSamplesPerChannel = hwSamples > 0 ? hwSamples : (uint)lut.Size,
                        pSampleValues = lutMem,
                    },
                },
            };

            blockMem = Marshal.AllocHGlobal(bsz);
            Marshal.StructureToPtr(block, blockMem, false);

            var set = new CtlPixTxPipeSetConfig
            {
                Size = (uint)Marshal.SizeOf<CtlPixTxPipeSetConfig>(),
                Version = 0,
                OperationType = 2, // CTL_PIXTX_CONFIG_OPERTAION_TYPE_SET_CUSTOM
                Flags = 1,         // CTL_PIXTX_PIPE_SET_CONFIG_FLAG_PERSIST_ACROSS_POWER_EVENTS
                NumBlocks = 1,
                pBlockConfigs = blockMem,
            };

            int rc = ctlPixelTransformationSetConfig(targetOut, ref set);
            if (rc == 0)
            {
                Log.Write($"PanelProfiles: applied 3D LUT '{lut.SourceName}' (blockId={lutBlockId}, samples={block.Config.ThreeDLut.NumSamplesPerChannel})");
                return true;
            }
            Log.Write($"PanelProfiles: ctlPixelTransformationSetConfig failed (0x{rc:X8}) for '{lut.SourceName}'");
            return false;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            Log.Write($"PanelProfiles: IGCL 3D LUT unavailable — {ex.GetType().Name}");
            return false;
        }
        finally
        {
            if (blockMem != IntPtr.Zero) Marshal.FreeHGlobal(blockMem);
            if (lutMem != IntPtr.Zero) Marshal.FreeHGlobal(lutMem);
            if (api != IntPtr.Zero)
                try { ctlClose(api); } catch { /* ignore */ }
        }
    }

    private static bool TryFind3DLutBlock(IntPtr output, out uint blockId, out uint numSamples)
    {
        blockId = 0;
        numSamples = 0;
        var get = new CtlPixTxPipeGetConfig
        {
            Size = (uint)Marshal.SizeOf<CtlPixTxPipeGetConfig>(),
            Version = 0,
            QueryType = 0, // CTL_PIXTX_CONFIG_QUERY_TYPE_CAPABILITY
            InputPixelFormat = new CtlPixTxPixelFormat
            {
                Size = (uint)Marshal.SizeOf<CtlPixTxPixelFormat>(),
                ColorPrimaries = new CtlPixTxColorPrimaries { Size = (uint)Marshal.SizeOf<CtlPixTxColorPrimaries>() },
            },
            OutputPixelFormat = new CtlPixTxPixelFormat
            {
                Size = (uint)Marshal.SizeOf<CtlPixTxPixelFormat>(),
                ColorPrimaries = new CtlPixTxColorPrimaries { Size = (uint)Marshal.SizeOf<CtlPixTxColorPrimaries>() },
            },
        };

        if (ctlPixelTransformationGetConfig(output, ref get) != 0 || get.NumBlocks == 0)
            return false;

        int bsz = Marshal.SizeOf<CtlPixTxBlockConfig>();
        IntPtr mem = Marshal.AllocHGlobal(bsz * (int)get.NumBlocks);
        try
        {
            for (int i = 0; i < (int)get.NumBlocks; i++)
            {
                var empty = new CtlPixTxBlockConfig { Size = (uint)bsz };
                Marshal.StructureToPtr(empty, IntPtr.Add(mem, i * bsz), false);
            }
            get.pBlockConfigs = mem;
            if (ctlPixelTransformationGetConfig(output, ref get) != 0)
                return false;

            for (int i = 0; i < (int)get.NumBlocks; i++)
            {
                var bc = Marshal.PtrToStructure<CtlPixTxBlockConfig>(IntPtr.Add(mem, i * bsz));
                if (bc.BlockType == 2) // CTL_PIXTX_BLOCK_TYPE_3D_LUT
                {
                    blockId = bc.BlockId;
                    numSamples = bc.Config.ThreeDLut.NumSamplesPerChannel;
                    return true;
                }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(mem);
        }
        return false;
    }

    // Exact Intel IGCL (igcl_api.h) pixel transformation structures
    [StructLayout(LayoutKind.Sequential)]
    private struct CtlPixTxColorPrimaries
    {
        public uint Size;
        public byte Version;
        public double xR, yR, xG, yG, xB, yB, xW, yW;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CtlPixTxPixelFormat
    {
        public uint Size;
        public byte Version;
        public uint BitsPerColor;
        [MarshalAs(UnmanagedType.I1)] public bool IsFloat;
        public int EncodingType;
        public int ColorSpace;
        public int ColorModel;
        public CtlPixTxColorPrimaries ColorPrimaries;
        public double MaxBrightness;
        public double MinBrightness;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CtlPixTx1DLutConfig
    {
        public uint Size;
        public byte Version;
        public int SamplingType;
        public uint NumSamplesPerChannel;
        public uint NumChannels;
        public IntPtr pSampleValues;
        public IntPtr pSamplePositions;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CtlPixTx3DLutConfig
    {
        public uint Size;
        public byte Version;
        public uint NumSamplesPerChannel;
        public IntPtr pSampleValues;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CtlPixTxMatrixConfig
    {
        public uint Size;
        public byte Version;
        public double Pre0, Pre1, Pre2;
        public double Post0, Post1, Post2;
        public double M00, M01, M02, M10, M11, M12, M20, M21, M22;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct CtlPixTxConfig
    {
        [FieldOffset(0)] public CtlPixTx1DLutConfig OneDLut;
        [FieldOffset(0)] public CtlPixTx3DLutConfig ThreeDLut;
        [FieldOffset(0)] public CtlPixTxMatrixConfig Matrix;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CtlPixTxBlockConfig
    {
        public uint Size;
        public byte Version;
        public uint BlockId;
        public int BlockType;
        public CtlPixTxConfig Config;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CtlPixTxPipeGetConfig
    {
        public uint Size;
        public byte Version;
        public int QueryType;
        public CtlPixTxPixelFormat InputPixelFormat;
        public CtlPixTxPixelFormat OutputPixelFormat;
        public uint NumBlocks;
        public IntPtr pBlockConfigs;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CtlPixTxPipeSetConfig
    {
        public uint Size;
        public byte Version;
        public int OperationType;
        public uint Flags;
        public uint NumBlocks;
        public IntPtr pBlockConfigs;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAY_DEVICEW
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public uint StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }

    private const int InitArgsSize = 36;
    private const int AppVersion = 1 << 16;

    private static bool InitIgcl(out IntPtr api)
    {
        api = IntPtr.Zero;
        var args = new byte[InitArgsSize];
        BitConverter.TryWriteBytes(args.AsSpan(0, 4), InitArgsSize);
        BitConverter.TryWriteBytes(args.AsSpan(8, 4), AppVersion);
        return ctlInit(args, out api) == 0 && api != IntPtr.Zero;
    }

    private static List<IntPtr> EnumerateOutputs(IntPtr api)
    {
        var list = new List<IntPtr>();
        uint devCount = 0;
        if (ctlEnumerateDevices(api, ref devCount, null) != 0 || devCount == 0)
            return list;
        var devs = new IntPtr[devCount];
        if (ctlEnumerateDevices(api, ref devCount, devs) != 0)
            return list;

        foreach (IntPtr dev in devs)
        {
            uint outCount = 0;
            if (ctlEnumerateDisplayOutputs(dev, ref outCount, null) != 0 || outCount == 0)
                continue;
            var outs = new IntPtr[outCount];
            if (ctlEnumerateDisplayOutputs(dev, ref outCount, outs) == 0)
                list.AddRange(outs);
        }
        return list;
    }

    [DllImport("ControlLib.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int ctlInit([In, Out] byte[] initArgs, out IntPtr apiHandle);

    [DllImport("ControlLib.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int ctlClose(IntPtr apiHandle);

    [DllImport("ControlLib.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int ctlEnumerateDevices(IntPtr apiHandle, ref uint count, [Out] IntPtr[]? devices);

    [DllImport("ControlLib.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int ctlEnumerateDisplayOutputs(IntPtr deviceHandle, ref uint count, [Out] IntPtr[]? outputs);

    [DllImport("ControlLib.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int ctlPixelTransformationGetConfig(IntPtr displayOutput, ref CtlPixTxPipeGetConfig getConfigArgs);

    [DllImport("ControlLib.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int ctlPixelTransformationSetConfig(IntPtr displayOutput, ref CtlPixTxPipeSetConfig setConfigArgs);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevicesW(string? lpDevice, uint iDevNum, ref DISPLAY_DEVICEW lpDisplayDevice, uint dwFlags);

    [DllImport("mscms.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool InstallColorProfileW(string? pMachineName, string pProfileName);

    [DllImport("mscms.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool WcsAssociateColorProfileWithDevice(uint scope, string pProfileName, string pDeviceName);

    [DllImport("mscms.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool WcsSetDefaultColorProfile(uint scope, string pDeviceName, uint cptColorProfileType, uint cpstColorProfileSubType, uint dwProfileID, string pProfileName);
}
