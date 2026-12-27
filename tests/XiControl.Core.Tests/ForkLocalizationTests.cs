using System.Text.RegularExpressions;
using FluentAssertions;
using XiControl.Extensions;
using XiControl.Localization;
using Xunit;

namespace XiControl.Tests;

public sealed class ForkLocalizationTests
{
    private static readonly string[] ExpectedLocales =
    [
        "en", "en-GB", "fr", "es", "es-419", "de",
        "zh", "zh-Hant", "ja", "ko",
        "pt-BR", "pt-PT", "it", "ru", "pl", "tr", "hi", "id",
    ];

    [Fact]
    public void AllEighteenLocales_ArePresentInCoreAndForkTables()
    {
        Loc.All.Keys.Should().Contain(ExpectedLocales);
        ForkLoc.All.Keys.Should().Contain(ExpectedLocales);
    }

    [Fact]
    public void ForkExtensions_EveryLanguageHasIdenticalKeySetAndNonEmptyValues()
    {
        var reference = new HashSet<string>(ForkLoc.All["en"].Keys, StringComparer.Ordinal);
        reference.Should().NotBeEmpty();

        foreach (var (culture, map) in ForkLoc.All)
        {
            var keys = new HashSet<string>(map.Keys, StringComparer.Ordinal);
            keys.Except(reference).Should().BeEmpty($"'{culture}' has extra ext.* keys not in en");
            reference.Except(keys).Should().BeEmpty($"'{culture}' is missing ext.* keys present in en");

            foreach (var (key, val) in map)
                val.Should().NotBeNullOrWhiteSpace($"'{culture}' key '{key}' is blank");
        }
    }

    [Fact]
    public void ForkExtensions_PlaceholdersMatchEnglish()
    {
        foreach (string key in ForkLoc.All["en"].Keys)
        {
            var expected = Placeholders(ForkLoc.All["en"][key]);
            foreach (var (culture, map) in ForkLoc.All)
                Placeholders(map[key]).Should().BeEquivalentTo(expected,
                    $"'{culture}' key '{key}' has mismatched format placeholders");
        }
    }

    [Fact]
    public void RegionalVariants_HaveMeaningfulDifferencesFromParentLocale()
    {
        CountDifferences(Loc.All["en"], Loc.All["en-GB"]).Should().BeGreaterThanOrEqualTo(10);
        CountDifferences(Loc.All["es"], Loc.All["es-419"]).Should().BeGreaterThanOrEqualTo(10);
        CountDifferences(Loc.All["zh"], Loc.All["zh-Hant"]).Should().BeGreaterThanOrEqualTo(100);
        CountDifferences(Loc.All["pt-BR"], Loc.All["pt-PT"]).Should().BeGreaterThanOrEqualTo(50);
    }

    [Fact]
    public void WindowTitle_IsMiManagerAcrossAllLocales()
    {
        foreach (var (culture, map) in ForkLoc.All)
            map["ext.settings.title"].Should().Be("Mi Manager", $"'{culture}' title should stay 'Mi Manager'");
    }

    [Fact]
    public void ForkLoc_FallbackChainResolvesRegionalCultures()
    {
        string prev = Loc.Current;
        try
        {
            foreach (string locale in ExpectedLocales)
            {
                Loc.Current = locale;
                Loc.Current.Should().Be(locale);
                ForkLoc.T("ext.nav.home").Should().NotBe("ext.nav.home");
                ForkLoc.T("ext.winsettings.display.hdr.title").Should().NotBe("ext.winsettings.display.hdr.title");
            }
        }
        finally
        {
            Loc.Current = prev;
        }
    }

    private static HashSet<int> Placeholders(string s)
    {
        var set = new HashSet<int>();
        foreach (Match m in Regex.Matches(s, @"\{(\d+)\}"))
            set.Add(int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture));
        return set;
    }

    private static int CountDifferences(IReadOnlyDictionary<string, string> a, IReadOnlyDictionary<string, string> b)
    {
        int diff = 0;
        foreach (var (k, v) in a)
            if (b.TryGetValue(k, out string? other) && !string.Equals(v, other, StringComparison.Ordinal))
                diff++;
        return diff;
    }
}
