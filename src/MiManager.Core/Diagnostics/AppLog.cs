namespace MiManager.Diagnostics;

/// <summary>
/// Public logging facade for <c>MiManager.WinUI</c> wrapping internal upstream <see cref="Log"/>.
/// Allows dropping <c>InternalsVisibleTo("MiManager")</c> from <c>MiManager.Core.csproj</c>.
/// </summary>
public static class AppLog
{
    public static bool Enabled => Log.Enabled;

    public static void Write(string message)
    {
        Log.Write(message);
        if (DiagnosticLogBuffer.Shared.VerboseEnabled)
            DiagnosticLogBuffer.Shared.Record("AppLog", message, "Info");
    }

    public static void Ex(string where, Exception ex)
    {
        Log.Ex(where, ex);
        DiagnosticLogBuffer.Shared.Record("AppLog", where, "Failed", ex.Message);
    }
}
