using System.Diagnostics;
using System.Windows;
using System.Windows.Input;

namespace MiManager.Installer;

public partial class CreditsDialog : Window
{
    private const string MiManagerRepoUrl = "https://github.com/Kololarper/MiManager";
    private const string UpstreamRepoUrl = "https://github.com/Oksion/XiControl";
    private const string UpstreamLicenseUrl = "https://github.com/Oksion/XiControl/blob/main/LICENSE";
    private const string ForumUrl = "https://4pda.to/forum/index.php?showtopic=1122287";

    public CreditsDialog(string? appVersion)
    {
        InitializeComponent();
        VersionMetaText.Text = string.IsNullOrWhiteSpace(appVersion)
            ? "GPL-3.0 · WinUI 3"
            : $"v{appVersion} · GPL-3.0 · WinUI 3";

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
                Close();
        };
    }

    private void OnCardMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
            DragMove();
    }

    private void OnOpenMiManagerRepo(object sender, RoutedEventArgs e) => OpenUrl(MiManagerRepoUrl);
    private void OnOpenUpstreamRepo(object sender, RoutedEventArgs e) => OpenUrl(UpstreamRepoUrl);
    private void OnOpenLicense(object sender, RoutedEventArgs e) => OpenUrl(UpstreamLicenseUrl);
    private void OnOpenForum(object sender, RoutedEventArgs e) => OpenUrl(ForumUrl);

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private static void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
        }
        catch { /* ignore browser launch failure */ }
    }
}
