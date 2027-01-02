using System.Reflection;
using Svg;

namespace MiManager.Ui;

/// <summary>
/// Monochrome system tray SVG renderer (<c>Assets/Tray/tray-*.svg</c>, embedded as manifest resources).
/// Recolors <c>currentColor</c> to match the Windows taskbar theme and caches rasterized bitmaps.
/// </summary>
public static class SvgIcons
{
    public const string TrayPerfBalance = "tray-perf-balance";
    public const string TrayPerfEco = "tray-perf-eco";
    public const string TrayPerfFull = "tray-perf-full";
    public const string TrayPerfQuiet = "tray-perf-quiet";
    public const string TrayPerfTurbo = "tray-perf-turbo";
    public const string TraySettings = "tray-settings";
    public const string TrayLanguage = "tray-language";

    private static readonly Dictionary<string, string> _sources = new();
    private static readonly Dictionary<(string, int, int), Bitmap> _bitmaps = new();

    private static string Source(string name)
    {
        if (_sources.TryGetValue(name, out var src)) return src;

        var asm = Assembly.GetExecutingAssembly();
        using var stream = asm.GetManifestResourceStream("svg." + name + ".svg")
            ?? throw new FileNotFoundException($"Embedded tray SVG resource not found: {name}");
        using var reader = new StreamReader(stream);
        src = reader.ReadToEnd();
        _sources[name] = src;
        return src;
    }

    public static Bitmap Render(string name, int size) => RenderCore(name, size, null);

    public static Bitmap Render(string name, int size, Color color) => RenderCore(name, size, color);

    private static Bitmap RenderCore(string name, int size, Color? color)
    {
        var key = (name, size, color?.ToArgb() ?? 0);
        if (_bitmaps.TryGetValue(key, out var bmp)) return bmp;

        string text = Source(name);
        if (color is Color c)
            text = text.Replace("currentColor", $"#{c.R:X2}{c.G:X2}{c.B:X2}");

        var doc = SvgDocument.FromSvg<SvgDocument>(text);
        doc.Width = size;
        doc.Height = size;

        bmp = new Bitmap(size, size);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
            doc.Draw(g);
        }
        _bitmaps[key] = bmp;
        return bmp;
    }
}
