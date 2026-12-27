namespace DhurtaHost.Services;

/// <summary>
/// Notices when the app has stopped answering, or its link has died while the internet is fine,
/// and puts it right. It acts only after three misses, and only on a link that once worked.
/// </summary>
public sealed class Watchdog : IDisposable
{
    private const int Misses = 3;
    private readonly Func<Task<bool>> _local, _internet;
    private readonly Func<string, Task<bool>> _link;
    private readonly Func<string?> _url;
    private readonly Action _restartTunnel, _restartApp;
    private readonly SemaphoreSlim _busy = new(1);
    private System.Threading.Timer? _timer;
    private string _proven = "";
    private int _localMisses, _linkMisses;

    public Watchdog(Func<Task<bool>> local, Func<Task<bool>> internet, Func<string, Task<bool>> link,
        Func<string?> url, Action restartTunnel, Action restartApp) =>
        (_local, _internet, _link, _url, _restartTunnel, _restartApp) = (local, internet, link, url, restartTunnel, restartApp);

    public void Start(TimeSpan every) => _timer = new System.Threading.Timer(_ => _ = Check(), null, every, every);

    /// <summary>True when anything answers there, whatever it says.</summary>
    public static async Task<bool> Answers(HttpClient http, string address, bool mustSucceed)
    {
        try
        {
            using var response = await http.GetAsync(address);
            return !mustSucceed || response.IsSuccessStatusCode;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { return false; }
    }

    public async Task Check()
    {
        if (!await _busy.WaitAsync(0)) return;
        try
        {
            if (!await _local())
            {
                AppLog.Write("WARN", "Watchdog", "The app did not answer its own check");
                if (++_localMisses >= Misses) { _localMisses = 0; _restartApp(); }
                return;
            }
            _localMisses = 0;

            var url = _url();
            if (url is null) { _linkMisses = 0; return; }
            if (await _link(url)) { _proven = url; _linkMisses = 0; return; }
            // A link that never worked may only be slow to appear in this PC's name lookup;
            // and with the internet down, a new link would be no better
            if (url != _proven || !await _internet()) { _linkMisses = 0; return; }
            AppLog.Write("WARN", "Watchdog", "The internet link did not answer");
            if (++_linkMisses >= Misses) { _linkMisses = 0; _restartTunnel(); }
        }
        finally { _busy.Release(); }
    }

    public void Dispose() => _timer?.Dispose();
}
