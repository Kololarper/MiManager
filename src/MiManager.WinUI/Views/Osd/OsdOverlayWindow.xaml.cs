using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Svg;
using MiManager.Extensions;
using MiManager.Ui;
using MiManager.WinUI.Helpers;
using MiManager.WinUI.Services;

namespace MiManager.WinUI.Views.Osd;

/// <summary>
/// Single dark translucent OSD rendered onto a pure Win32 per-pixel alpha layered window
/// (<c>WS_EX_LAYERED</c> + <c>UpdateLayeredWindow</c>):
/// - Zero blur: crisp see-through translucent black-ish rounded square (<c>rgba(16, 16, 20, 158)</c>).
/// - Zero double-corner artifacts: no DWM rounding, no opaque WinUI swapchain backing.
/// - Fully opaque pure white (<c>#FFFFFF</c>) glyphs loaded directly from editable <c>Assets\Osd\*.svg</c> files.
/// - Instant spawn (<c>0 ms</c>, alpha 255, no fade-in/slide/pop) → hold → smooth fade-out.
/// Keeps this WinUI <see cref="Window"/> constructed (never shown) so WinUI's dispatcher stays warm.
/// </summary>
public sealed partial class OsdOverlayWindow : Window
{
    private const double VerticalAnchorFraction = 0.68;
    private const byte BackgroundAlpha = 158; // ~62% translucent black-ish (no blur, see-through)
    private const string LayerClassName = "MiManagerLayeredOsd";

    private readonly DispatcherTimer _holdTimer = new();
    private readonly DispatcherTimer _fadeTimer = new();
    private readonly Dictionary<(OsdGlyphs.CustomGlyph Glyph, int SizePx), Bitmap> _svgCache = new();

    private nint _layeredHwnd;
    private bool _classRegistered;
    private bool _isShowing;
    private bool _allowClose;
    private int _animSeq;
    private long _fadeStartTick;
    private int _lastX;
    private int _lastY;
    private int _lastW;
    private int _lastH;
    private Bitmap? _currentBitmap;

    public bool IsShowing => _isShowing;

    public OsdOverlayWindow(DeviceStateStore store, UiPreferencesService uiPrefs)
    {
        _ = store;
        _ = uiPrefs;
        InitializeComponent();

        // Ensure WinUI keep-alive window is never accidentally shown
        var appWin = WindowInterop.GetAppWindow(this);
        appWin.IsShownInSwitchers = false;
        appWin.Closing += (_, e) =>
        {
            if (_allowClose) return;
            e.Cancel = true;
            appWin.Hide();
        };

        EnsureLayeredWindow();

        _holdTimer.Interval = TimeSpan.FromMilliseconds(OsdPresentation.HoldDurationMs);
        _holdTimer.Tick += (_, _) =>
        {
            _holdTimer.Stop();
            BeginFadeOut();
        };

        _fadeTimer.Interval = TimeSpan.FromMilliseconds(16); // ~60 fps smooth alpha fade-out
        _fadeTimer.Tick += OnFadeTick;
    }

    public void ApplySettings() { }
    public void ApplyTheme() { }

    public void Flash(OsdKind kind, string title, string? subtitle = null, ChargeBadge badge = ChargeBadge.None)
    {
        var spec = OsdPresentation.Describe(kind, subtitle, badge, title);
        string label = OsdPresentation.FormatConciseLabel(kind, title, subtitle, badge);
        ShowSpec(spec, label);
    }

    public void FlashSpecial(OsdSpecialKind special, string title, string? subtitle = null)
    {
        var spec = OsdPresentation.DescribeSpecial(special);
        string label = string.IsNullOrWhiteSpace(subtitle) ? title.Trim() : $"{title.Trim()} {subtitle.Trim()}";
        ShowSpec(spec, label);
    }

    public void DismissImmediate()
    {
        _holdTimer.Stop();
        _fadeTimer.Stop();
        ++_animSeq;
        if (_layeredHwnd != 0)
            ShowWindow(_layeredHwnd, SW_HIDE);
        _isShowing = false;
    }

    private void ShowSpec(OsdVisualSpec spec, string label)
    {
        EnsureLayeredWindow();
        if (_layeredHwnd == 0) return;

        ++_animSeq;
        _fadeTimer.Stop();

        var b = WindowInterop.GetOsdMonitorBounds("active");
        double scale = b.Scale > 0 ? b.Scale : 1.0;
        int wPx = (int)Math.Round(OsdPresentation.SquareSizeDip * scale);
        int hPx = (int)Math.Round(OsdPresentation.SquareSizeDip * scale);
        int x = b.WorkArea.Left + (b.WorkArea.Width - wPx) / 2;
        int y = b.WorkArea.Top + (int)Math.Round((b.WorkArea.Height - hPx) * VerticalAnchorFraction);

        var oldBmp = _currentBitmap;
        _currentBitmap = RenderOsdBitmap(spec, label, wPx, hPx, scale);
        oldBmp?.Dispose();

        _lastX = x;
        _lastY = y;
        _lastW = wPx;
        _lastH = hPx;

        // Instant spawn: push full-opacity (sourceConstantAlpha = 255) bitmap immediately, zero fade-in / slide / pop
        PushLayeredBitmap(_currentBitmap, x, y, 255);
        SetWindowPos(_layeredHwnd, HWND_TOPMOST, x, y, wPx, hPx,
            SWP_NOACTIVATE | SWP_SHOWWINDOW);
        _isShowing = true;

        _holdTimer.Stop();
        _holdTimer.Start();
    }

    private void BeginFadeOut()
    {
        if (!_isShowing || _currentBitmap is null || _layeredHwnd == 0) return;
        _fadeStartTick = Environment.TickCount64;
        _fadeTimer.Start();
    }

    private void OnFadeTick(object? sender, object e)
    {
        if (!_isShowing || _currentBitmap is null || _layeredHwnd == 0)
        {
            _fadeTimer.Stop();
            return;
        }

        double elapsed = Environment.TickCount64 - _fadeStartTick;
        double t = Math.Clamp(elapsed / OsdPresentation.FadeOutMs, 0.0, 1.0);
        double remaining = 1.0 - t;
        byte alpha = (byte)Math.Clamp(Math.Round(255.0 * remaining), 0, 255);

        if (t >= 1.0 || alpha == 0)
        {
            _fadeTimer.Stop();
            ShowWindow(_layeredHwnd, SW_HIDE);
            _isShowing = false;
            return;
        }

        PushLayeredBitmap(_currentBitmap, _lastX, _lastY, alpha);
    }

    private Bitmap RenderOsdBitmap(OsdVisualSpec spec, string label, int wPx, int hPx, double scale)
    {
        var bmp = new Bitmap(wPx, hPx, PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.Clear(Color.Transparent);

        float s = (float)scale;
        float radius = (float)OsdPresentation.SquareCornerRadiusDip * s;

        // Translucent black-ish rounded square (ZERO blur, ZERO border stroke)
        using (var bgPath = CreateRoundedRect(0.5f, 0.5f, wPx - 1f, hPx - 1f, radius))
        using (var bgBrush = new SolidBrush(Color.FromArgb(BackgroundAlpha, 16, 16, 20)))
        {
            g.FillPath(bgBrush, bgPath);
        }

        // Everything inside is 100% opaque pure white (#FFFFFF)
        if (spec.IconOnly && spec.CustomGlyph != OsdGlyphs.CustomGlyph.None)
        {
            int sizePx = Math.Max(16, (int)Math.Round(84f * s));
            if (GetSvgBitmap(spec.CustomGlyph, sizePx) is { } svgBmp)
                g.DrawImage(svgBmp, (wPx - sizePx) / 2f, (hPx - sizePx) / 2f, sizePx, sizePx);
            return bmp;
        }

        bool hasBar = spec.IsSlider;
        bool hasLabel = !hasBar && !string.IsNullOrWhiteSpace(label);
        float iconCenterY = (hasBar || hasLabel) ? hPx * 0.40f : hPx * 0.50f;
        int iconPx = Math.Max(16, (int)Math.Round(72f * s));

        if (spec.CustomGlyph != OsdGlyphs.CustomGlyph.None && GetSvgBitmap(spec.CustomGlyph, iconPx) is { } iconBmp)
        {
            g.DrawImage(iconBmp, (wPx - iconPx) / 2f, iconCenterY - iconPx / 2f, iconPx, iconPx);
        }
        else
        {
            using var iconFont = new Font("Segoe Fluent Icons", 46f * s, FontStyle.Regular, GraphicsUnit.Pixel);
            using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString(spec.Glyph, iconFont, Brushes.White, new PointF(wPx / 2f, iconCenterY), sf);
        }

        if (hasBar)
        {
            float barW = (float)OsdPresentation.SquareBarWidthDip * s;
            float barH = (float)OsdPresentation.SquareBarHeightDip * s;
            float barX = (wPx - barW) / 2f;
            float barY = hPx * 0.76f - barH / 2f;
            float barR = barH / 2f;

            using (var trackPath = CreateRoundedRect(barX, barY, barW, barH, barR))
            using (var trackBrush = new SolidBrush(Color.FromArgb(72, 255, 255, 255)))
            {
                g.FillPath(trackBrush, trackPath);
            }

            double pct = Math.Clamp((spec.SliderPercent ?? 0) / 100.0, 0.0, 1.0);
            float fillW = (float)(barW * pct);
            if (fillW > 0.5f)
            {
                float drawW = Math.Max(fillW, barH);
                using var fillPath = CreateRoundedRect(barX, barY, Math.Min(drawW, barW), barH, barR);
                g.FillPath(Brushes.White, fillPath);
            }
        }
        else if (hasLabel)
        {
            using var textFont = new Font("Segoe UI Semibold", 15.5f * s, FontStyle.Regular, GraphicsUnit.Pixel);
            using var sf = new StringFormat
            {
                Alignment = StringAlignment.Center,
                LineAlignment = StringAlignment.Center,
                Trimming = StringTrimming.EllipsisCharacter,
            };
            var textRect = new RectangleF(12f * s, hPx * 0.62f, wPx - 24f * s, hPx * 0.30f);
            g.DrawString(label, textFont, Brushes.White, textRect, sf);
        }

        return bmp;
    }

    private Bitmap? GetSvgBitmap(OsdGlyphs.CustomGlyph glyph, int sizePx)
    {
        var key = (glyph, sizePx);
        if (_svgCache.TryGetValue(key, out var cached))
            return cached;

        string? fileName = OsdGlyphs.GetAssetFileName(glyph);
        if (string.IsNullOrEmpty(fileName))
            return null;

        string path = Path.Combine(AppContext.BaseDirectory, "Assets", "Osd", fileName);
        if (!File.Exists(path))
            return null;

        try
        {
            var doc = SvgDocument.Open(path);
            doc.Width = sizePx;
            doc.Height = sizePx;
            var rendered = doc.Draw(sizePx, sizePx);
            _svgCache[key] = rendered;
            return rendered;
        }
        catch
        {
            return null;
        }
    }

    private static GraphicsPath CreateRoundedRect(float x, float y, float w, float h, float r)
    {
        float d = Math.Min(r * 2f, Math.Min(w, h));
        var path = new GraphicsPath();
        path.AddArc(x, y, d, d, 180f, 90f);
        path.AddArc(x + w - d, y, d, d, 270f, 90f);
        path.AddArc(x + w - d, y + h - d, d, d, 0f, 90f);
        path.AddArc(x, y + h - d, d, d, 90f, 90f);
        path.CloseFigure();
        return path;
    }

    private void PushLayeredBitmap(Bitmap bmp, int x, int y, byte sourceAlpha)
    {
        nint screenDc = GetDC(0);
        nint memDc = CreateCompatibleDC(screenDc);
        nint hBitmap = bmp.GetHbitmap(Color.FromArgb(0));
        nint oldBmp = SelectObject(memDc, hBitmap);
        try
        {
            var ptSrc = new POINT { x = 0, y = 0 };
            var ptDst = new POINT { x = x, y = y };
            var size = new SIZE { cx = bmp.Width, cy = bmp.Height };
            var blend = new BLENDFUNCTION
            {
                BlendOp = AC_SRC_OVER,
                BlendFlags = 0,
                SourceConstantAlpha = sourceAlpha,
                AlphaFormat = AC_SRC_ALPHA,
            };
            _ = UpdateLayeredWindow(_layeredHwnd, screenDc, ref ptDst, ref size, memDc, ref ptSrc, 0, ref blend, ULW_ALPHA);
        }
        finally
        {
            SelectObject(memDc, oldBmp);
            DeleteObject(hBitmap);
            DeleteDC(memDc);
            ReleaseDC(0, screenDc);
        }
    }

    private void EnsureLayeredWindow()
    {
        if (_layeredHwnd != 0) return;

        nint hInstance = GetModuleHandleW(null);
        if (!_classRegistered)
        {
            var wc = new WNDCLASSEXW
            {
                cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
                lpfnWndProc = DefWindowProcPtr,
                hInstance = hInstance,
                lpszClassName = LayerClassName,
            };
            RegisterClassExW(ref wc);
            _classRegistered = true;
        }

        _layeredHwnd = CreateWindowExW(
            WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE,
            LayerClassName,
            "",
            WS_POPUP,
            0, 0, 1, 1,
            0, 0, hInstance, 0);
    }

    public void CloseForShutdown()
    {
        _allowClose = true;
        _holdTimer.Stop();
        _fadeTimer.Stop();
        _currentBitmap?.Dispose();
        _currentBitmap = null;
        foreach (var b in _svgCache.Values)
            b.Dispose();
        _svgCache.Clear();
        if (_layeredHwnd != 0)
        {
            DestroyWindow(_layeredHwnd);
            _layeredHwnd = 0;
        }
        Close();
    }

    private static readonly nint DefWindowProcPtr = GetProcAddress(GetModuleHandleW("user32.dll"), "DefWindowProcW");
    private static readonly nint HWND_TOPMOST = -1;

    private const uint WS_POPUP = 0x80000000;
    private const uint WS_EX_TOPMOST = 0x00000008;
    private const uint WS_EX_TRANSPARENT = 0x00000020;
    private const uint WS_EX_TOOLWINDOW = 0x00000080;
    private const uint WS_EX_LAYERED = 0x00080000;
    private const uint WS_EX_NOACTIVATE = 0x08000000;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;
    private const int SW_HIDE = 0;
    private const byte AC_SRC_OVER = 0x00;
    private const byte AC_SRC_ALPHA = 0x01;
    private const uint ULW_ALPHA = 0x00000002;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int x; public int y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct SIZE { public int cx; public int cy; }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct BLENDFUNCTION
    {
        public byte BlendOp;
        public byte BlendFlags;
        public byte SourceConstantAlpha;
        public byte AlphaFormat;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEXW
    {
        public uint cbSize;
        public uint style;
        public nint lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public nint hInstance;
        public nint hIcon;
        public nint hCursor;
        public nint hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public nint hIconSm;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandleW(string? lpModuleName);

    [DllImport("kernel32.dll", CharSet = CharSet.Ansi)]
    private static extern nint GetProcAddress(nint hModule, string lpProcName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern ushort RegisterClassExW(ref WNDCLASSEXW lpwcx);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint CreateWindowExW(
        uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle,
        int x, int y, int nWidth, int nHeight,
        nint hWndParent, nint hMenu, nint hInstance, nint lpParam);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(nint hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(nint hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint hWnd, nint hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern bool UpdateLayeredWindow(
        nint hwnd, nint hdcDst, ref POINT pptDst, ref SIZE psize,
        nint hdcSrc, ref POINT pptSrc, uint crKey, ref BLENDFUNCTION pblend, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern nint GetDC(nint hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(nint hWnd, nint hDC);

    [DllImport("gdi32.dll")]
    private static extern nint CreateCompatibleDC(nint hdc);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(nint hdc);

    [DllImport("gdi32.dll")]
    private static extern nint SelectObject(nint hdc, nint h);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(nint ho);
}
