using Microsoft.Data.Sqlite;

namespace DhurtaHost.Services;

public sealed record ClientInfo(string Ip, string Device)
{
    public static ClientInfo From(HttpContext ctx)
    {
        var remote = ctx.Connection.RemoteIpAddress;
        // Only the local tunnel process is trusted to say who the real client is
        var forwarded = remote is not null && System.Net.IPAddress.IsLoopback(remote)
            ? ctx.Request.Headers["CF-Connecting-IP"].FirstOrDefault()
            : null;
        return new ClientInfo(forwarded ?? remote?.ToString() ?? "unknown",
            Describe(ctx.Request.Headers.UserAgent.ToString()));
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

public sealed record AccessEntry(DateTime At, string Event, string Device, string Ip);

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
    }

    public void Add(string evt, ClientInfo client)
    {
        if (!_settings.RecordHistory) return;
        Run("INSERT INTO access_log(at,event,device,ip) VALUES(@p0,@p1,@p2,@p3)",
            DateTime.UtcNow.ToString("O"), evt, client.Device, client.Ip);
        Prune();
    }

    public void Prune() => Run("DELETE FROM access_log WHERE at < @p0",
        DateTime.UtcNow.AddDays(-_settings.HistoryDays).ToString("O"));

    public void Clear() => Run("DELETE FROM access_log");

    public List<AccessEntry> Recent(int count = 100)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "SELECT at,event,device,ip FROM access_log ORDER BY id DESC LIMIT @n";
            cmd.Parameters.AddWithValue("@n", count);
            using var r = cmd.ExecuteReader();
            var list = new List<AccessEntry>();
            while (r.Read())
                list.Add(new AccessEntry(
                    DateTime.Parse(r.GetString(0), null, System.Globalization.DateTimeStyles.RoundtripKind).ToLocalTime(),
                    r.GetString(1), r.GetString(2), r.GetString(3)));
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
