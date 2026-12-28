using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace MiManager.Installer.Core;

public interface IPayloadSource
{
    PayloadManifest LoadManifest();
    IReadOnlyList<string> ListAppPayloadEntries(PayloadManifest manifest);
    Task ExtractDotNetInstallerAsync(PayloadManifest manifest, string destinationPath, CancellationToken ct);
    Task<IReadOnlyList<string>> ExtractAppPayloadAsync(
        PayloadManifest manifest,
        string targetDirectory,
        IProgress<InstallerProgress>? progress,
        CancellationToken ct,
        IList<string>? incrementalTracker = null);
}

public sealed class EmbeddedPayloadSource : IPayloadSource
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly Assembly _resourceAssembly;
    private readonly IInstallerLogger _log;

    public EmbeddedPayloadSource(Assembly resourceAssembly, IInstallerLogger log)
    {
        _resourceAssembly = resourceAssembly;
        _log = log;
    }

    public PayloadManifest LoadManifest()
    {
        using var stream = OpenResource("payload-manifest.json")
            ?? throw new InstallerException(
                InstallerErrorCode.PayloadCorrupted,
                "Missing installer manifest",
                "Embedded 'payload-manifest.json' was not found in the setup executable.",
                isRecoverable: false);

        var manifest = JsonSerializer.Deserialize<PayloadManifest>(stream, JsonOpts)
            ?? throw new InstallerException(
                InstallerErrorCode.PayloadCorrupted,
                "Corrupted installer manifest",
                "Could not deserialize embedded 'payload-manifest.json'.",
                isRecoverable: false);

        return manifest;
    }

    public IReadOnlyList<string> ListAppPayloadEntries(PayloadManifest manifest)
    {
        using var zipStream = OpenResource(manifest.PayloadFileName);
        if (zipStream is null) return Array.Empty<string>();
        using var archive = new ZipArchive(zipStream, ZipArchiveMode.Read);
        return archive.Entries
            .Where(e => !string.IsNullOrEmpty(e.Name))
            .Select(e => e.FullName)
            .ToArray();
    }

    public async Task ExtractDotNetInstallerAsync(PayloadManifest manifest, string destinationPath, CancellationToken ct)
    {
        using var src = OpenResource(manifest.DotnetRuntimeFileName)
            ?? throw new InstallerException(
                InstallerErrorCode.PayloadCorrupted,
                "Missing bundled .NET 8 Runtime",
                $"Embedded prerequisite '{manifest.DotnetRuntimeFileName}' was not found in the installer.",
                isRecoverable: false);

        string? dir = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        using var dst = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        await src.CopyToAsync(dst, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<string>> ExtractAppPayloadAsync(
        PayloadManifest manifest,
        string targetDirectory,
        IProgress<InstallerProgress>? progress,
        CancellationToken ct,
        IList<string>? incrementalTracker = null)
    {
        using var zipStream = OpenResource(manifest.PayloadFileName)
            ?? throw new InstallerException(
                InstallerErrorCode.PayloadCorrupted,
                "Missing application payload",
                $"Embedded '{manifest.PayloadFileName}' was not found in the setup executable.",
                isRecoverable: false);

        if (!string.IsNullOrWhiteSpace(manifest.PayloadSha256))
        {
            using var sha = SHA256.Create();
            byte[] hash = await sha.ComputeHashAsync(zipStream, ct).ConfigureAwait(false);
            string actual = Convert.ToHexString(hash).ToLowerInvariant();
            if (!string.Equals(actual, manifest.PayloadSha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InstallerException(
                    InstallerErrorCode.PayloadCorrupted,
                    "Corrupted application payload",
                    $"Checksum mismatch on '{manifest.PayloadFileName}' (expected {manifest.PayloadSha256}, got {actual}).",
                    isRecoverable: false);
            }
            zipStream.Position = 0;
            _log.Info("Verified application payload SHA-256 checksum.");
        }

        return await ExtractZipArchiveAsync(zipStream, targetDirectory, progress, ct, incrementalTracker).ConfigureAwait(false);
    }

    public static async Task<IReadOnlyList<string>> ExtractZipArchiveAsync(
        Stream zipStream,
        string targetDirectory,
        IProgress<InstallerProgress>? progress,
        CancellationToken ct,
        IList<string>? incrementalTracker = null)
    {
        string normalizedRoot = Path.GetFullPath(targetDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string rootWithSep = normalizedRoot + Path.DirectorySeparatorChar;
        Directory.CreateDirectory(normalizedRoot);

        using var archive = new ZipArchive(zipStream, ZipArchiveMode.Read, leaveOpen: true);
        int totalEntries = archive.Entries.Count(e => !string.IsNullOrEmpty(e.Name));
        int doneEntries = 0;
        var extractedFiles = new List<string>(totalEntries);

        foreach (var entry in archive.Entries)
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrEmpty(entry.Name)) continue;

            string relNative = entry.FullName.Replace('/', Path.DirectorySeparatorChar);
            string destFull = Path.GetFullPath(Path.Combine(normalizedRoot, relNative));
            if (!destFull.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
            {
                throw new InstallerException(
                    InstallerErrorCode.PayloadCorrupted,
                    "Unsafe archive entry",
                    $"Archive entry '{entry.FullName}' resolves outside target directory.",
                    isRecoverable: false);
            }

            string? parentDir = Path.GetDirectoryName(destFull);
            if (!string.IsNullOrEmpty(parentDir))
                Directory.CreateDirectory(parentDir);

            // Track before writing so rollback removes partially written files on mid-file cancellation.
            incrementalTracker?.Add(entry.FullName);

            try
            {
                using var entryStream = entry.Open();
                using var fileStream = new FileStream(destFull, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
                await entryStream.CopyToAsync(fileStream, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try { if (File.Exists(destFull)) File.Delete(destFull); } catch { /* best effort */ }
                throw;
            }
            catch (UnauthorizedAccessException ex)
            {
                throw new InstallerException(
                    InstallerErrorCode.InsufficientPermissions,
                    "Access denied writing application files",
                    $"Permission denied writing '{destFull}'. Run with administrator rights.",
                    5,
                    isRecoverable: true,
                    innerException: ex);
            }
            catch (IOException ex)
            {
                throw new InstallerException(
                    InstallerErrorCode.FileOperationFailed,
                    "File write failed",
                    $"Could not write '{destFull}': {ex.Message}",
                    ex.HResult,
                    isRecoverable: true,
                    innerException: ex);
            }

            extractedFiles.Add(entry.FullName);
            incrementalTracker?.Add(entry.FullName);
            doneEntries++;

            if (totalEntries > 0 && (doneEntries == 1 || doneEntries % 10 == 0 || doneEntries == totalEntries))
            {
                int pct = 40 + (int)Math.Round(doneEntries * 45.0 / totalEntries);
                progress?.Report(new InstallerProgress(
                    "Installing Mi Manager...",
                    $"Copying files ({doneEntries}/{totalEntries}): {entry.Name}",
                    pct));
            }
        }

        return extractedFiles;
    }

    private Stream? OpenResource(string logicalSuffix)
    {
        string[] names = _resourceAssembly.GetManifestResourceNames();
        string? match = names.FirstOrDefault(n =>
            n.Equals(logicalSuffix, StringComparison.OrdinalIgnoreCase) ||
            n.EndsWith("." + logicalSuffix, StringComparison.OrdinalIgnoreCase));
        return match is null ? null : _resourceAssembly.GetManifestResourceStream(match);
    }
}
