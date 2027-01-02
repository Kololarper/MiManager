using System.Drawing;
using FluentAssertions;
using MiManager.Ui;
using Xunit;

namespace MiManager.Tests;

public sealed class SvgIconsTests
{
    public static TheoryData<string> AllTrayIcons => new()
    {
        SvgIcons.TrayPerfBalance,
        SvgIcons.TrayPerfEco,
        SvgIcons.TrayPerfFull,
        SvgIcons.TrayPerfQuiet,
        SvgIcons.TrayPerfTurbo,
        SvgIcons.TraySettings,
        SvgIcons.TrayLanguage,
    };

    [Theory]
    [MemberData(nameof(AllTrayIcons))]
    public void TrayIcons_AreEmbedded_AndRenderNonBlankMonochromeBitmaps(string iconName)
    {
        var tint = Color.FromArgb(240, 240, 240);
        var bmp = SvgIcons.Render(iconName, 24, tint);

        bmp.Width.Should().Be(24);
        bmp.Height.Should().Be(24);

        bool anyOpaque = false;
        for (int y = 0; y < bmp.Height && !anyOpaque; y++)
            for (int x = 0; x < bmp.Width && !anyOpaque; x++)
                if (bmp.GetPixel(x, y).A > 0)
                    anyOpaque = true;

        anyOpaque.Should().BeTrue($"embedded tray SVG '{iconName}' must render visible pixels");
    }

    [Fact]
    public void Render_CachesBitmapsByNameSizeAndColor()
    {
        var c = Color.FromArgb(32, 32, 32);
        SvgIcons.Render(SvgIcons.TraySettings, 20, c)
            .Should().BeSameAs(SvgIcons.Render(SvgIcons.TraySettings, 20, c));
    }
}
