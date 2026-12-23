using System.Text.RegularExpressions;
using System.Xml.Linq;
using FluentAssertions;
using XiControl.Extensions;
using Xunit;

namespace XiControl.Tests;

public sealed class FluentIconAssetTests
{
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "XiControl.sln")) &&
                Directory.Exists(Path.Combine(dir.FullName, "src", "XiControl.WinUI")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate repository root from test base directory.");
    }

    [Fact]
    public void TryExtractXamlPathData_UsesNonZeroFillRuleByDefault()
    {
        const string svg = """<svg viewBox="0 0 20 20"><path d="M2 2H18V18H2Z"/></svg>""";

        string? result = FluentSvgPathExtractor.TryExtractXamlPathData(svg);

        result.Should().Be("F1 M 2 2 H 18 V 18 H 2 Z");
    }

    [Fact]
    public void TryExtractXamlPathData_RespectsEvenOddFillRule()
    {
        const string svg = """<svg viewBox="0 0 20 20"><path fill-rule="evenodd" d="M1 1H19V19H1Z"/></svg>""";

        string? result = FluentSvgPathExtractor.TryExtractXamlPathData(svg);

        result.Should().StartWith("F0 ");
    }

    [Fact]
    public void TryExtractXamlPathData_CombinesMultiplePaths()
    {
        const string svg = """<svg viewBox="0 0 20 20"><path d="M1 1H5V5H1Z"/><path d="M10 10H15V15H10Z"/></svg>""";

        string? result = FluentSvgPathExtractor.TryExtractXamlPathData(svg);

        result.Should().Be("F1 M 1 1 H 5 V 5 H 1 Z M 10 10 H 15 V 15 H 10 Z");
    }

    [Fact]
    public void TryExtractXamlPathData_NormalizesCompactArcFlagsDecimalsAndExponent()
    {
        const string svg = """<svg viewBox="0 0 20 20"><path d="M.5.5a1.5 1.5 0 011.25 1e-4"/></svg>""";

        string? result = FluentSvgPathExtractor.TryExtractXamlPathData(svg);

        result.Should().Be("F1 M 0.5 0.5 a 1.5 1.5 0 0 1 1.25 0.0001");
    }

    [Theory]
    [InlineData("")]
    [InlineData("not xml")]
    [InlineData("<svg viewBox=\"0 0 20 20\"></svg>")]
    [InlineData("<svg viewBox=\"0 0 20 20\"><rect width=\"10\" height=\"10\"/></svg>")]
    public void TryExtractXamlPathData_ReturnsNullWhenInvalidOrEmpty(string svg)
    {
        FluentSvgPathExtractor.TryExtractXamlPathData(svg).Should().BeNull();
    }

    [Fact]
    public void FluentColorIcons_MatchRegistryAndAreDirect2DSafe()
    {
        string root = FindRepoRoot();
        string helperSrc = File.ReadAllText(Path.Combine(root, "src", "XiControl.WinUI", "Helpers", "FluentIcons.cs"));
        string colorDir = Path.Combine(root, "src", "XiControl.WinUI", "Assets", "Icons", "Color");

        var registered = Regex.Matches(helperSrc, @"FluentColorIcon\.\w+\s*=>\s*""([^""]+\.svg)""")
            .Select(m => m.Groups[1].Value)
            .OrderBy(s => s, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        registered.Should().HaveCount(11);

        var onDisk = Directory.GetFiles(colorDir, "*.svg")
            .Select(Path.GetFileName)
            .OrderBy(s => s, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        onDisk.Should().BeEquivalentTo(registered);

        string[] disallowedElements = ["filter", "mask", "style", "foreignObject", "script"];
        foreach (string fileName in registered)
        {
            string xml = File.ReadAllText(Path.Combine(colorDir, fileName));
            var doc = XDocument.Parse(xml);
            doc.Root.Should().NotBeNull();
            doc.Root!.Name.LocalName.Should().Be("svg");
            doc.Root.Attribute("viewBox")?.Value.Should().Be("0 0 24 24", $"color icon {fileName} should use 24x24 viewBox");
            doc.Descendants().Select(e => e.Name.LocalName)
                .Should().NotContain(disallowedElements, $"color icon {fileName} must remain Direct2D SvgImageSource-compatible");
        }
    }

    [Fact]
    public void FluentRegularIcons_MatchRegistryAndExtractValidXamlPaths()
    {
        string root = FindRepoRoot();
        string helperSrc = File.ReadAllText(Path.Combine(root, "src", "XiControl.WinUI", "Helpers", "FluentIcons.cs"));
        string regularDir = Path.Combine(root, "src", "XiControl.WinUI", "Assets", "Icons", "Regular");

        var registered = Regex.Matches(helperSrc, @"FluentRegularIcon\.\w+\s*=>\s*""([^""]+\.svg)""")
            .Select(m => m.Groups[1].Value)
            .OrderBy(s => s, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        registered.Should().HaveCount(65);

        var onDisk = Directory.GetFiles(regularDir, "*.svg")
            .Select(Path.GetFileName)
            .OrderBy(s => s, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        onDisk.Should().BeEquivalentTo(registered);

        foreach (string fileName in registered)
        {
            string xml = File.ReadAllText(Path.Combine(regularDir, fileName));
            var doc = XDocument.Parse(xml);
            doc.Root.Should().NotBeNull();
            doc.Root!.Name.LocalName.Should().Be("svg");
            doc.Root.Attribute("viewBox")?.Value.Should().Be("0 0 20 20", $"regular icon {fileName} should use 20x20 viewBox");

            string? pathData = FluentSvgPathExtractor.TryExtractXamlPathData(xml);
            pathData.Should().NotBeNullOrWhiteSpace($"regular icon {fileName} must yield valid XAML path markup");
            (pathData!.StartsWith("F1 ", StringComparison.Ordinal) || pathData.StartsWith("F0 ", StringComparison.Ordinal))
                .Should().BeTrue();
        }
    }

    [Fact]
    public void ThirdPartyNotices_ContainsRequiredMitAndGplAttributions()
    {
        string root = FindRepoRoot();
        string noticesPath = Path.Combine(root, "THIRD-PARTY-NOTICES.md");
        File.Exists(noticesPath).Should().BeTrue();

        string content = File.ReadAllText(noticesPath);
        content.Should().Contain("Copyright (c) 2020 Microsoft Corporation");
        content.Should().Contain("MIT License");
        content.Should().Contain("fluentui-system-icons");
        content.Should().Contain("GPL-3.0");
    }
}
