using System.Diagnostics;

namespace DhurtaHost.Services;

public sealed class TunnelService : IDisposable
{
    private readonly ILogger<TunnelService> _log;
    private readonly IConfiguration _cfg;
    private Process? _cloudflared;
    private string? _ownAddress;
    private bool _running;

    public string? PublicUrl { get; private set; }
    public event EventHandler<string>? UrlChanged;

    public bool IsRunning => _running;
    public static bool IsInstalled => FindCloudflared() is not null;

    public TunnelService(ILogger<TunnelService> log, IConfiguration cfg)
    {
        _log = log;
        _cfg = cfg;
    }

    public void Start(int localPort = 8765)
    {
        if (_running) return;

        var exePath = FindCloudflared();
        if (exePath is null)
        {
            _log.LogWarning("cloudflared not found. Tunnel disabled. Install from https://developers.cloudflare.com/cloudflare-one/connections/connect-networks/downloads/");
            return;
        }

        var configPath = GetConfigPath();
        // A named tunnel does not print its address, so it is read from the settings file
        _ownAddress = File.Exists(configPath) ? HostnameFrom(File.ReadAllLines(configPath)) : null;
        var args = File.Exists(configPath)
            ? $"tunnel --config \"{configPath}\" run"
            : $"tunnel --url http://localhost:{localPort}";  // quick tunnel (temp URL)

        _log.LogInformation("Starting cloudflared: {Args}", args);

        _cloudflared = new Process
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
            if (sender != _cloudflared) return;
            _log.LogWarning("cloudflared process exited");
            _running = false;
            PublicUrl = null;
        };

        _running = true;
        _cloudflared.Start();
        ChildProcessJob.Add(_cloudflared);
        _cloudflared.BeginOutputReadLine();
        _cloudflared.BeginErrorReadLine();
    }

    private void OnCloudflaredOutput(object sender, DataReceivedEventArgs e)
    {
        // Ignore late output from a tunnel that has been stopped or replaced
        if (e.Data is null || !_running || sender != _cloudflared) return;
        if (e.Data.Contains("//api.trycloudflare.com")) return;
        _log.LogDebug("[cloudflared] {Line}", e.Data);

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
        _running = false;
        PublicUrl = null;
        if (_cloudflared is { HasExited: false })
        {
            try { _cloudflared.Kill(entireProcessTree: true); }
            catch { /* already dead */ }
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
        Stop();
        _cloudflared?.Dispose();
    }
}
