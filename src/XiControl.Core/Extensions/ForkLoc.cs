using System.Text.Json;
using XiControl.Diagnostics;
using XiControl.Localization;

namespace XiControl.Extensions;

/// <summary>
/// Data-driven localization for fork-added Mi Manager UI strings (<c>ext.*</c>).
/// Loaded from embedded <c>Localization/ext/&lt;culture&gt;.json</c> resources (<c>extlang.*.json</c>),
/// keeping <c>upstream/</c> and its 560-key <c>lang.*.json</c> contract untouched.
/// Falls back cleanly along regional parent chains (e.g. <c>es-419 → es → en</c>) so no key ever crashes.
/// </summary>
public static class ForkLoc
{
    private const string BaseCulture = "en";

    private static readonly Dictionary<string, Dictionary<string, string>> Strings = LoadEmbedded();

    private static readonly Dictionary<string, string[]> FallbackChains = new(StringComparer.OrdinalIgnoreCase)
    {
        ["en-GB"] = ["en"],
        ["es-419"] = ["es", "en"],
        ["zh-Hant"] = ["zh", "en"],
        ["pt-PT"] = ["pt-BR", "en"],
        ["pt-BR"] = ["pt-PT", "en"],
    };

    /// <summary>All loaded fork extension dictionaries (<c>culture → key → text</c>) for parity testing.</summary>
    internal static IReadOnlyDictionary<string, Dictionary<string, string>> All => Strings;

    public static string T(string key)
    {
        if (key.StartsWith("ext.", StringComparison.Ordinal))
        {
            string cur = Loc.Current;
            if (TryLookup(cur, key, out string? value)) return value!;

            if (FallbackChains.TryGetValue(cur, out string[]? parents))
            {
                foreach (string parent in parents)
                    if (TryLookup(parent, key, out value)) return value!;
            }

            if (TryLookup(BaseCulture, key, out value)) return value!;
            return key;
        }
        return Loc.T(key);
    }

    private static bool TryLookup(string culture, string key, out string? value)
    {
        value = null;
        return Strings.TryGetValue(culture, out var map) && map.TryGetValue(key, out value);
    }

    private static Dictionary<string, Dictionary<string, string>> LoadEmbedded()
    {
        var result = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        var asm = typeof(ForkLoc).Assembly;
        foreach (string res in asm.GetManifestResourceNames())
        {
            if (!res.StartsWith("extlang.", StringComparison.Ordinal) || !res.EndsWith(".json", StringComparison.Ordinal))
                continue;
            try
            {
                using var stream = asm.GetManifestResourceStream(res);
                if (stream is null) continue;
                var raw = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(stream);
                if (raw is null) continue;

                string culture = raw.TryGetValue("_culture", out var c) && c.ValueKind == JsonValueKind.String
                    ? c.GetString() ?? ""
                    : "";
                if (string.IsNullOrEmpty(culture)) continue;

                var map = new Dictionary<string, string>(raw.Count, StringComparer.Ordinal);
                foreach (var kv in raw)
                {
                    if (!kv.Key.StartsWith('_') && kv.Value.ValueKind == JsonValueKind.String)
                        map[kv.Key] = kv.Value.GetString()!;
                }
                result[culture] = map;
            }
            catch (Exception ex)
            {
                AppLog.Ex($"ForkLoc.Load({res})", ex);
            }
        }
        return result;
    }
}
