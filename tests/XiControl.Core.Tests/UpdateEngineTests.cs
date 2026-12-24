using System.Security.Cryptography;
using System.Text;
using FluentAssertions;
using XiControl.Updates;
using Xunit;

namespace XiControl.Core.Tests;

public sealed class UpdateEngineTests : IDisposable
{
    private readonly string _dir;

    public UpdateEngineTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "MiMgr_UpdateTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* ignore */ }
    }

    [Fact]
    public void SignatureVerifier_AcceptsValidSignature_AndRejectsTamperedOrWrongKey()
    {
        using var ec = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var p = ec.ExportParameters(false);
        string pubX = Convert.ToBase64String(p.Q.X!);
        string pubY = Convert.ToBase64String(p.Q.Y!);

        byte[] payload = Encoding.UTF8.GetBytes("{\"version\":\"0.9.1\"}");
        string sig = Convert.ToBase64String(ec.SignData(payload, HashAlgorithmName.SHA256));

        UpdateSignatureVerifier.VerifyManifestSignature(payload, sig, pubX, pubY).Should().BeTrue();

        byte[] tampered = Encoding.UTF8.GetBytes("{\"version\":\"9.9.9\"}");
        UpdateSignatureVerifier.VerifyManifestSignature(tampered, sig, pubX, pubY).Should().BeFalse();

        using var wrongEc = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var wp = wrongEc.ExportParameters(false);
        UpdateSignatureVerifier.VerifyManifestSignature(
            payload,
            sig,
            Convert.ToBase64String(wp.Q.X!),
            Convert.ToBase64String(wp.Q.Y!)).Should().BeFalse();
    }

    [Fact]
    public void VerifyFileSha256_DetectsMatchAndMismatch()
    {
        string file = Path.Combine(_dir, "pkg.bin");
        File.WriteAllBytes(file, Encoding.UTF8.GetBytes("mi-manager-update"));
        string hash = UpdateSignatureVerifier.ComputeFileSha256Hex(file);

        UpdateSignatureVerifier.VerifyFileSha256(file, hash).Should().BeTrue();
        UpdateSignatureVerifier.VerifyFileSha256(file, new string('0', 64)).Should().BeFalse();
    }

    [Fact]
    public void CheckUpgradeCompatibility_FlagsOlderVersionsForCleanInstall()
    {
        var manifest = new UpdateManifest { Version = "0.9.5", MinUpgradeFromVersion = "0.8.0" };

        var ok = UpdateSignatureVerifier.CheckUpgradeCompatibility(new Version(0, 9, 0), manifest);
        ok.IsCompatible.Should().BeTrue();
        ok.RequiresCleanInstall.Should().BeFalse();

        var clean = UpdateSignatureVerifier.CheckUpgradeCompatibility(new Version(0, 7, 0), manifest);
        clean.IsCompatible.Should().BeTrue();
        clean.RequiresCleanInstall.Should().BeTrue();

        var current = UpdateSignatureVerifier.CheckUpgradeCompatibility(new Version(0, 9, 5), manifest);
        current.IsCompatible.Should().BeFalse();
    }

    [Fact]
    public void MigrationPlanner_OrdersLinearChain_AndDetectsGap()
    {
        UpdateMigrationStep[] steps =
        [
            new() { FromVersion = "0.8.2", ToVersion = "0.8.3", Description = "step 2" },
            new() { FromVersion = "0.8.1", ToVersion = "0.8.2", Description = "step 1" },
            new() { FromVersion = "0.8.3", ToVersion = "0.9.0", Description = "step 3" },
        ];

        var (chain, hasGap) = MigrationPlanner.PlanLinearChain(new Version(0, 8, 1), new Version(0, 9, 0), steps);
        hasGap.Should().BeFalse();
        chain.Select(s => s.ToVersion).Should().Equal(["0.8.2", "0.8.3", "0.9.0"]);

        var (_, gapDetected) = MigrationPlanner.PlanLinearChain(new Version(0, 8, 0), new Version(0, 9, 0), steps);
        gapDetected.Should().BeTrue();
    }

    [Fact]
    public void ParseLatestEligibleRelease_FiltersPreReleasesAccordingToSetting()
    {
        const string json = """
            [
              {
                "tag_name": "v0.9.1-beta",
                "prerelease": true,
                "draft": false,
                "body": "Beta notes",
                "html_url": "https://example/beta",
                "assets": []
              },
              {
                "tag_name": "v0.9.0",
                "prerelease": false,
                "draft": false,
                "body": "Stable notes",
                "html_url": "https://example/stable",
                "assets": []
              }
            ]
            """;

        var stableOnly = UpdateEngine.ParseLatestEligibleRelease(json, new Version(0, 8, 3), includePreReleases: false);
        stableOnly.Should().NotBeNull();
        stableOnly!.Version.Should().Be(new Version(0, 9, 0, 0));

        var withSuffixPre = UpdateEngine.ParseLatestEligibleRelease(json, new Version(0, 8, 3), includePreReleases: true);
        withSuffixPre.Should().NotBeNull();
        withSuffixPre!.Version.Should().Be(new Version(0, 9, 1, 0));
        withSuffixPre.IsPreRelease.Should().BeTrue();

        const string numericPre = """
            [
              {
                "tag_name": "v0.9.2",
                "prerelease": true,
                "draft": false,
                "body": "Pre notes",
                "html_url": "https://example/pre",
                "assets": []
              },
              {
                "tag_name": "v0.9.0",
                "prerelease": false,
                "draft": false,
                "body": "Stable notes",
                "html_url": "https://example/stable",
                "assets": []
              }
            ]
            """;

        UpdateEngine.ParseLatestEligibleRelease(numericPre, new Version(0, 8, 3), includePreReleases: false)!
            .Version.Should().Be(new Version(0, 9, 0, 0));
        UpdateEngine.ParseLatestEligibleRelease(numericPre, new Version(0, 8, 3), includePreReleases: true)!
            .Version.Should().Be(new Version(0, 9, 2, 0));
    }

    [Fact]
    public void VersionNormalization_TreatsThreeAndFourPartVersionsEqually()
    {
        var manifest = new UpdateManifest { Version = "0.9.0.0", MinUpgradeFromVersion = "0.8.0" };
        var compat = UpdateSignatureVerifier.CheckUpgradeCompatibility(new Version(0, 9, 0), manifest);
        compat.IsCompatible.Should().BeFalse();
    }

    [Fact]
    public void MigrationPlanner_PrefersStrictlyLinearStepsOverShortcut()
    {
        UpdateMigrationStep[] steps =
        [
            new() { FromVersion = "0.8.1", ToVersion = "0.9.0", Description = "shortcut" },
            new() { FromVersion = "0.8.1", ToVersion = "0.8.2", Description = "step 1" },
            new() { FromVersion = "0.8.2", ToVersion = "0.9.0", Description = "step 2" },
        ];

        var (chain, hasGap) = MigrationPlanner.PlanLinearChain(new Version(0, 8, 1), new Version(0, 9, 0), steps);
        hasGap.Should().BeFalse();
        chain.Select(s => s.ToVersion).Should().Equal(["0.8.2", "0.9.0"]);
    }
}
