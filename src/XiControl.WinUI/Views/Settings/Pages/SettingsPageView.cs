using Microsoft.UI.Xaml;

namespace XiControl.WinUI.Views.Settings.Pages;

internal readonly record struct SettingsPageView(UIElement Content, IDisposable? Cleanup = null)
{
    public static implicit operator SettingsPageView(UIElement content) => new(content);
}

internal sealed class DisposableAction(Action dispose) : IDisposable
{
    private int _disposed;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
            dispose();
    }
}
