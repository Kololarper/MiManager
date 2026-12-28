using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using XiControl.Diagnostics;
using XiControl.SystemIntegration;
using XiControl.Ui;
using XiControl.WinUI.Controls;
using XiControl.WinUI.Helpers;
using XiControl.WinUI.Services;

namespace XiControl.WinUI.Views.Developer.Pages;

internal static class DevSimulatorsPage
{
    public static UIElement Build(SettingsContext ctx)
    {
        var allKinds = Enum.GetValues<OsdKind>();
        var stack = Win11Ui.CreatePageStack(
            "Simulators",
            $"Preview all {allKinds.Length} OsdKind overlays, slider bars, Scroll Lock, native dialogs, and UI states. Nothing here modifies hardware or saved settings.");

        var previewHost = new ContentControl
        {
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = Win11Ui.Note("Select a simulation below to preview it here.", InfoBarSeverity.Informational),
        };
        void ShowPreview(string label, UIElement el)
        {
            previewHost.Content = el;
            DiagnosticLogBuffer.Shared.Record("UISimulation", label, "OK");
        }
        stack.Children.Add(previewHost);

        // 1. Complete OSD Overlay Tester (all enum values)
        stack.Children.Add(Win11Ui.SectionHeader($"OSD overlay tester ({allKinds.Length} kinds + sliders)"));
        var osdCombo = new ComboBox { MinWidth = 176, VerticalAlignment = VerticalAlignment.Center };
        foreach (var k in allKinds) osdCombo.Items.Add(k.ToString());
        osdCombo.SelectedIndex = 0;

        var subtitleBox = new TextBox { PlaceholderText = "Subtitle (optional)", MinWidth = 160, VerticalAlignment = VerticalAlignment.Center };
        var flashBtn = new Button { Content = "Flash OSD", Style = DevUi.TryGetAccentButtonStyle(), VerticalAlignment = VerticalAlignment.Center };
        flashBtn.Click += (_, _) =>
        {
            if (osdCombo.SelectedIndex < 0) return;
            var kind = allKinds[osdCombo.SelectedIndex];
            string sub = string.IsNullOrWhiteSpace(subtitleBox.Text) ? "Simulated OSD" : subtitleBox.Text.Trim();
            ctx.Navigator.FlashSimulatedOsd(kind, kind.ToString(), sub);
            ShowPreview($"OSD({kind})", Win11Ui.Note($"[SIMULATED] Flashed live OSD overlay: {kind}", InfoBarSeverity.Success));
        };
        var osdRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { osdCombo, subtitleBox, flashBtn },
        };
        stack.Children.Add(Win11Ui.Card("Flash live OSD", "Triggers the real Windows 11 OSD window for any OsdKind enum value.", osdRow, FluentRegularIcon.Play));

        var extraRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        var brightBtn = new Button { Content = "Brightness (72%)" };
        brightBtn.Click += (_, _) =>
        {
            ctx.Navigator.PreviewSliderOsd(EdgeLevel.Brightness, 72);
            ShowPreview("Slider(Brightness, 72)", Win11Ui.Note("[SIMULATED] Flashed Brightness horizontal slider OSD (72%).", InfoBarSeverity.Success));
        };
        var volBtn = new Button { Content = "Volume (46%)" };
        volBtn.Click += (_, _) =>
        {
            ctx.Navigator.PreviewSliderOsd(EdgeLevel.Volume, 46);
            ShowPreview("Slider(Volume, 46)", Win11Ui.Note("[SIMULATED] Flashed Volume horizontal slider OSD (46%).", InfoBarSeverity.Success));
        };
        var scrollOnBtn = new Button { Content = "Scroll Lock ON" };
        scrollOnBtn.Click += (_, _) =>
        {
            ctx.Navigator.PreviewScrollLockOsd(true);
            ShowPreview("ScrollLock(true)", Win11Ui.Note("[SIMULATED] Flashed Scroll Lock ON status card.", InfoBarSeverity.Success));
        };
        var scrollOffBtn = new Button { Content = "Scroll Lock OFF" };
        scrollOffBtn.Click += (_, _) =>
        {
            ctx.Navigator.PreviewScrollLockOsd(false);
            ShowPreview("ScrollLock(false)", Win11Ui.Note("[SIMULATED] Flashed Scroll Lock OFF status card.", InfoBarSeverity.Success));
        };
        extraRow.Children.Add(brightBtn);
        extraRow.Children.Add(volBtn);
        extraRow.Children.Add(scrollOnBtn);
        extraRow.Children.Add(scrollOffBtn);
        stack.Children.Add(Win11Ui.Card("Sliders & Scroll Lock", "Preview the 234×58 horizontal slider bar and standalone Scroll Lock status card.", extraRow, FluentRegularIcon.SlideSize));

        // 2. Real ContentDialog Previews
        stack.Children.Add(Win11Ui.SectionHeader("Native ContentDialog previews"));
        var dlgRow = new Grid { ColumnSpacing = 8 };
        for (int i = 0; i < 3; i++) dlgRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        void AddDialogBtn(int col, string label, Func<ContentDialog?> makeDialog)
        {
            var b = new Button { Content = label, HorizontalAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(12, 8, 12, 8) };
            b.Click += (_, _) =>
            {
                if (stack.XamlRoot is null) return;
                var d = makeDialog();
                if (d is null) return;
                d.XamlRoot = stack.XamlRoot;
                d.RequestedTheme = stack.ActualTheme;
                DiagnosticLogBuffer.Shared.Record("UISimulation", $"Dialog({label})", "OK");
                _ = d.ShowAsync();
            };
            Grid.SetColumn(b, col);
            dlgRow.Children.Add(b);
        }

        AddDialogBtn(0, "Unsupported model", () => new ContentDialog
        {
            Title = "Model not supported",
            Content = "[SIMULATED]\n\nMi Manager requires a Xiaomi or Redmi laptop with the Bitland MiCommonInterface WMI interface (root/wmi).",
            CloseButtonText = "Close",
            DefaultButton = ContentDialogButton.Close,
        });
        AddDialogBtn(1, "Charge limit rejected", () => new ContentDialog
        {
            Title = "Charge limit not supported",
            Content = "[SIMULATED]\n\nYour laptop's firmware rejected 50%. Battery Care stayed at 80%.",
            CloseButtonText = "OK",
            DefaultButton = ContentDialogButton.Close,
        });
        AddDialogBtn(2, "Clean install warning", () => new ContentDialog
        {
            Title = "Incompatible configuration detected",
            Content = "[SIMULATED]\n\nExisting settings come from an older or unrecognized fork. Continuing will back up the old files and perform a clean install.",
            PrimaryButtonText = "Accept clean install",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        });
        stack.Children.Add(dlgRow);

        // 3. Inline UI State Simulations
        stack.Children.Add(Win11Ui.SectionHeader("UI state simulations"));
        var grid = new Grid { ColumnSpacing = 8, RowSpacing = 8 };
        for (int c = 0; c < 3; c++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        (string Label, Action Run)[] sims =
        [
            ("Unsupported feature", () =>
                ShowPreview("UnsupportedFeature", Win11Ui.Note("[SIMULATED] Feature unavailable: Not supported by firmware.", InfoBarSeverity.Informational))),
            ("Hardware error", () =>
                ShowPreview("HardwareError", Win11Ui.Note("[SIMULATED] Hardware communication failed while querying MIFS.", InfoBarSeverity.Error))),
            ("Low battery", () =>
                ShowPreview("LowBattery", Win11Ui.Note("[SIMULATED] Low battery (12%). Plug in your charger or enable Eco Mode.", InfoBarSeverity.Warning))),
            ("Important rec (red)", () =>
            {
                var dot = new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(5), Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xD1, 0x34, 0x38)), VerticalAlignment = VerticalAlignment.Center };
                ShowPreview("ImportantRecommendation", Win11Ui.Card("[SIMULATED] Important recommendation", "Battery Care is recommended for frequently plugged-in laptops.", dot, FluentRegularIcon.BatteryWarning));
            }),
            ("Info rec (yellow)", () =>
            {
                var dot = new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(5), Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xE0, 0xA8, 0x00)), VerticalAlignment = VerticalAlignment.Center };
                ShowPreview("InfoRecommendation", Win11Ui.Card("[SIMULATED] Informational recommendation", "Customize Quick Settings modules to match your workflow.", dot, FluentRegularIcon.Lightbulb));
            }),
            ("Manual override", () =>
                ShowPreview("ManualOverride", Win11Ui.Card("[SIMULATED] Manual override preview", Win11Ui.ManualOverrideTooltip, Win11Ui.CreateOverrideWarningIcon(), FluentRegularIcon.DeveloperBoard))),
            ("Unavailable hardware", () =>
                ShowPreview("UnavailableHardware", Win11Ui.Card("[SIMULATED] Unavailable hardware", "Control disabled because hardware is absent.",
                    Win11Ui.WithCapabilityIndicator(Win11Ui.Switch(false, _ => { }), FeatureSupportState.Unsupported, "[SIMULATED] Hardware not present.")))),
            ("Empty state", () =>
                ShowPreview("EmptyState", Win11Ui.Card("[SIMULATED] Nothing to show here", "No items, recommendations, or diagnostics available.", Win11Ui.ValueText("Empty"), FluentRegularIcon.Info))),
            ("Unknown capability", () =>
                ShowPreview("UnknownCapability", Win11Ui.Card("[SIMULATED] Unknown capability", "Hardware probe could not confirm support; control stays enabled.",
                    Win11Ui.WithCapabilityIndicator(Win11Ui.Switch(true, _ => { }), FeatureSupportState.Unknown)))),
        ];

        for (int i = 0; i < sims.Length; i++)
        {
            int r = i / 3;
            int c = i % 3;
            if (c == 0) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var (label, run) = sims[i];
            var btn = new Button { Content = label, HorizontalAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(12, 8, 12, 8) };
            btn.Click += (_, _) => run();
            Grid.SetRow(btn, r);
            Grid.SetColumn(btn, c);
            grid.Children.Add(btn);
        }
        stack.Children.Add(grid);

        return stack;
    }
}
