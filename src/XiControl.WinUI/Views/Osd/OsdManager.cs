using Microsoft.UI.Dispatching;
using XiControl.Extensions;
using XiControl.Localization;
using XiControl.Ui;
using XiControl.WinUI.Services;

namespace XiControl.WinUI.Views.Osd;

/// <summary>
/// Central coordinator for Mi Manager's single centered dark translucent OSD.
/// Respects the master <c>OsdEnabled</c> switch and individual per-type switches.
/// Brightness &amp; Volume OSDs are intentionally disabled.
/// </summary>
public sealed class OsdManager : IDisposable
{
    private const long EchoDedupeMs = 380;

    private readonly DeviceStateStore _store;
    private readonly UiPreferencesService _uiPrefs;
    private readonly Func<bool> _isQuickPanelVisible;
    private readonly OsdOverlayWindow _overlay;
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

        _watcher = new SystemOsdWatcher(
            DispatcherQueue.GetForCurrentThread(),
            watchLocks: () => !_disposed && _uiPrefs.OsdEnabled &&
                              (_uiPrefs.IsOsdCategoryEnabled(OsdPresentation.IdCapsLock) ||
                               _uiPrefs.IsOsdCategoryEnabled(OsdPresentation.IdNumLock) ||
                               _uiPrefs.IsOsdCategoryEnabled(OsdPresentation.IdScrollLock)),
            watchMic: () => !_disposed && _uiPrefs.OsdEnabled &&
                            _uiPrefs.IsOsdCategoryEnabled(OsdPresentation.IdMic));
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

        long now = Environment.TickCount64;
        if (kind is OsdKind.CapsLockOn or OsdKind.CapsLockOff) _lastCapsTick = now;
        else if (kind is OsdKind.NumLockOn or OsdKind.NumLockOff) _lastNumTick = now;
        else if (kind is OsdKind.MicOn or OsdKind.MicOff) _lastMicTick = now;

        if (!force && (!_uiPrefs.OsdEnabled || _isQuickPanelVisible()))
            return;

        var spec = OsdPresentation.Describe(kind, subtitle);
        if (!force && !_uiPrefs.IsOsdCategoryEnabled(spec.ToggleId))
            return;

        _overlay.Flash(kind, title, subtitle, badge);
    }

    // Brightness & Volume OSDs are intentionally removed/disabled.
    public void ShowEdgeLevel(EdgeLevel kind, int levelPercent) { _ = kind; _ = levelPercent; }

    public void HideEdgeLevelElsewhere(EdgeLevel kind, int levelPercent) { _ = kind; _ = levelPercent; }

    public void PreviewSlider(EdgeLevel kind, int levelPercent) { _ = kind; _ = levelPercent; }

    public void PreviewScrollLock(bool isOn)
    {
        if (_disposed) return;
        _overlay.FlashSpecial(
            isOn ? OsdSpecialKind.ScrollLockOn : OsdSpecialKind.ScrollLockOff,
            "Scroll Lock",
            isOn ? Loc.T("osd.on") : Loc.T("osd.off"));
    }

    public void ApplySettings()
    {
        if (_disposed) return;
        _watcher.Sync();
    }

    public void ApplyTheme() { /* always dark translucent */ }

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
    }

    public void Dispose() => CloseForShutdown();

    private void OnExternalLockKey(LockOsd key, bool isOn)
    {
        if (_disposed || !_uiPrefs.OsdEnabled || _isQuickPanelVisible()) return;
        if (_store.Current.Config.HiddenLockOsds.Contains(key)) return;

        string toggleId = key == LockOsd.CapsLock ? OsdPresentation.IdCapsLock : OsdPresentation.IdNumLock;
        if (!_uiPrefs.IsOsdCategoryEnabled(toggleId)) return;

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
        if (_disposed || !_uiPrefs.OsdEnabled || _isQuickPanelVisible()) return;
        if (!_uiPrefs.IsOsdCategoryEnabled(OsdPresentation.IdScrollLock)) return;

        PreviewScrollLock(isOn);
    }

    private void OnExternalMicMute(bool muted)
    {
        if (_disposed || !_uiPrefs.OsdEnabled || _isQuickPanelVisible()) return;
        if (!_uiPrefs.IsOsdCategoryEnabled(OsdPresentation.IdMic)) return;
        if (Environment.TickCount64 - _lastMicTick < EchoDedupeMs) return;

        ShowOsd(muted ? OsdKind.MicOff : OsdKind.MicOn, Loc.T(muted ? "osd.mic.off" : "osd.mic.on"));
    }
}
