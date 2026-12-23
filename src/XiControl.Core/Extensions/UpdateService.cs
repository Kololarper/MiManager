using System.Net.Http;
using System.Text.Json;
using XiControl.Config;
using XiControl.SystemIntegration;

namespace XiControl.Extensions;

public enum UpstreamReleaseStatus
{
    NotChecked,
    Checking,
    Loaded,
    OfflineDisabled,
    Failed,
}

public readonly record struct MiManagerUpdateState(ReleaseInfo? Release, UpdateStatus Status);

public readonly record struct UpstreamReleaseState(ReleaseInfo? Release, UpstreamReleaseStatus Status);

/// <summary>
/// Decouples Mi Manager's own application update check from upstream <c>Oksion/XiControl</c> release info:
/// <list type="number">
/// <item><b>Mi Manager Update Channel</b>: compares Mi Manager's own assembly version exclusively against a Mi Manager release endpoint
/// (<see cref="ForkConfig.MiManagerReleasesApiUrl"/>), preventing false startup update toasts from upstream <c>Oksion/XiControl</c> <c>0.11.x</c> tags.</item>
/// <item><b>Upstream Reference Channel</b>: fetches <c>Oksion/XiControl</c> latest release strictly on explicit user demand for the Home/Credits reference card,
/// never comparing upstream WinForms version numbers against Mi Manager or emitting upgrade notifications.</item>
/// </list>
/// </summary>
public sealed class UpdateService
{
    private static readonly TimeSpan HttpTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan AutoCheckInterval = TimeSpan.FromHours(24);

    private readonly Func<bool> _isCheckUpdatesEnabled;
    private readonly Action<bool> _setCheckUpdatesEnabled;
    private readonly ForkConfig _forkCfg;
    private readonly Func<string, Task<ReleaseInfo?>> _fetchReleaseByUrl;
    private readonly Func<Task<ReleaseInfo?>> _fetchUpstreamRelease;
    private readonly Func<Version?> _getCurrentMiManagerVersion;
    private readonly Func<DateTime> _utcNow;

    private readonly object _stateLock = new();
    private MiManagerUpdateState _miState = new(null, UpdateStatus.NotChecked);
    private UpstreamReleaseState _upstreamState = new(null, UpstreamReleaseStatus.NotChecked);

    private int _miCheckInFlight;
    private int _upstreamCheckInFlight;

    public bool IsMiManagerFeedConfigured => !string.IsNullOrWhiteSpace(_forkCfg.MiManagerReleasesApiUrl);

    public MiManagerUpdateState GetMiManagerState()
    {
        lock (_stateLock) return _miState;
    }

    public UpstreamReleaseState GetUpstreamState()
    {
        lock (_stateLock) return _upstreamState;
    }

    public ReleaseInfo? MiManagerRelease { get { lock (_stateLock) return _miState.Release; } }
    public UpdateStatus MiManagerStatus { get { lock (_stateLock) return _miState.Status; } }

    public ReleaseInfo? UpstreamRelease { get { lock (_stateLock) return _upstreamState.Release; } }
    public UpstreamReleaseStatus UpstreamStatus { get { lock (_stateLock) return _upstreamState.Status; } }

    /// <summary>Invoked at most once per genuinely newer Mi Manager release version.</summary>
    public event Action<ReleaseInfo>? MiManagerUpdateFound;

    public UpdateService(
        AppConfig appCfg,
        ForkConfig forkCfg,
        Func<string, Task<ReleaseInfo?>>? fetchReleaseByUrl = null,
        Func<Task<ReleaseInfo?>>? fetchUpstreamRelease = null,
        Func<Version?>? getCurrentMiManagerVersion = null,
        Func<DateTime>? utcNow = null)
        : this(
            () => (appCfg ?? throw new ArgumentNullException(nameof(appCfg))).CheckUpdates,
            enabled => { appCfg.CheckUpdates = enabled; appCfg.Save(); },
            forkCfg,
            fetchReleaseByUrl,
            fetchUpstreamRelease,
            getCurrentMiManagerVersion,
            utcNow)
    {
    }

    public UpdateService(
        Func<bool> isCheckUpdatesEnabled,
        Action<bool> setCheckUpdatesEnabled,
        ForkConfig forkCfg,
        Func<string, Task<ReleaseInfo?>>? fetchReleaseByUrl = null,
        Func<Task<ReleaseInfo?>>? fetchUpstreamRelease = null,
        Func<Version?>? getCurrentMiManagerVersion = null,
        Func<DateTime>? utcNow = null)
    {
        _isCheckUpdatesEnabled = isCheckUpdatesEnabled ?? throw new ArgumentNullException(nameof(isCheckUpdatesEnabled));
        _setCheckUpdatesEnabled = setCheckUpdatesEnabled ?? throw new ArgumentNullException(nameof(setCheckUpdatesEnabled));
        _forkCfg = forkCfg ?? throw new ArgumentNullException(nameof(forkCfg));
        _fetchReleaseByUrl = fetchReleaseByUrl ?? FetchGitHubLatestReleaseAsync;
        _fetchUpstreamRelease = fetchUpstreamRelease ?? UpdateCheck.FetchLatestAsync;
        _getCurrentMiManagerVersion = getCurrentMiManagerVersion
            ?? (static () => typeof(UpdateService).Assembly.GetName().Version);
        _utcNow = utcNow ?? (static () => DateTime.UtcNow);
    }

    public static UpdateService CreateForGui(
        Func<bool> isCheckUpdatesEnabled,
        Action<bool> setCheckUpdatesEnabled,
        UiPreferencesService uiPrefs) =>
        new(isCheckUpdatesEnabled, setCheckUpdatesEnabled, uiPrefs.Config);

    public void SetCheckUpdatesEnabled(bool enabled)
    {
        _setCheckUpdatesEnabled(enabled);
        if (!enabled)
        {
            lock (_stateLock)
            {
                if (_upstreamState.Status == UpstreamReleaseStatus.NotChecked)
                    _upstreamState = _upstreamState with { Status = UpstreamReleaseStatus.OfflineDisabled };
            }
            return;
        }

        _ = Task.Run(() => CheckMiManagerUpdatesAsync(force: true));
    }

    public async Task CheckMiManagerUpdatesAsync(bool force)
    {
        if (!_isCheckUpdatesEnabled())
            return;

        string? feedUrl = _forkCfg.MiManagerReleasesApiUrl;
        if (string.IsNullOrWhiteSpace(feedUrl))
        {
            // No dedicated Mi Manager release feed configured yet: never fall back to Oksion/XiControl
            // and never falsely report UpToDate without checking.
            lock (_stateLock)
                _miState = new MiManagerUpdateState(null, UpdateStatus.NotChecked);
            return;
        }

        DateTime now = _utcNow();
        if (!force && !IsDueForAutoCheck(_forkCfg.LastMiManagerUpdateCheckUtc, now))
            return;

        if (Interlocked.Exchange(ref _miCheckInFlight, 1) != 0)
            return;

        try
        {
            var release = await _fetchReleaseByUrl(feedUrl).ConfigureAwait(false);
            if (release is null)
            {
                lock (_stateLock)
                    _miState = _miState with { Status = UpdateStatus.Failed };
                return;
            }

            _forkCfg.LastMiManagerUpdateCheckUtc = now;
            _forkCfg.Save();

            var current = NormalizeThreePartVersion(_getCurrentMiManagerVersion());
            var latest = NormalizeThreePartVersion(release.Version) ?? release.Version;

            if (IsDevBuild(current))
            {
                lock (_stateLock)
                    _miState = new MiManagerUpdateState(release, UpdateStatus.DevBuild);
                return;
            }

            bool isNewer = current is not null && latest > current;
            lock (_stateLock)
                _miState = new MiManagerUpdateState(release, isNewer ? UpdateStatus.Available : UpdateStatus.UpToDate);

            if (isNewer && NormalizeThreePartVersion(ParseTag(_forkCfg.SkippedMiManagerVersion)) != latest)
            {
                MiManagerUpdateFound?.Invoke(release);
            }
        }
        catch (Exception ex)
        {
            Log.Ex("UpdateService.CheckMiManager", ex);
            lock (_stateLock)
                _miState = _miState with { Status = UpdateStatus.Failed };
        }
        finally
        {
            Volatile.Write(ref _miCheckInFlight, 0);
        }
    }

    public void MarkMiManagerReleaseNotified(ReleaseInfo release)
    {
        ArgumentNullException.ThrowIfNull(release);
        _forkCfg.SkippedMiManagerVersion = release.Version.ToString();
        _forkCfg.Save();
    }

    /// <summary>
    /// On-demand informational query for the latest upstream <c>Oksion/XiControl</c> release tag.
    /// Never compares upstream tags against Mi Manager's version or triggers update notifications.
    /// </summary>
    public async Task CheckUpstreamReleaseAsync()
    {
        if (!_isCheckUpdatesEnabled())
        {
            lock (_stateLock)
                _upstreamState = _upstreamState with { Status = UpstreamReleaseStatus.OfflineDisabled };
            return;
        }

        if (Interlocked.Exchange(ref _upstreamCheckInFlight, 1) != 0)
            return;

        lock (_stateLock)
            _upstreamState = _upstreamState with { Status = UpstreamReleaseStatus.Checking };
        try
        {
            var release = await _fetchUpstreamRelease().ConfigureAwait(false);
            if (release is null)
            {
                lock (_stateLock)
                    _upstreamState = _upstreamState with { Status = UpstreamReleaseStatus.Failed };
                return;
            }

            lock (_stateLock)
                _upstreamState = new UpstreamReleaseState(release, UpstreamReleaseStatus.Loaded);
        }
        catch (Exception ex)
        {
            Log.Ex("UpdateService.CheckUpstreamRelease", ex);
            lock (_stateLock)
                _upstreamState = _upstreamState with { Status = UpstreamReleaseStatus.Failed };
        }
        finally
        {
            Volatile.Write(ref _upstreamCheckInFlight, 0);
        }
    }

    internal static bool IsDueForAutoCheck(DateTime? lastUtc, DateTime nowUtc)
    {
        if (lastUtc is not DateTime last) return true;
        return nowUtc - last >= AutoCheckInterval || nowUtc < last;
    }

    internal static bool IsDevBuild(Version? v) => v is { Major: 0, Minor: 0 };

    internal static Version? ParseTag(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return null;
        string clean = tag.Trim().TrimStart('v', 'V');
        return Version.TryParse(clean, out var v) ? v : null;
    }

    private static Version? NormalizeThreePartVersion(Version? v)
    {
        if (v is null) return null;
        int build = Math.Max(0, v.Build);
        int rev = Math.Max(0, v.Revision);
        return rev > 0
            ? new Version(v.Major, v.Minor, build, rev)
            : new Version(v.Major, v.Minor, build);
    }

    private static async Task<ReleaseInfo?> FetchGitHubLatestReleaseAsync(string apiUrl)
    {
        try
        {
            using var http = new HttpClient { Timeout = HttpTimeout };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("MiManager-update-check");
            http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");

            string json = await http.GetStringAsync(apiUrl).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);

            string? tag = doc.RootElement.TryGetProperty("tag_name", out var t) ? t.GetString() : null;
            if (ParseTag(tag) is not Version v)
            {
                Log.Write($"UpdateService: could not parse release tag '{tag}'");
                return null;
            }

            string url = doc.RootElement.TryGetProperty("html_url", out var u) ? u.GetString() ?? "" : "";
            return new ReleaseInfo(v, tag!, url);
        }
        catch (Exception ex)
        {
            Log.Write($"UpdateService: release check failed ({ex.GetType().Name}: {ex.Message})");
            return null;
        }
    }
}
