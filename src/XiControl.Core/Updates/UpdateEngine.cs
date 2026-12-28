using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using XiControl.Config;
using XiControl.Diagnostics;

namespace XiControl.Updates;

/// <summary>Version-specific linear migration step embedded in a signed <see cref="UpdateManifest"/>.</summary>
public sealed record UpdateMigrationStep
{
    public string FromVersion { get; init; } = "";
    public string ToVersion { get; init; } = "";
    public string Description { get; init; } = "";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ScriptFileName { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ScriptSha256 { get; init; }
    public List<string> Actions { get; init; } = [];
}

/// <summary>Signed release manifest published alongside <c>MiManager-Setup.exe</c> on GitHub Releases.</summary>
public sealed record UpdateManifest
{
    public int SchemaVersion { get; init; } = 1;
    public string Product { get; init; } = "Mi Manager";
    public string Version { get; init; } = "";
    public string MinUpgradeFromVersion { get; init; } = "0.4.0";
    public string PackageFileName { get; init; } = "MiManager-Setup.exe";
    public string PackageSha256 { get; init; } = "";
    public long PackageSizeBytes { get; init; }
    public bool IsPreRelease { get; init; }
    public string ReleaseNotes { get; init; } = "";
    public DateTimeOffset PublishedAtUtc { get; init; }
    public List<UpdateMigrationStep> Migrations { get; init; } = [];
}

/// <summary>Discovered GitHub Release candidate with its downloadable asset URLs.</summary>
public sealed record DiscoveredUpdate(
    Version Version,
    string Tag,
    string ReleaseNotes,
    bool IsPreRelease,
    string HtmlUrl,
    string? PackageUrl,
    string? ManifestUrl,
    string? SignatureUrl);

public sealed record UpgradeCompatibilityResult(
    bool IsCompatible,
    bool RequiresCleanInstall,
    string Reason);

public sealed record VerifiedUpdatePackage(
    DiscoveredUpdate Release,
    UpdateManifest Manifest,
    string PackagePath,
    string ManifestPath,
    IReadOnlyList<UpdateMigrationStep> PlannedMigrations,
    bool RequiresCleanInstall);

/// <summary>
/// Cryptographic integrity and authenticity verifier for Mi Manager update packages and manifests.
/// Uses ECDSA P-256 (SHA-256) with the trusted release public key embedded in the application binary;
/// the matching private key is kept offline outside the repository.
/// </summary>
public static class UpdateSignatureVerifier
{
    public const string TrustedPublicKeyX = "a89pfN11qsG4iFjrHU/I05x8wZdmcxgzltQxkZUqono=";
    public const string TrustedPublicKeyY = "hUFKdeRL+EFd0zssbwPdNqZsZWDQfwxVdp/jiQto7v4=";

    public static bool VerifyManifestSignature(byte[] manifestBytes, string signatureBase64) =>
        VerifyManifestSignature(manifestBytes, signatureBase64, TrustedPublicKeyX, TrustedPublicKeyY);

    public static bool VerifyManifestSignature(
        byte[] manifestBytes,
        string signatureBase64,
        string publicKeyXBase64,
        string publicKeyYBase64)
    {
        if (manifestBytes is null || manifestBytes.Length == 0 || string.IsNullOrWhiteSpace(signatureBase64))
            return false;

        try
        {
            byte[] sig = Convert.FromBase64String(signatureBase64.Trim());
            var parameters = new ECParameters
            {
                Curve = ECCurve.NamedCurves.nistP256,
                Q = new ECPoint
                {
                    X = Convert.FromBase64String(publicKeyXBase64.Trim()),
                    Y = Convert.FromBase64String(publicKeyYBase64.Trim()),
                },
            };

            using var ecdsa = ECDsa.Create(parameters);
            return ecdsa.VerifyData(manifestBytes, sig, HashAlgorithmName.SHA256);
        }
        catch (Exception ex)
        {
            AppLog.Ex("UpdateSignatureVerifier.VerifyManifest", ex);
            return false;
        }
    }

    public static string ComputeFileSha256Hex(string filePath)
    {
        using var fs = File.OpenRead(filePath);
        byte[] hash = SHA256.HashData(fs);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static bool VerifyFileSha256(string filePath, string expectedHex)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath) || string.IsNullOrWhiteSpace(expectedHex))
            return false;

        try
        {
            string actual = ComputeFileSha256Hex(filePath);
            byte[] a = Encoding.ASCII.GetBytes(actual);
            byte[] b = Encoding.ASCII.GetBytes(expectedHex.Trim().ToLowerInvariant());
            return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
        }
        catch
        {
            return false;
        }
    }

    public static Version NormalizeVersion(Version v) =>
        new(v.Major, v.Minor, Math.Max(0, v.Build), Math.Max(0, v.Revision));

    public static bool TryParseReleaseVersion(string raw, out Version version, out bool hasPreReleaseSuffix)
    {
        version = new Version(0, 0, 0, 0);
        hasPreReleaseSuffix = false;
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        string s = raw.Trim().TrimStart('v', 'V');
        int plusIdx = s.IndexOf('+');
        if (plusIdx >= 0) s = s[..plusIdx];
        int dashIdx = s.IndexOf('-');
        if (dashIdx >= 0)
        {
            hasPreReleaseSuffix = true;
            s = s[..dashIdx];
        }

        if (!Version.TryParse(s, out var parsed))
            return false;

        version = NormalizeVersion(parsed);
        return true;
    }

    public static UpgradeCompatibilityResult CheckUpgradeCompatibility(Version installedVersion, UpdateManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(installedVersion);
        ArgumentNullException.ThrowIfNull(manifest);

        var normInstalled = NormalizeVersion(installedVersion);

        if (!TryParseReleaseVersion(manifest.Version, out var target, out _))
            return new UpgradeCompatibilityResult(false, true, $"Invalid target version '{manifest.Version}'.");

        if (target <= normInstalled)
            return new UpgradeCompatibilityResult(false, false, $"Installed version ({installedVersion}) is already up to date.");

        if (!string.IsNullOrWhiteSpace(manifest.MinUpgradeFromVersion)
            && TryParseReleaseVersion(manifest.MinUpgradeFromVersion, out var minFrom, out _)
            && normInstalled < minFrom)
        {
            return new UpgradeCompatibilityResult(
                IsCompatible: true,
                RequiresCleanInstall: true,
                Reason: $"Installed version {installedVersion} is older than minimum in-place upgrade version {minFrom}. A clean install is required.");
        }

        return new UpgradeCompatibilityResult(true, false, "In-place linear upgrade is supported.");
    }
}

/// <summary>Builds a strictly ordered linear migration chain from the installed version to the target version.</summary>
public static class MigrationPlanner
{
    public static (IReadOnlyList<UpdateMigrationStep> Steps, bool HasGap) PlanLinearChain(
        Version installedVersion,
        Version targetVersion,
        IEnumerable<UpdateMigrationStep> availableSteps)
    {
        var normInstalled = UpdateSignatureVerifier.NormalizeVersion(installedVersion);
        var normTarget = UpdateSignatureVerifier.NormalizeVersion(targetVersion);
        var parsed = new List<(Version From, Version To, UpdateMigrationStep Step)>();
        foreach (var s in availableSteps)
        {
            if (UpdateSignatureVerifier.TryParseReleaseVersion(s.FromVersion, out var from, out _)
                && UpdateSignatureVerifier.TryParseReleaseVersion(s.ToVersion, out var to, out _)
                && to > from)
            {
                parsed.Add((from, to, s));
            }
        }

        if (parsed.Count == 0)
            return ([], HasGap: false);

        var chain = new List<UpdateMigrationStep>();
        var cursor = normInstalled;
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        while (cursor < normTarget)
        {
            var next = parsed
                .Where(p => p.From == cursor && p.To <= normTarget)
                .OrderBy(p => p.To)
                .FirstOrDefault();

            if (next.Step is null || !visited.Add($"{next.From}->{next.To}"))
                return (chain, HasGap: true);

            chain.Add(next.Step);
            cursor = next.To;
        }

        return (chain, HasGap: false);
    }
}

/// <summary>GitHub Releases discovery, download, and cryptographic verification coordinator.</summary>
public static class UpdateEngine
{
    public const string DefaultReleasesApiUrl = "https://api.github.com/repos/Kololarper/MiManager/releases";
    public const string PackageAssetName = "MiManager-Setup.exe";
    public const string ManifestAssetName = "update-manifest.json";
    public const string SignatureAssetName = "update-manifest.sig";

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    private static readonly HttpClient SharedHttp = CreateHttpClient();

    public static string GetUpdatesRootDir()
    {
        string local = "";
        try
        {
            string expanded = SessionUser.Expand("%LOCALAPPDATA%");
            if (!string.IsNullOrWhiteSpace(expanded) && !expanded.Contains('%'))
                local = expanded;
        }
        catch { /* fallback */ }
        if (string.IsNullOrWhiteSpace(local))
            local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(local, "Mi Manager", "updates");
    }

    public static async Task<DiscoveredUpdate?> CheckForUpdateAsync(
        Version currentVersion,
        bool includePreReleases,
        string? releasesApiUrl = null,
        CancellationToken ct = default)
    {
        var (update, error) = await CheckForUpdateWithStatusAsync(
            currentVersion, includePreReleases, releasesApiUrl, ct).ConfigureAwait(false);
        if (error is not null)
            return null;
        return update;
    }

    public static async Task<(DiscoveredUpdate? Update, string? Error)> CheckForUpdateWithStatusAsync(
        Version currentVersion,
        bool includePreReleases,
        string? releasesApiUrl = null,
        CancellationToken ct = default)
    {
        string url = string.IsNullOrWhiteSpace(releasesApiUrl) ? DefaultReleasesApiUrl : releasesApiUrl;
        using var resp = await SharedHttp.GetAsync(url, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            string reason = (int)resp.StatusCode == 403
                ? "GitHub API rate limit reached (HTTP 403). Please try again later."
                : $"GitHub Releases returned HTTP {(int)resp.StatusCode} ({resp.ReasonPhrase}).";
            return (null, reason);
        }

        string json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        return (ParseLatestEligibleRelease(json, currentVersion, includePreReleases), null);
    }

    public static DiscoveredUpdate? ParseLatestEligibleRelease(
        string releasesJson,
        Version currentVersion,
        bool includePreReleases)
    {
        if (string.IsNullOrWhiteSpace(releasesJson))
            return null;

        var normCurrent = UpdateSignatureVerifier.NormalizeVersion(currentVersion);
        using var doc = JsonDocument.Parse(releasesJson);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Array)
            return null;

        DiscoveredUpdate? best = null;
        foreach (var rel in root.EnumerateArray())
        {
            if (rel.TryGetProperty("draft", out var draftProp) && draftProp.GetBoolean())
                continue;

            bool isPre = rel.TryGetProperty("prerelease", out var preProp) && preProp.GetBoolean();
            string tag = rel.TryGetProperty("tag_name", out var tagProp) ? (tagProp.GetString() ?? "") : "";
            if (!UpdateSignatureVerifier.TryParseReleaseVersion(tag, out var ver, out bool hasPreSuffix))
                continue;

            isPre |= hasPreSuffix;
            if (isPre && !includePreReleases)
                continue;

            if (ver <= normCurrent)
                continue;

            string body = rel.TryGetProperty("body", out var bodyProp) ? (bodyProp.GetString() ?? "") : "";
            string htmlUrl = rel.TryGetProperty("html_url", out var urlProp) ? (urlProp.GetString() ?? "") : "";

            string? pkgUrl = null, manUrl = null, sigUrl = null;
            if (rel.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var a in assets.EnumerateArray())
                {
                    string name = a.TryGetProperty("name", out var n) ? (n.GetString() ?? "") : "";
                    string dl = a.TryGetProperty("browser_download_url", out var d) ? (d.GetString() ?? "") : "";
                    if (string.Equals(name, PackageAssetName, StringComparison.OrdinalIgnoreCase)) pkgUrl = dl;
                    else if (string.Equals(name, ManifestAssetName, StringComparison.OrdinalIgnoreCase)) manUrl = dl;
                    else if (string.Equals(name, SignatureAssetName, StringComparison.OrdinalIgnoreCase)) sigUrl = dl;
                }
            }

            var candidate = new DiscoveredUpdate(ver, tag, body, isPre, htmlUrl, pkgUrl, manUrl, sigUrl);
            if (best is null || candidate.Version > best.Version)
                best = candidate;
        }

        return best;
    }

    public static async Task<(VerifiedUpdatePackage? Package, string? Error)> DownloadAndVerifyAsync(
        DiscoveredUpdate release,
        Version installedVersion,
        IProgress<double>? progress = null,
        CancellationToken ct = default,
        bool allowPreReleases = false)
    {
        ArgumentNullException.ThrowIfNull(release);

        if (string.IsNullOrWhiteSpace(release.PackageUrl)
            || string.IsNullOrWhiteSpace(release.ManifestUrl)
            || string.IsNullOrWhiteSpace(release.SignatureUrl))
        {
            return (null, "Release is missing required signed update assets (MiManager-Setup.exe, update-manifest.json, update-manifest.sig).");
        }

        string dir = Path.Combine(GetUpdatesRootDir(), release.Version.ToString());
        Directory.CreateDirectory(dir);
        string manifestPath = Path.Combine(dir, ManifestAssetName);
        string sigPath = Path.Combine(dir, SignatureAssetName);
        string pkgPath = Path.Combine(dir, PackageAssetName);

        try
        {
            byte[] manifestBytes = await SharedHttp.GetByteArrayAsync(release.ManifestUrl, ct).ConfigureAwait(false);
            string sigBase64 = (await SharedHttp.GetStringAsync(release.SignatureUrl, ct).ConfigureAwait(false)).Trim();

            if (!UpdateSignatureVerifier.VerifyManifestSignature(manifestBytes, sigBase64))
            {
                TryDeleteDirectory(dir);
                return (null, "Update rejected: manifest digital signature is invalid.");
            }

            var manifest = JsonSerializer.Deserialize<UpdateManifest>(manifestBytes, JsonOpts);
            if (manifest is null)
            {
                TryDeleteDirectory(dir);
                return (null, "Update rejected: manifest could not be parsed.");
            }

            if (manifest.IsPreRelease && !allowPreReleases)
            {
                TryDeleteDirectory(dir);
                return (null, "Update rejected: pre-release builds are disabled in Developer Options.");
            }

            if (!UpdateSignatureVerifier.TryParseReleaseVersion(manifest.Version, out var mVer, out _)
                || mVer != UpdateSignatureVerifier.NormalizeVersion(release.Version))
            {
                TryDeleteDirectory(dir);
                return (null, $"Update rejected: manifest version ({manifest.Version}) does not match release ({release.Version}).");
            }

            var compat = UpdateSignatureVerifier.CheckUpgradeCompatibility(installedVersion, manifest);
            if (!compat.IsCompatible)
            {
                TryDeleteDirectory(dir);
                return (null, compat.Reason);
            }

            await File.WriteAllBytesAsync(manifestPath, manifestBytes, ct).ConfigureAwait(false);
            await File.WriteAllTextAsync(sigPath, sigBase64, ct).ConfigureAwait(false);

            // Stream installer package with progress reporting and size check.
            long downloadedBytes = 0;
            using (var resp = await SharedHttp.GetAsync(release.PackageUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
            {
                resp.EnsureSuccessStatusCode();
                long total = resp.Content.Headers.ContentLength ?? manifest.PackageSizeBytes;
                await using var input = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                await using var output = new FileStream(pkgPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);
                byte[] buffer = new byte[81920];
                int n;
                while ((n = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    downloadedBytes += n;
                    if (manifest.PackageSizeBytes > 0 && downloadedBytes > manifest.PackageSizeBytes)
                    {
                        TryDeleteDirectory(dir);
                        return (null, "Update rejected: downloaded package exceeds the signed manifest size.");
                    }
                    await output.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
                    if (total > 0)
                        progress?.Report(Math.Clamp((double)downloadedBytes / total, 0, 1));
                }
            }

            if (manifest.PackageSizeBytes > 0 && downloadedBytes != manifest.PackageSizeBytes)
            {
                TryDeleteDirectory(dir);
                return (null, "Update rejected: downloaded package size does not match the signed manifest.");
            }

            if (!UpdateSignatureVerifier.VerifyFileSha256(pkgPath, manifest.PackageSha256))
            {
                TryDeleteDirectory(dir);
                return (null, "Update rejected: package SHA-256 hash does not match the signed manifest.");
            }

            var (steps, hasGap) = MigrationPlanner.PlanLinearChain(installedVersion, release.Version, manifest.Migrations);
            bool cleanInstall = compat.RequiresCleanInstall || hasGap;

            DiagnosticLogBuffer.Shared.Record("Updater", $"Verified {release.Version} (cleanInstall={cleanInstall}, migrations={steps.Count})", "OK");
            return (new VerifiedUpdatePackage(release, manifest, pkgPath, manifestPath, steps, cleanInstall), null);
        }
        catch (Exception ex)
        {
            TryDeleteDirectory(dir);
            AppLog.Ex("UpdateEngine.DownloadAndVerify", ex);
            return (null, $"Update failed: {ex.Message}");
        }
    }

    private static HttpClient CreateHttpClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
        string ver = typeof(UpdateEngine).Assembly.GetName().Version?.ToString(3) ?? "0.11.4";
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("MiManager", ver));
        http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return http;
    }

    private static void TryDeleteDirectory(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); } catch { /* ignore */ }
    }
}
