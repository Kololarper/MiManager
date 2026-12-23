using XiControl.Contracts;
using XiControl.Extensions;
using XiControl.Services;

namespace XiControl.WinUI.Services;

/// <summary>
/// Clean dependency bundle passed to <c>SettingsWindow</c> and all Settings page builders,
/// replacing direct <c>XiControlHost</c>, <c>AppConfig</c>, <c>ForkConfig</c>, and <c>SettingsActions</c> coupling.
/// </summary>
public sealed record SettingsContext(
    IHardwareBackend Backend,
    DeviceStateStore Store,
    UiPreferencesService UiPrefs,
    UpdateService Updates,
    OemDriverCatalogService Drivers,
    IShellNavigator Navigator);
