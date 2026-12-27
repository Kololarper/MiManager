using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml;
using WinRT;
using XiControl.Diagnostics;

namespace XiControl.WinUI.Helpers;

/// <summary>
/// Attaches a custom-tuned <see cref="DesktopAcrylicController"/> matching Windows 11's native
/// <c>Win+A</c> Quick Settings flyout and native Volume/Brightness OSD blur &amp; transparency recipe.
/// </summary>
public sealed class FluentAcrylicController : IDisposable
{
    private readonly Window _window;
    private DesktopAcrylicController? _controller;
    private SystemBackdropConfiguration? _config;
    private bool _isDark;
    private readonly bool _isOsd;
    private float _opacityScale = 1.0f;
    private bool _disposed;

    public FluentAcrylicController(Window window, bool isDark, bool keepActiveWhenUnfocused = true, bool isOsd = false)
    {
        _window = window;
        _isOsd = isOsd;
        if (!DesktopAcrylicController.IsSupported())
            return;

        try
        {
            _config = new SystemBackdropConfiguration
            {
                IsInputActive = true,
            };

            _controller = new DesktopAcrylicController
            {
                Kind = _isOsd ? DesktopAcrylicKind.Default : DesktopAcrylicKind.Base,
            };
            ApplyPalette(isDark);

            _controller.AddSystemBackdropTarget(_window.As<ICompositionSupportsSystemBackdrop>());
            _controller.SetSystemBackdropConfiguration(_config);

            if (!keepActiveWhenUnfocused)
            {
                _window.Activated += OnWindowActivated;
            }
        }
        catch (Exception ex)
        {
            AppLog.Ex("FluentAcrylicController", ex);
            DisposeController();
        }
    }

    public void SetTheme(bool isDark)
    {
        _isDark = isDark;
        if (_disposed || _controller is null || _config is null) return;
        ApplyPalette(isDark);
    }

    public void SetOpacityScale(double scale)
    {
        _opacityScale = (float)Math.Clamp(scale, 0.25, 1.0);
        if (_disposed || _controller is null || _config is null) return;
        ApplyPalette(_isDark);
    }

    private void ApplyPalette(bool isDark)
    {
        _isDark = isDark;
        if (_controller is null || _config is null) return;

        _config.Theme = isDark ? SystemBackdropTheme.Dark : SystemBackdropTheme.Light;

        if (isDark)
        {
            if (_isOsd)
            {
                // Substantial frosted dark OSD closer to native Windows 11 24H2 volume/brightness/lock OSDs
                _controller.TintColor = Windows.UI.Color.FromArgb(255, 32, 32, 34);
                _controller.TintOpacity = Math.Clamp(0.58f * _opacityScale + 0.16f, 0.38f, 0.82f);
                _controller.LuminosityOpacity = Math.Clamp(0.84f * _opacityScale + 0.10f, 0.56f, 0.96f);
                _controller.FallbackColor = Windows.UI.Color.FromArgb(255, 34, 34, 38);
            }
            else
            {
                // Microsoft WinUI 3 SystemControlTransientBackgroundBrush baseline (Dark)
                // Low TintOpacity + high LuminosityOpacity matches native Windows 11 Win+A frost.
                _controller.TintColor = Windows.UI.Color.FromArgb(255, 44, 44, 44);
                _controller.TintOpacity = Math.Clamp(0.15f * _opacityScale, 0.08f, 0.45f);
                _controller.LuminosityOpacity = Math.Clamp(0.96f * _opacityScale, 0.62f, 0.98f);
                _controller.FallbackColor = Windows.UI.Color.FromArgb(255, 32, 32, 32);
            }
        }
        else
        {
            if (_isOsd)
            {
                // Substantial frosted light OSD closer to native Windows 11 24H2 light acrylic
                _controller.TintColor = Windows.UI.Color.FromArgb(255, 248, 248, 250);
                _controller.TintOpacity = Math.Clamp(0.66f * _opacityScale + 0.16f, 0.44f, 0.86f);
                _controller.LuminosityOpacity = Math.Clamp(0.86f * _opacityScale + 0.08f, 0.60f, 0.96f);
                _controller.FallbackColor = Windows.UI.Color.FromArgb(255, 246, 246, 248);
            }
            else
            {
                // Microsoft WinUI 3 SystemControlTransientBackgroundBrush baseline (Light)
                // Zero TintOpacity + 0.85 LuminosityOpacity matches native Windows 11 Win+A frost.
                _controller.TintColor = Windows.UI.Color.FromArgb(255, 252, 252, 252);
                _controller.TintOpacity = 0.0f;
                _controller.LuminosityOpacity = Math.Clamp(0.85f * _opacityScale, 0.55f, 0.95f);
                _controller.FallbackColor = Windows.UI.Color.FromArgb(255, 243, 243, 243);
            }
        }
    }

    private void OnWindowActivated(object sender, WindowActivatedEventArgs args)
    {
        if (_config is not null)
            _config.IsInputActive = args.WindowActivationState != WindowActivationState.Deactivated;
    }

    private void DisposeController()
    {
        try { _controller?.Dispose(); } catch { /* ignore */ }
        _controller = null;
        _config = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _window.Activated -= OnWindowActivated;
        DisposeController();
    }
}
