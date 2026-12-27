using Microsoft.Data.Sqlite;

namespace DhurtaHost.Services;

public sealed record ClientInfo(string Ip, string Device)
{
    /// <summary>Everything else known about the device, one "Name: value" per line.</summary>
    public string Details { get; init; } = "";

    // What the browser may tell us; anything else it sends is ignored
    private static readonly (string Key, string Label)[] Reported =
    [
        ("browserId", "Browser ID"), ("model", "Model"), ("platform", "Platform"), ("platformVersion", "System version"),
        ("browserVersion", "Browser version"), ("screen", "Screen"), ("window", "Window"), ("pixelRatio", "Pixel ratio"),
        ("touch", "Touch points"), ("cores", "Processor cores"), ("memory", "Memory"), ("language", "Languages"),
        ("timeZone", "Time zone"), ("localTime", "Time on the device"), ("network", "Network"), ("app", "Opened as"),
    ];

    /// <summary>Adds what the device says about itself. It can be faked, and is labelled so.</summary>
    public ClientInfo With(IReadOnlyDictionary<string, string>? sent)
    {
        if (sent is null) return this;
        var lines = Reported.Where(r => sent.TryGetValue(r.Key, out var v) && !string.IsNullOrWhiteSpace(v))
            .Select(r => $"{r.Label}: {Clean(sent[r.Key])}").ToList();
        return lines.Count == 0 ? this
            : this with { Details = Join(Details, "Reported by the device:", string.Join("\n", lines)) };
    }

    public ClientInfo Note(string line) => this with { Details = Join(Clean(line), Details) };

    public static string Join(params string[] parts) => string.Join("\n", parts.Where(p => p.Length > 0));

    private static string Clean(string value) =>
        new(value.Where(c => !char.IsControl(c)).Take(300).ToArray());

    public static ClientInfo From(HttpContext ctx)
    {
        var remote = ctx.Connection.RemoteIpAddress;
        // Only the local tunnel process is trusted to say who the real client is
        var forwarded = remote is not null && System.Net.IPAddress.IsLoopback(remote)
            ? ctx.Request.Headers["CF-Connecting-IP"].FirstOrDefault()
            : null;
        var agent = ctx.Request.Headers.UserAgent.ToString();
        var country = forwarded is null ? "" : ctx.Request.Headers["CF-IPCountry"].FirstOrDefault() ?? "";
        return new ClientInfo(forwarded ?? remote?.ToString() ?? "unknown", Describe(agent))
        {
            Details = Join(country.Length > 0 ? $"Country: {Clean(country)}" : "",
                agent.Length > 0 ? $"User agent: {Clean(agent)}" : ""),
        };
    }

    public static string Describe(string userAgent)
    {
        bool Has(string s) => userAgent.Contains(s, StringComparison.OrdinalIgnoreCase);
        var system = Has("Android") ? "Android" : Has("iPhone") ? "iPhone" : Has("iPad") ? "iPad"
            : Has("Windows") ? "Windows" : Has("Mac OS") ? "Mac" : Has("Linux") ? "Linux" : "Unknown device";
        var browser = Has("SamsungBrowser") ? "Samsung Internet" : Has("Edg") ? "Edge" : Has("OPR/") ? "Opera"
            : Has("Firefox") || Has("FxiOS") ? "Firefox" : Has("Chrome") || Has("CriOS") ? "Chrome"
            : Has("Safari") ? "Safari" : "unknown browser";
        return $"{system} · {browser}";
    }
}

public sealed record AccessEntry(DateTime At, string Event, string Device, string Ip, string Details = "");

/// <summary>Connection history, stored only on this PC.</summary>
public sealed class AccessLog : IDisposable
{
    private readonly object _lock = new();
    private readonly SqliteConnection _conn;
    private readonly AgentSettings _settings;

    public AccessLog(AgentSettings settings)
    {
        _settings = settings;
        Directory.CreateDirectory(DatabaseService.DataDirectory);
        _conn = new SqliteConnection($"Data Source={Path.Combine(DatabaseService.DataDirectory, "dhurta.db")}");
        _conn.Open();
        Run("CREATE TABLE IF NOT EXISTS access_log (id INTEGER PRIMARY KEY, at TEXT NOT NULL, event TEXT NOT NULL, device TEXT NOT NULL, ip TEXT NOT NULL)");
        Run("CREATE TABLE IF NOT EXISTS known_browsers (id TEXT PRIMARY KEY, first_seen TEXT NOT NULL)");
        using var check = _conn.CreateCommand();
        check.CommandText = "SELECT COUNT(*) FROM pragma_table_info('access_log') WHERE name = 'details'";
        if ((long)check.ExecuteScalar()! == 0) Run("ALTER TABLE access_log ADD COLUMN details TEXT NOT NULL DEFAULT ''");
    }

    /// <summary>Raised for every event, whether or not history is kept, so alerts still go out.</summary>
    public event Action<string, ClientInfo>? Added;

    public void Add(string evt, ClientInfo client)
    {
        Added?.Invoke(evt, client);
        // With history off, the app log notes that something happened but not who
        AppLog.Write("INFO", "Event", _settings.RecordHistory ? $"{evt} ({client.Device})" : evt);
        if (!_settings.RecordHistory) return;
        Run("INSERT INTO access_log(at,event,device,ip,details) VALUES(@p0,@p1,@p2,@p3,@p4)",
            DateTime.UtcNow.ToString("O"), evt, client.Device, client.Ip, client.Details);
        Prune();
    }

    public void Prune() => Run("DELETE FROM access_log WHERE at < @p0",
        DateTime.UtcNow.AddDays(-_settings.HistoryDays).ToString("O"));

    public void Clear()
    {
        Run("DELETE FROM access_log");
        Run("DELETE FROM known_browsers");
    }

    /// <summary>True the first time a browser ID is seen. The list is kept with the history.</summary>
    public bool Remember(string browserId)
    {
        if (!_settings.RecordHistory) return false;
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "INSERT OR IGNORE INTO known_browsers(id,first_seen) VALUES(@id,@at)";
            cmd.Parameters.AddWithValue("@id", browserId.Length > 64 ? browserId[..64] : browserId);
            cmd.Parameters.AddWithValue("@at", DateTime.UtcNow.ToString("O"));
            return cmd.ExecuteNonQuery() == 1;
        }
    }

    public List<AccessEntry> Recent(int count = 100)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "SELECT at,event,device,ip,details FROM access_log ORDER BY id DESC LIMIT @n";
            cmd.Parameters.AddWithValue("@n", count);
            using var r = cmd.ExecuteReader();
            var list = new List<AccessEntry>();
            while (r.Read())
                list.Add(new AccessEntry(
                    DateTime.Parse(r.GetString(0), null, System.Globalization.DateTimeStyles.RoundtripKind).ToLocalTime(),
                    r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4)));
            return list;
        }
    }

    private void Run(string sql, params object[] args)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = sql;
            for (var i = 0; i < args.Length; i++) cmd.Parameters.AddWithValue($"@p{i}", args[i]);
            cmd.ExecuteNonQuery();
        }
    }

    public void Dispose() => _conn.Dispose();
}
