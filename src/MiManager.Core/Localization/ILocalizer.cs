namespace MiManager.Localization;

/// <summary>
/// Dependency-injected localization contract over static <see cref="Loc"/>.
/// </summary>
public interface ILocalizer
{
    string Current { get; set; }
    IReadOnlyList<LangInfo> Available { get; }
    string T(string key);
    string T(string key, params object[] args);
}

public sealed class Localizer : ILocalizer
{
    public string Current { get => Loc.Current; set => Loc.Current = value; }
    public IReadOnlyList<LangInfo> Available => Loc.Available;
    public string T(string key) => Loc.T(key);
    public string T(string key, params object[] args) => Loc.T(key, args);
}
