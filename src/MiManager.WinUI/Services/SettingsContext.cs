using MiManager.Contracts;
using MiManager.Extensions;
using MiManager.Services;

namespace MiManager.WinUI.Services;

/// <summary>
/// Clean dependency bundle passed to <c>SettingsWindow</c> and all Settings page builders,
/// replacing direct <c>MiManagerHost</c>, <c>AppConfig</c>, <c>ForkConfig</c>, and <c>SettingsActions</c> coupling.
/// </summary>
public sealed record SettingsContext(
    IHardwareBackend Backend,
    DeviceStateStore Store,
    UiPreferencesService UiPrefs,
    UpdateService Updates,
    OemDriverCatalogService Drivers,
    IShellNavigator Navigator);
