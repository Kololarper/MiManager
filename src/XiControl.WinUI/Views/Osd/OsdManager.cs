using Microsoft.UI.Dispatching;
using XiControl.Extensions;
using XiControl.Localization;
using XiControl.Ui;
using XiControl.WinUI.Services;

namespace XiControl.WinUI.Views.Osd;

/// <summary>
/// Central coordinator for Mi Manager's unified OSD system.
/// Owns both <see cref="OsdOverlayWindow"/> (status pills, prominent OEM status cards, backlight slider)
/// and <see cref="EdgeLevelWindow"/> (Windows 11 brightness/volume horizontal slider) plus
/// <see cref="SystemOsdWatcher"/> (external keyboard Lock keys &amp; CoreAudio mic mute).
/// Enforces Quick Panel suppression, category gating, bottom/top collision prevention,
/// unified theme/settings sync, and echo deduplication between firmware WMI events and OS watchers.
/// </summary>
public sealed class OsdManager : IDisposable
{
    private const long EchoDedupeMs = 380;

    private readonly DeviceStateStore _store;
    private readonly UiPreferencesService _uiPrefs;
    private readonly Func<bool> _isQuickPanelVisible;
    private readonly OsdOverlayWindow _overlay;
    private readonly EdgeLevelWindow _edgeLevel;
    private readonly SystemOsdWatcher _watcher;

    private long _lastCapsTick;
    private long _lastNumTick;
    private long _lastMicTick;
    private bool _disposed;

    public OsdManager(
        DeviceStateStore store,
        UiPreferencesService uiPrefs,
        Func<bool> isQuickPanelVisible)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _uiPrefs = uiPrefs ?? throw new ArgumentNullException(nameof(uiPrefs));
        _isQuickPanelVisible = isQuickPanelVisible ?? (() => false);

        _overlay = new OsdOverlayWindow(store, uiPrefs);
        _edgeLevel = new EdgeLevelWindow(store, uiPrefs);

        _watcher = new SystemOsdWatcher(
            DispatcherQueue.GetForCurrentThread(),
            watchLocks: () => !_disposed && _uiPrefs.OsdExternalLockWatcher,
            watchMic: () => !_disposed && _uiPrefs.OsdExternalMicWatcher);
        _watcher.LockKeyChanged += OnExternalLockKey;
        _watcher.ScrollLockChanged += OnExternalScrollLock;
        _watcher.MicMuteChanged += OnExternalMicMute;
        _uiPrefs.Changed += OnUiPrefsChanged;
        _watcher.Start();
    }

    private void OnUiPrefsChanged(UiPreferencesSnapshot _)
    {
        if (!_disposed)
            _watcher.Sync();
    }

    public void ShowOsd(OsdKind kind, string title, string? subtitle = null, ChargeBadge badge = ChargeBadge.None, bool force = false)
    {
        if (_disposed) return;

        // Track firmware/backend triggers so SystemOsdWatcher never double-flashes the same press
        long now = Environment.TickCount64;
        if (kind is OsdKind.CapsLockOn or OsdKind.CapsLockOff) _lastCapsTick = now;
        else if (kind is OsdKind.NumLockOn or OsdKind.NumLockOff) _lastNumTick = now;
        else if (kind is OsdKind.MicOn or OsdKind.MicOff) _lastMicTick = now;

        if (!force && _isQuickPanelVisible())
            return;

        var spec = OsdPresentation.Describe(kind, subtitle);
        if (!force && !_uiPrefs.IsOsdCategoryEnabled(OsdPresentation.CategoryId(spec.Category)))
            return;

        var targetPos = _store.Current.Config.OsdPosition;

        // Collision prevention: never stack overlay & slider at the same anchor
        if (_edgeLevel.IsVisible && (targetPos == _edgeLevel.CurrentAnchorPosition || (OsdPresentation.IsTopRow(targetPos) && _edgeLevel.CurrentAnchorPosition == OsdPosition.Top) || (OsdPresentation.IsBottomRow(targetPos) && _edgeLevel.CurrentAnchorPosition == OsdPosition.Bottom)))
            _edgeLevel.DismissImmediate();

        _overlay.Flash(kind, title, subtitle, badge);
    }

    public void ShowEdgeLevel(EdgeLevel kind, int levelPercent)
    {
        if (_disposed) return;
        if (_isQuickPanelVisible()) return;
        if (!_uiPrefs.IsOsdCategoryEnabled(OsdPresentation.CategoryId(OsdCategory.Levels))) return;

        var sliderPos = ResolveSliderAnchorPosition(_store.Current.Config.OsdPosition);
        if (_overlay.IsShowing && (_overlay.CurrentAnchorPosition == sliderPos || (OsdPresentation.IsTopRow(_overlay.CurrentAnchorPosition) && sliderPos == OsdPosition.Top) || (OsdPresentation.IsBottomRow(_overlay.CurrentAnchorPosition) && sliderPos == OsdPosition.Bottom)))
            _overlay.DismissImmediate();

        _edgeLevel.ShowLevel(kind, levelPercent);
    }

    public void HideEdgeLevelElsewhere(EdgeLevel kind, int levelPercent)
    {
        if (_disposed) return;
        _edgeLevel.Elsewhere(kind, levelPercent);
    }

    public void PreviewSlider(EdgeLevel kind, int levelPercent)
    {
        if (_disposed) return;
        var sliderPos = ResolveSliderAnchorPosition(_store.Current.Config.OsdPosition);
        if (_overlay.IsShowing && (_overlay.CurrentAnchorPosition == sliderPos || (OsdPresentation.IsTopRow(_overlay.CurrentAnchorPosition) && sliderPos == OsdPosition.Top) || (OsdPresentation.IsBottomRow(_overlay.CurrentAnchorPosition) && sliderPos == OsdPosition.Bottom)))
            _overlay.DismissImmediate();
        _edgeLevel.ShowLevel(kind, levelPercent);
    }

    public void PreviewScrollLock(bool isOn)
    {
        if (_disposed) return;
        var targetPos = _store.Current.Config.OsdPosition;
        if (_edgeLevel.IsVisible && (targetPos == _edgeLevel.CurrentAnchorPosition || (OsdPresentation.IsTopRow(targetPos) && _edgeLevel.CurrentAnchorPosition == OsdPosition.Top) || (OsdPresentation.IsBottomRow(targetPos) && _edgeLevel.CurrentAnchorPosition == OsdPosition.Bottom)))
            _edgeLevel.DismissImmediate();
        _overlay.FlashSpecial(
            isOn ? OsdSpecialKind.ScrollLockOn : OsdSpecialKind.ScrollLockOff,
            "Scroll Lock",
            isOn ? Loc.T("osd.on") : Loc.T("osd.off"));
    }

    public void ApplySettings()
    {
        if (_disposed) return;
        _overlay.ApplySettings();
        _edgeLevel.ApplySettings();
        _watcher.Sync();
    }

    public void ApplyTheme()
    {
        if (_disposed) return;
        _overlay.ApplyTheme();
        _edgeLevel.ApplyTheme();
    }

    public void SyncPreferences()
    {
        if (_disposed) return;
        _watcher.Sync();
    }

    public void CloseForShutdown()
    {
        if (_disposed) return;
        _disposed = true;
        _uiPrefs.Changed -= OnUiPrefsChanged;
        _watcher.LockKeyChanged -= OnExternalLockKey;
        _watcher.ScrollLockChanged -= OnExternalScrollLock;
        _watcher.MicMuteChanged -= OnExternalMicMute;
        _watcher.Dispose();
        _overlay.CloseForShutdown();
        _edgeLevel.CloseForShutdown();
    }

    public void Dispose() => CloseForShutdown();

    private void OnExternalLockKey(LockOsd key, bool isOn)
    {
        if (_disposed || _isQuickPanelVisible()) return;
        if (_store.Current.Config.HiddenLockOsds.Contains(key)) return;
        if (!_uiPrefs.IsOsdCategoryEnabled(OsdPresentation.CategoryId(OsdCategory.Locks))) return;

        long now = Environment.TickCount64;
        if (key == LockOsd.CapsLock && now - _lastCapsTick < EchoDedupeMs) return;
        if (key == LockOsd.NumLock && now - _lastNumTick < EchoDedupeMs) return;

        var kind = key switch
        {
            LockOsd.CapsLock => isOn ? OsdKind.CapsLockOn : OsdKind.CapsLockOff,
            LockOsd.NumLock => isOn ? OsdKind.NumLockOn : OsdKind.NumLockOff,
            _ => isOn ? OsdKind.CapsLockOn : OsdKind.CapsLockOff,
        };
        string title = Loc.T(key == LockOsd.CapsLock ? "osd.capslock" : "osd.numlock");
        string sub = Loc.T(isOn ? "osd.on" : "osd.off");
        ShowOsd(kind, title, sub);
    }

    private void OnExternalScrollLock(bool isOn)
    {
        if (_disposed || _isQuickPanelVisible()) return;
        if (!_uiPrefs.OsdScrollLockEnabled) return;
        if (!_uiPrefs.IsOsdCategoryEnabled(OsdPresentation.CategoryId(OsdCategory.Locks))) return;

        PreviewScrollLock(isOn);
    }

    private void OnExternalMicMute(bool muted)
    {
        if (_disposed || _isQuickPanelVisible()) return;
        if (!_uiPrefs.IsOsdCategoryEnabled(OsdPresentation.CategoryId(OsdCategory.Toggles))) return;
        if (Environment.TickCount64 - _lastMicTick < EchoDedupeMs) return;

        ShowOsd(muted ? OsdKind.MicOff : OsdKind.MicOn, Loc.T(muted ? "osd.mic.off" : "osd.mic.on"));
    }

    internal static OsdPosition ResolveSliderAnchorPosition(OsdPosition globalPos) => globalPos switch
    {
        OsdPosition.TopLeft or OsdPosition.Top or OsdPosition.TopRight => OsdPosition.Top,
        OsdPosition.Center => OsdPosition.Center,
        _ => OsdPosition.Bottom,
    };
}
