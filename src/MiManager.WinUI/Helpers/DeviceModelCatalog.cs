using System.Text.Json;
using MiManager.Diagnostics;
using MiManager.SystemIntegration;

namespace MiManager.WinUI.Helpers;

internal sealed record ResolvedDeviceVisual(
    string DisplayName,
    string? BoardCode,
    string? ImagePath,
    bool IsExactModelMatch);

/// <summary>
/// 3-tier offline device visual resolver backed by <c>Assets\Devices\laptop-models.json</c>:
/// 1. Exact <c>BaseBoardProduct</c> match (e.g. <c>TM2424</c>)
/// 2. Normalized <c>SystemProductName</c> pattern match
/// 3. Generic silver aluminum unibody fallback (never crashes or leaves broken images).
/// </summary>
internal static class DeviceModelCatalog
{
    private sealed class CatalogDto
    {
        public string? DefaultAsset { get; set; }
        public List<ModelEntryDto>? Models { get; set; }
    }

    private sealed class ModelEntryDto
    {
        public string? Id { get; set; }
        public string? DisplayName { get; set; }
        public List<string>? BoardCodes { get; set; }
        public List<string>? NamePatterns { get; set; }
        public string? Asset { get; set; }
    }

    private static readonly Lazy<CatalogDto> CachedCatalog = new(LoadCatalog, LazyThreadSafetyMode.ExecutionAndPublication);

    private static string DevicesDir => Path.Combine(AppContext.BaseDirectory, "Assets", "Devices");

    public static ResolvedDeviceVisual ResolveCurrent() =>
        Resolve(SystemInfo.Current.Model, SystemInfo.Current.Board);

    public static ResolvedDeviceVisual Resolve(string? modelName, string? boardCode)
    {
        var catalog = CachedCatalog.Value;
        string? cleanModel = string.IsNullOrWhiteSpace(modelName) ? null : modelName.Trim();
        string? cleanBoard = string.IsNullOrWhiteSpace(boardCode) ? null : boardCode.Trim();

        ModelEntryDto? match = null;
        bool exactBoard = false;

        if (catalog.Models is { Count: > 0 })
        {
            if (cleanBoard is not null)
            {
                match = catalog.Models.FirstOrDefault(m =>
                    m.BoardCodes?.Any(b => string.Equals(b.Trim(), cleanBoard, StringComparison.OrdinalIgnoreCase)) == true);
                if (match is not null)
                    exactBoard = true;
            }

            if (match is null && cleanModel is not null)
            {
                match = catalog.Models.FirstOrDefault(m =>
                    m.NamePatterns?.Any(p => !string.IsNullOrWhiteSpace(p) &&
                        cleanModel.Contains(p.Trim(), StringComparison.OrdinalIgnoreCase)) == true);
            }
        }

        string display = cleanModel ?? match?.DisplayName ?? "Xiaomi Laptop";
        string? assetFile = match?.Asset ?? catalog.DefaultAsset;
        string? fullPath = null;
        if (!string.IsNullOrWhiteSpace(assetFile))
        {
            string candidate = Path.Combine(DevicesDir, assetFile);
            if (File.Exists(candidate))
                fullPath = candidate;
            else if (!string.IsNullOrWhiteSpace(catalog.DefaultAsset))
            {
                string fallback = Path.Combine(DevicesDir, catalog.DefaultAsset);
                if (File.Exists(fallback))
                    fullPath = fallback;
            }
        }

        return new ResolvedDeviceVisual(display, cleanBoard, fullPath, exactBoard);
    }

    private static CatalogDto LoadCatalog()
    {
        try
        {
            string path = Path.Combine(DevicesDir, "laptop-models.json");
            if (!File.Exists(path))
                return new CatalogDto { DefaultAsset = "laptop_generic.png", Models = [] };

            string json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<CatalogDto>(json, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true,
            }) ?? new CatalogDto { DefaultAsset = "laptop_generic.png", Models = [] };
        }
        catch (Exception ex)
        {
            AppLog.Ex("DeviceModelCatalog.LoadCatalog", ex);
            return new CatalogDto { DefaultAsset = "laptop_generic.png", Models = [] };
        }
    }
}
