using System.Globalization;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using XiControl.Config;

namespace XiControl.SystemIntegration;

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
    public const string EyeCareId = "eyecare";
    public const string ReadingId = "reading";
    public const string CodingId = "coding";
    public const string VividId = "vivid";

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
    /// Discovers built-in mathematical presets plus any user-imported <c>.m3d</c> files in
    /// <see cref="UserProfilesDirectory"/> (and optionally Xiaomi PC Manager's local <c>modules\svrc\icc</c> folder).
    /// </summary>
    public static IReadOnlyList<PanelProfileItem> DiscoverProfiles(string? panelId = null)
    {
        var list = new List<PanelProfileItem>
        {
            new(NativeId, "Native (Default)", "builtin"),
            new(EyeCareId, "Eye Care", "builtin"),
            new(ReadingId, "Reading (eBook)", "builtin"),
            new(CodingId, "Coding", "builtin"),
            new(VividId, "Vivid", "builtin"),
        };

        string pid = (panelId ?? "").Trim().ToUpperInvariant();
        var seenFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void ScanFolder(string folder, string sourceKind)
        {
            if (!Directory.Exists(folder)) return;
            try
            {
                foreach (string file in Directory.EnumerateFiles(folder, "*.m3d", SearchOption.TopDirectoryOnly).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                {
                    string name = Path.GetFileNameWithoutExtension(file);
                    if (!seenFiles.Add(name)) continue;

                    // Filter out other panels' specific profiles whenever we know our EDID panel ID.
                    bool isPanelSpecific = name.StartsWith("EBOOK_", StringComparison.OrdinalIgnoreCase)
                        || name.StartsWith("AMD_EBOOK_", StringComparison.OrdinalIgnoreCase)
                        || name.StartsWith("Protect01_SDR_", StringComparison.OrdinalIgnoreCase)
                        || name.StartsWith("Protect99_SDR_", StringComparison.OrdinalIgnoreCase);
                    if (isPanelSpecific && !string.IsNullOrEmpty(pid) && !name.Contains(pid, StringComparison.OrdinalIgnoreCase))
                        continue;

                    list.Add(new PanelProfileItem($"file:{file}", name.Replace('_', ' '), sourceKind, file));
                }
            }
            catch (Exception ex)
            {
                Log.Write($"PanelProfiles: failed scanning '{folder}' — {ex.Message}");
            }
        }

        // 1. User-imported folder takes top priority
        ScanFolder(UserProfilesDirectory, "local");

        // 2. Auto-detect Xiaomi PC Manager's local profiles if installed on the user's machine
        foreach (string candidate in GetXiaomiIccCandidates())
            ScanFolder(candidate, "xiaomi");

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
    /// Applies a profile ID (<c>"native"</c>, built-in preset ID, or <c>"file:&lt;path.m3d&gt;"</c>)
    /// to the active Intel display output via IGCL <c>ctlPixelTransformationSetConfig</c>.
    /// </summary>
    public static bool ApplyProfile(string profileId)
    {
        string id = string.IsNullOrWhiteSpace(profileId) ? NativeId : profileId.Trim();
        if (string.Equals(id, NativeId, StringComparison.OrdinalIgnoreCase))
            return ApplyLut(BuildPresetLut(NativeId), disableCustom: true);

        Lut3DData? lut;
        if (id.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            string filePath = id[5..];
            lut = ParseM3dFile(filePath);
            if (lut is null)
            {
                Log.Write($"PanelProfiles: could not load .m3d file '{filePath}'");
                return false;
            }
        }
        else
        {
            lut = BuildPresetLut(id);
        }

        return ApplyLut(lut, disableCustom: false);
    }

    /// <summary>Installs and sets a Windows <c>.icc</c> / <c>.icm</c> color profile via <c>mscms.dll</c>.</summary>
    public static bool InstallAndApplyColorProfile(string profilePath)
    {
        if (string.IsNullOrWhiteSpace(profilePath) || !File.Exists(profilePath))
            return false;
        try
        {
            if (!InstallColorProfileW(null, profilePath))
            {
                Log.Write($"PanelProfiles: InstallColorProfileW failed for '{profilePath}' (err={Marshal.GetLastWin32Error()})");
                return false;
            }
            Log.Write($"PanelProfiles: installed ICC profile '{Path.GetFileName(profilePath)}'");
            return true;
        }
        catch (Exception ex)
        {
            Log.Write($"PanelProfiles: ICC install error — {ex.Message}");
            return false;
        }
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

            // Build ctl_pixtx_3dlut_sample_t array (float R, G, B -> 12 bytes each, 4913 samples)
            int floatCount = lut.RgbTriplets.Length;
            int dataBytes = floatCount * sizeof(float);
            lutMem = Marshal.AllocHGlobal(dataBytes);
            Marshal.Copy(lut.RgbTriplets, 0, lutMem, floatCount);

            // Populate ctl_pixtx_block_config_t (Size=0x40, Version=0, BlockId=0, BlockType=3D_LUT(4), Config)
            const int blockSize = 0x40;
            blockMem = Marshal.AllocHGlobal(blockSize);
            for (int i = 0; i < blockSize; i++) Marshal.WriteByte(blockMem, i, 0);
            Marshal.WriteInt32(blockMem, 0x00, blockSize);
            Marshal.WriteInt32(blockMem, 0x04, 0); // Version
            Marshal.WriteInt32(blockMem, 0x08, 0); // BlockId
            Marshal.WriteInt32(blockMem, 0x0C, 4); // CTL_PIXTX_BLOCK_TYPE_3D_LUT
            // ThreeDLutConfig: bEnable @ 0x10, NumSamplesPerChannel @ 0x14, pSampleValues @ 0x18
            Marshal.WriteByte(blockMem, 0x10, disableCustom ? (byte)0 : (byte)1);
            Marshal.WriteInt32(blockMem, 0x14, lut.Size);
            Marshal.WriteIntPtr(blockMem, 0x18, lutMem);

            // ctl_pixtx_pipe_set_config_t (Size=0x28, Version=0, OperType=SET_CUSTOM(2), Flags=0, NumBlocks=1, pBlockConfigs)
            var args = new byte[0x28];
            BitConverter.TryWriteBytes(args.AsSpan(0x00, 4), args.Length);
            BitConverter.TryWriteBytes(args.AsSpan(0x08, 4), disableCustom ? 1 : 2); // 1=RestoreDefault, 2=SetCustom
            BitConverter.TryWriteBytes(args.AsSpan(0x10, 4), 1); // NumBlocks
            BitConverter.TryWriteBytes(args.AsSpan(0x18, 8), blockMem.ToInt64());

            int rc = ctlPixelTransformationSetConfig(outputs[0], args);
            if (rc == 0)
            {
                Log.Write($"PanelProfiles: applied 3D LUT '{lut.SourceName}' (disableCustom={disableCustom})");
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
    private static extern int ctlPixelTransformationSetConfig(IntPtr displayOutput, [In] byte[] setConfigArgs);

    [DllImport("mscms.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool InstallColorProfileW(string? pMachineName, string pProfileName);
}
