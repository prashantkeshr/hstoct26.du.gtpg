using System.Diagnostics;
using System.Net.NetworkInformation;

namespace DhurtaHost.Services;

public sealed class TunnelService : IDisposable
{
    private readonly ILogger<TunnelService> _log;
    private readonly IConfiguration _cfg;
    private Process? _cloudflared;
    private string? _ownAddress;
    private bool _running; // wanted on, whether or not the tunnel program is up right now
    private readonly object _lock = new();
    private System.Threading.Timer? _retry;
    private int _port, _failures;
    // A test shortens these
    public TimeSpan RetryStep { get; set; } = TimeSpan.FromSeconds(5);
    public TimeSpan AddressLimit { get; set; } = TimeSpan.FromSeconds(60);

    public string? PublicUrl { get; private set; }
    public event EventHandler<string>? UrlChanged;

    public bool IsRunning => _running;
    public static bool IsInstalled => FindCloudflared() is not null;

    public TunnelService(ILogger<TunnelService> log, IConfiguration cfg)
    {
        _log = log;
        _cfg = cfg;
        NetworkChange.NetworkAvailabilityChanged += OnNetworkBack;
        NetworkChange.NetworkAddressChanged += OnNetworkChanged;
    }

    public void Start(int localPort = 8765)
    {
        lock (_lock)
        {
            if (_running) return;
            if (FindCloudflared() is null)
            {
                _log.LogWarning("cloudflared not found. Tunnel disabled. Install from https://developers.cloudflare.com/cloudflare-one/connections/connect-networks/downloads/");
                return;
            }
            _running = true;
            _port = localPort;
            _failures = 0;
            Launch();
        }
    }

    // Always called while holding the lock
    private void Launch()
    {
        _retry?.Dispose();
        _retry = null;
        PublicUrl = null;

        var exePath = FindCloudflared();
        if (exePath is null) { TryLater(); return; }

        var configPath = GetConfigPath();
        // A named tunnel does not print its address, so it is read from the settings file
        _ownAddress = File.Exists(configPath) ? HostnameFrom(File.ReadAllLines(configPath)) : null;
        var args = File.Exists(configPath)
            ? $"tunnel --config \"{configPath}\" run"
            : $"tunnel --url http://localhost:{_port}";  // quick tunnel (temp URL)

        _log.LogInformation("Starting cloudflared: {Args}", args);

        var tunnel = _cloudflared = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = args,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            },
            EnableRaisingEvents = true,
        };

        _cloudflared.ErrorDataReceived += OnCloudflaredOutput;
        _cloudflared.OutputDataReceived += OnCloudflaredOutput;
        _cloudflared.Exited += (sender, _) =>
        {
            lock (_lock)
            {
                if (sender != _cloudflared || !_running) return;
                _log.LogWarning("cloudflared process exited; trying again");
                PublicUrl = null;
                TryLater();
            }
        };

        try
        {
            _cloudflared.Start();
            ChildProcessJob.Add(_cloudflared);
            _cloudflared.BeginOutputReadLine();
            _cloudflared.BeginErrorReadLine();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            _log.LogWarning(ex, "cloudflared did not start; trying again");
            TryLater();
            return;
        }

        // One that runs on without ever getting an address is ended, which starts a fresh one
        _retry = new System.Threading.Timer(_ =>
        {
            lock (_lock)
            {
                if (_running && tunnel == _cloudflared && PublicUrl is null) Kill();
            }
        }, null, AddressLimit, Timeout.InfiniteTimeSpan);
    }

    // Waits a little longer each time, up to a minute, for as long as the tunnel is wanted
    private void TryLater()
    {
        _retry?.Dispose();
        var wait = RetryStep * Math.Min(12, 1 << Math.Min(_failures++, 4));
        _retry = new System.Threading.Timer(_ => { lock (_lock) if (_running) Launch(); }, null, wait, Timeout.InfiniteTimeSpan);
    }

    // The network coming back is a reason to try at once instead of waiting
    private void OnNetworkBack(object? sender, NetworkAvailabilityEventArgs e) { if (e.IsAvailable) TryNow(); }
    private void OnNetworkChanged(object? sender, EventArgs e) { if (NetworkInterface.GetIsNetworkAvailable()) TryNow(); }

    private void TryNow()
    {
        lock (_lock)
        {
            if (!_running || PublicUrl is not null) return;
            _failures = 0;
            _log.LogInformation("The network changed; trying the link now");
            var down = true;
            try { down = _cloudflared is null || _cloudflared.HasExited; }
            catch (InvalidOperationException) { } // it never started
            if (down) TryLater();
        }
    }

    private void Kill()
    {
        try { if (_cloudflared is { HasExited: false }) _cloudflared.Kill(entireProcessTree: true); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { } // already gone
    }

    private void OnCloudflaredOutput(object sender, DataReceivedEventArgs e)
    {
        // Ignore late output from a tunnel that has been stopped or replaced
        if (e.Data is null || !_running || sender != _cloudflared) return;
        if (e.Data.Contains("//api.trycloudflare.com")) return;
        // Its own complaints are what explain a link that will not come up
        if (e.Data.Contains(" ERR ") || e.Data.Contains(" WRN ")) _log.LogWarning("cloudflared: {Line}", e.Data);
        else _log.LogDebug("[cloudflared] {Line}", e.Data);

        if (_ownAddress is not null)
        {
            if (PublicUrl is null && e.Data.Contains("Registered tunnel connection"))
            {
                PublicUrl = _ownAddress;
                UrlChanged?.Invoke(this, _ownAddress);
            }
            return;
        }

        // Parse the public URL from cloudflared quick tunnel output
        if (e.Data.Contains("trycloudflare.com") || e.Data.Contains(".cfargotunnel.com"))
        {
            var urlStart = e.Data.IndexOf("https://", StringComparison.OrdinalIgnoreCase);
            if (urlStart >= 0)
            {
                var urlEnd = e.Data.IndexOfAny([' ', '\t', '\r', '\n'], urlStart);
                var url = urlEnd >= 0 ? e.Data[urlStart..urlEnd] : e.Data[urlStart..];
                if (url != PublicUrl)
                {
                    PublicUrl = url;
                    _log.LogInformation("Tunnel URL: {Url}", url);
                    UrlChanged?.Invoke(this, url);
                }
            }
        }
    }

    public void Stop()
    {
        lock (_lock)
        {
            _running = false;
            PublicUrl = null;
            _retry?.Dispose();
            _retry = null;
            Kill();
        }
    }

    private static string? FindCloudflared()
    {
        // 1. Check alongside this executable
        var local = Path.Combine(AppContext.BaseDirectory, "cloudflared.exe");
        if (File.Exists(local)) return local;

        // 2. Check PATH
        var fromPath = FindInPath("cloudflared.exe");
        if (fromPath is not null) return fromPath;

        return null;
    }

    private static string? FindInPath(string exe)
    {
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in path.Split(';'))
        {
            var full = Path.Combine(dir.Trim(), exe);
            if (File.Exists(full)) return full;
        }
        return null;
    }

    public static string? HostnameFrom(IEnumerable<string> config)
    {
        foreach (var line in config)
        {
            var match = System.Text.RegularExpressions.Regex.Match(line, @"^\s*-?\s*hostname:\s*[""']?([a-z0-9-]+(\.[a-z0-9-]+)+)[""']?\s*$");
            if (match.Success) return "https://" + match.Groups[1].Value;
        }
        return null;
    }

    private static string GetConfigPath()
    {
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "DhurtaHost", "tunnel");
        return Path.Combine(dir, "config.yml");
    }

    public void Dispose()
    {
        NetworkChange.NetworkAvailabilityChanged -= OnNetworkBack;
        NetworkChange.NetworkAddressChanged -= OnNetworkChanged;
        Stop();
        _cloudflared?.Dispose();
    }
}
