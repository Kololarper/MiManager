using XiControl.Extensions;
using XiControl.Localization;

namespace XiControl.WinUI.Views.Settings;

/// <summary>
/// Live localized search index for the Settings window's Windows 11 <c>Find a setting</c> box.
/// Resolves across all 5 languages (EN, ES, FR, RU, ZH) and maps each match directly to its target route.
/// </summary>
public static class SettingsSearchIndex
{
    public sealed record SearchEntry(string PageKey, string TitleKey, string CategoryKey, string ExtraKeywords)
    {
        public string DisplayTitle => string.IsNullOrEmpty(TitleKey) ? "" : Resolve(TitleKey);
        public string DisplayCategory => string.IsNullOrEmpty(CategoryKey) ? "" : Resolve(CategoryKey);
        public string DisplayLabel => DisplayTitle;

        public override string ToString() => DisplayTitle;

        private static string Resolve(string key) =>
            key.StartsWith("ext.", StringComparison.Ordinal) ? ForkLoc.T(key) : Loc.T(key);
    }

    private static readonly SearchEntry[] Entries =
    [
        // Home
        new("home", "ext.nav.home", "ext.nav.home", "dashboard quick settings monitor overview customize"),

        // Power & Battery
        new("battery", "settings.battery.care", "settings.tab.battery", "battery care toggle limit protection"),
        new("battery", "settings.battery.care.limit", "settings.tab.battery", "charge threshold 80 70 60 care"),
        new("battery", "settings.travel.limit", "settings.tab.battery", "travel trip battery top up sound wav"),
        new("battery", "settings.charger.watts", "settings.tab.battery", "adapter wattage usb-c pd weak charger"),
        new("battery", "settings.battery.state", "settings.tab.battery", "health cycles capacity wear"),

        // Performance & Thermal & Energy Saver
        new("perf", "settings.perf.modes", "settings.tab.perf", "eco quiet balance auto turbo full speed"),
        new("perf", "settings.startmode", "settings.tab.perf", "startup restore pin power profiles ac battery"),
        new("perf", "settings.perf.winpower.sync", "settings.tab.perf", "windows power mode sync slider"),
        new("perf", "ext.perf.energysaver", "settings.tab.perf", "energy saver battery saver eco bidirectional sync"),
        new("perf", "settings.temp.sensor", "settings.tab.perf", "temperature thermal dptf sensor hottest"),
        new("perf", "settings.owl.feature", "settings.tab.perf", "owl keep awake sleep prevent"),

        // Display & Refresh Rate
        new("display", "settings.bright.cap", "settings.tab.display", "brightness cap limit max nits ac battery"),
        new("display", "settings.bright.auto", "settings.tab.display", "auto brightness als ambient sensor lux curve"),
        new("display", "settings.profile.brightness", "settings.tab.display", "remember brightness ac battery"),
        new("display", "settings.refresh.feature", "settings.tab.display", "refresh rate hz 60 90 120"),
        new("display", "settings.hz.auto", "settings.tab.display", "auto refresh rate ac battery switch cycle"),
        new("display", "settings.touchscreen.feature", "settings.tab.display", "touchscreen enable disable keep off"),

        // Touchpad
        new("touchpad", "settings.touchpad.feature", "settings.tab.touchpad", "touchpad enable disable keep off"),
        new("touchpad", "settings.touchpad.deadzone", "settings.tab.touchpad", "dead zone bottom palm rejection mm"),
        new("touchpad", "settings.touchpad.edges", "settings.tab.touchpad", "edge sliders brightness volume swap speed haptics activation key modifier ctrl shift alt"),
        new("touchpad", "settings.touchpad.haptics", "settings.tab.touchpad", "vibration force pressure sensitivity"),
        new("touchpad", "settings.touchpad.heavy.action", "settings.tab.touchpad", "heavy press hard press force click action"),
        new("touchpad", "ext.tp.pinch", "settings.tab.touchpad", "five finger pinch gesture screenshot capture"),

        // Keys & Shortcuts
        new("keys", "settings.keys.mi", "settings.tab.keys", "mi button single click double click hold"),
        new("keys", "settings.key.settings", "settings.tab.keys", "settings key hotkey windows quick settings win+a"),
        new("keys", "settings.key.ai", "settings.tab.keys", "ai button xiaoai shortcut"),
        new("keys", "settings.key.proj", "settings.tab.keys", "projection key display switch"),
        new("keys", "settings.key.copilot", "settings.tab.keys", "copilot key win+c"),

        // Personalization
        new("personalization", "settings.language", "ext.nav.personalization", "language english spanish french russian chinese"),
        new("personalization", "ext.settings.apptheme", "ext.nav.personalization", "theme dark light system mica window"),
        new("personalization", "ext.pers.flyouttheme", "ext.nav.personalization", "flyout theme quick settings osd acrylic"),
        new("personalization", "settings.traymetric", "ext.nav.personalization", "tray metric power cpu gpu npu ram temp icon"),
        new("personalization", "ext.qp.edit", "ext.nav.personalization", "quick settings layout customize modules reorder"),
        new("personalization", "ext.qp.mod.quickshare", "ext.nav.personalization", "quick share nearby share google samsung file transfer"),

        // Notifications & OSD
        new("osd", "settings.osd.position", "settings.tab.osd", "osd position bottom top center corner"),
        new("osd", "ext.osd.duration", "settings.tab.osd", "osd duration timeout fade seconds"),
        new("osd", "settings.osd.transparency", "settings.tab.osd", "osd transparency acrylic opacity"),
        new("osd", "ext.osd.locks", "settings.tab.osd", "caps lock num lock fn lock win key"),

        // System & Drivers
        new("system", "settings.autostart", "ext.nav.system", "autostart boot startup task scheduler"),
        new("system", "settings.startmenu", "ext.nav.system", "start menu shortcut"),
        new("system", "settings.log", "ext.nav.system", "diagnostic logging debug log.txt"),
        new("system", "ext.sys.reset.title", "ext.nav.system", "reset defaults clear settings"),
        new("system", "ext.sys.factory.title", "ext.nav.system", "factory reset wipe reinstall restore"),
        new("drivers", "settings.tab.drivers", "ext.nav.system", "drivers bios firmware oem services xiaomi"),

        // Developer Options & About
        new("developer", "ext.nav.developer", "ext.nav.developer", "developer console overrides debug simulation logs pre-release"),
        new("about", "settings.updates.check", "settings.tab.about", "automatic update check github release"),
        new("about", "ext.about.thirdparty", "settings.tab.about", "third party licenses notices mit fluent icons gpl"),
        new("about", "settings.tab.about", "settings.tab.about", "about mi manager version model bios serial license folder github oksion xicontrol"),
    ];

    public static IReadOnlyList<SearchEntry> Search(string query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return Array.Empty<SearchEntry>();

        string q = query.Trim();
        var ranked = new List<(int Score, SearchEntry Entry)>();

        foreach (var entry in Entries)
        {
            string title = entry.DisplayTitle;
            string cat = entry.DisplayCategory;

            if (title.StartsWith(q, StringComparison.OrdinalIgnoreCase))
                ranked.Add((0, entry));
            else if (title.Contains(q, StringComparison.OrdinalIgnoreCase))
                ranked.Add((1, entry));
            else if (cat.Contains(q, StringComparison.OrdinalIgnoreCase))
                ranked.Add((2, entry));
            else if (entry.ExtraKeywords.Contains(q, StringComparison.OrdinalIgnoreCase))
                ranked.Add((3, entry));
        }

        return [.. ranked.OrderBy(r => r.Score).ThenBy(r => r.Entry.DisplayTitle, StringComparer.CurrentCulture).Select(r => r.Entry).Take(8)];
    }
}
