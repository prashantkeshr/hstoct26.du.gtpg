using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DhurtaHost.Services;

/// <summary>
/// Tells the owner where this PC is after its address changes, and about connections.
/// Both ways are off until turned on at the PC: an encrypted, signed note on ntfy.sh that a
/// paired browser reads by itself, and messages to the owner's own Telegram bot.
/// </summary>
public sealed partial class Announcer : IDisposable
{
    private const int MostWaiting = 40;
    // Telegram rejects "reply_markup": null
    private static readonly JsonSerializerOptions WithoutNulls = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };
    private static readonly TimeSpan Repost = TimeSpan.FromHours(4); // ntfy.sh keeps a note for 12

    private readonly DatabaseService _db;
    private readonly EncryptionKey _key;
    private readonly AccessLog _log;
    private readonly TunnelService _tunnel;
    // Made here, not by the framework, so that no address containing the bot token is ever logged
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(20) };
    private readonly System.Collections.Concurrent.ConcurrentQueue<string> _lines = new();
    private readonly SemaphoreSlim _busy = new(1);
    private System.Threading.Timer? _timer;
    private string _posted = "", _told = "";
    private DateTime _postedAt, _noteAfter, _sendAfter;
    // How long to leave a service alone after it refused something. A test sets it to nothing
    public TimeSpan Backoff { get; set; } = TimeSpan.FromMinutes(1);

    // A test points these at itself
    public string NtfyBase { get; set; } = "https://ntfy.sh";
    public string TelegramBase { get; set; } = "https://api.telegram.org";
    public Func<string?> Address { get; set; }

    /// <summary>What went wrong the last time something was sent, or empty.</summary>
    public string Problem
    {
        get => _problem;
        private set
        {
            if (value != _problem && value.Length > 0) AppLog.Write("WARN", "Messages", value);
            _problem = value;
        }
    }
    private string _problem = "";

    public Announcer(DatabaseService db, EncryptionKey key, AccessLog log, TunnelService tunnel)
    {
        (_db, _key, _log, _tunnel) = (db, key, log, tunnel);
        _log.Added += Note;
        Address = () => _tunnel.PublicUrl;
    }

    public void Start() =>
        _timer = new System.Threading.Timer(_ => _ = Tick(), null, TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(5));

    // ── Settings ─────────────────────────────────────────────────────────────

    public bool FindLink
    {
        get => _db.GetConfig("find_link") == "1";
        set { _db.SetConfig("find_link", value ? "1" : "0"); _posted = ""; }
    }

    public bool TelegramOn => _db.GetConfig("telegram_token") is { Length: > 0 };

    public bool TelegramAlerts
    {
        get => _db.GetConfig("telegram_alerts") == "1";
        set { _db.SetConfig("telegram_alerts", value ? "1" : "0"); _lines.Clear(); }
    }

    public string TelegramChat => _db.GetConfig("telegram_chat") ?? "";

    /// <summary>Set while the setup window is open, which reads the bot's messages itself.</summary>
    public bool Paused { get; set; }

    public static bool IsToken(string token) => Regex.IsMatch(token, @"^\d{5,}:[\w-]{30,}$");
    public static bool IsChat(string chat) => Regex.IsMatch(chat, @"^-?\d{3,}$");

    public void SetTelegram(string token, string chat)
    {
        _db.SetConfig("telegram_token", Protect(token));
        _db.SetConfig("telegram_chat", chat);
        _db.SetConfig("telegram_offset", ""); // message numbers belong to one bot
        _db.SetConfig("telegram_menu", "");
        _db.SetConfig("telegram_qr", ""); // those belong to the old bot
        CloseUnlock();
        _told = "";
    }

    public void TelegramOff()
    {
        _ = Try(() => RemoveCodes(all: true)); // while the token is still here
        _db.SetConfig("telegram_token", "");
        _db.SetConfig("telegram_chat", "");
        CommandsOff();
        _db.SetConfig("telegram_menu", ""); // without the token it cannot be taken down
        _lines.Clear();
        Problem = "";
    }

    // Readable only by this Windows account, so a copy of the data folder does not give the bot away
    private static string Protect(string value) =>
        Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(value), null, DataProtectionScope.CurrentUser));

    private string? Secret(string name)
    {
        if (_db.GetConfig(name) is not { Length: > 0 } stored) return null;
        try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(stored), null, DataProtectionScope.CurrentUser)); }
        catch (Exception ex) when (ex is CryptographicException or FormatException) { return null; }
    }

    // ── The note a paired browser looks up ───────────────────────────────────

    private ECDsa Signer()
    {
        var signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        if (Secret("find_signing_key") is { } saved) signer.ImportPkcs8PrivateKey(Convert.FromBase64String(saved), out _);
        else _db.SetConfig("find_signing_key", Protect(Convert.ToBase64String(signer.ExportPkcs8PrivateKey())));
        return signer;
    }

    /// <summary>Given to a browser over the encrypted link, so it can tell this PC's notes from forged ones.</summary>
    public string? PublicKey
    {
        get
        {
            if (!FindLink) return null;
            using var signer = Signer();
            return Convert.ToBase64String(signer.ExportSubjectPublicKeyInfo());
        }
    }

    private static string LinkSafe(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>The name on ntfy.sh, known only to whoever holds the encryption key.</summary>
    public static string Topic(string key) => "dh" + LinkSafe(SHA256.HashData(Encoding.UTF8.GetBytes("dhurta-topic|" + key)))[..40];

    private string Seal(string key, string url)
    {
        var plain = JsonSerializer.SerializeToUtf8Bytes(new { u = url, t = DateTimeOffset.UtcNow.ToUnixTimeSeconds() });
        var packet = new byte[12 + plain.Length + 16];
        RandomNumberGenerator.Fill(packet.AsSpan(0, 12));
        using (var aes = new AesGcm(SHA256.HashData(Encoding.UTF8.GetBytes("dhurta-find|" + key)), 16))
            aes.Encrypt(packet.AsSpan(0, 12), plain, packet.AsSpan(12, plain.Length), packet.AsSpan(12 + plain.Length));
        using var signer = Signer();
        return LinkSafe(packet) + "." + LinkSafe(signer.SignData(packet, HashAlgorithmName.SHA256));
    }

    // ── Sending ──────────────────────────────────────────────────────────────

    private void Note(string evt, ClientInfo client)
    {
        if (!TelegramOn || !TelegramAlerts) return;
        if (client.Device == "Guard") return; // Guard mode sends its own message
        var from = client.Ip.Length > 0 ? $" ({client.Device}, {client.Ip})" : $" ({client.Device})";
        _lines.Enqueue($"{DateTime.Now:dd MMM HH:mm}  {evt}{from}");
        while (_lines.Count > MostWaiting) _lines.TryDequeue(out _);
    }

    /// <summary>Sends whatever is due. Anything that fails is tried again on a later turn.</summary>
    /// <summary>Something Guard mode noticed: told at once, with the picture if the owner chose that.</summary>
    // Guard alerts wait here until Telegram takes them, so an internet cut does not lose them.
    // Kept in memory: what is noticed is saved on the PC either way
    private sealed record Alert(string Text, byte[]? Picture, string? Clip, bool Late = false);
    private readonly List<Alert> _alerts = [];
    private readonly SemaphoreSlim _delivering = new(1);
    private const int AlertsKept = 60;

    public Task Guard(string what, byte[]? jpeg, string? clip = null)
    {
        if (!TelegramOn) return Task.CompletedTask;
        var text = $"{Environment.MachineName}: {what}  ({DateTime.Now:dd MMM HH:mm:ss})";
        lock (_alerts)
        {
            if (clip is not null) _alerts.Add(new Alert(text, null, clip));
            if (jpeg is not null) _alerts.Add(new Alert(text, jpeg, null));
            if (clip is null && jpeg is null) _alerts.Add(new Alert(text, null, null));
            while (_alerts.Count > AlertsKept) _alerts.RemoveAt(0);
        }
        return Deliver();
    }

    private async Task Deliver()
    {
        if (!await _delivering.WaitAsync(0)) return;
        try
        {
            while (true)
            {
                Alert next;
                lock (_alerts)
                {
                    if (_alerts.Count == 0) return;
                    next = _alerts[0];
                }
                if (!TelegramOn || Secret("telegram_token") is not { } token)
                {
                    lock (_alerts) _alerts.Clear();
                    return;
                }
                try { await SendAlert(token, next); }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
                {
                    if (next.Late) return;
                    AppLog.Write("WARN", "Messages", "Could not send a Guard alert; it will be tried again.");
                    lock (_alerts)
                        if (_alerts.Count > 0 && ReferenceEquals(_alerts[0], next))
                            _alerts[0] = next with { Late = true, Text = next.Text + "\nSent late: it could not be sent at the time." };
                    return;
                }
                lock (_alerts)
                    if (_alerts.Count > 0 && ReferenceEquals(_alerts[0], next)) _alerts.RemoveAt(0);
            }
        }
        finally { _delivering.Release(); }
    }

    // Telegram busy or down is worth another try; any other refusal would only be refused again
    private static void TryLater(HttpResponseMessage response)
    {
        if ((int)response.StatusCode is 429 or >= 500) throw new HttpRequestException("Telegram is busy.");
    }

    private async Task SendAlert(string token, Alert alert)
    {
        var (text, jpeg, clip, _) = alert;
        if (clip is not null) { await SendClip(token, clip, text); return; }
        if (jpeg is null) { await Send(text); return; }
        using var picture = new ByteArrayContent(jpeg);
        picture.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/jpeg");
        using var form = new MultipartFormDataContent
        {
            { new StringContent(TelegramChat), "chat_id" },
            { new StringContent("true"), "protect_content" },
            { new StringContent(text), "caption" },
            { picture, "photo", "guard.jpg" },
        };
        using var response = await _http.PostAsync($"{TelegramBase}/bot{token}/sendPhoto", form);
        if (response.IsSuccessStatusCode) AppLog.Write("INFO", "Messages", "Sent a Guard alert with its picture");
        else
        {
            TryLater(response);
            AppLog.Write("WARN", "Messages", $"Telegram refused the Guard picture ({(int)response.StatusCode})");
            await Send(text + "\nThe picture could not be sent.");
        }
    }

    private async Task SendClip(string token, string path, string text)
    {
        byte[] bytes;
        try { bytes = await File.ReadAllBytesAsync(path); }
        catch (IOException) { await Send(text + "\nThe recording could not be read."); return; }
        var (method, field, kind) = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".mp3" => ("sendAudio", "audio", "audio/mpeg"),
            ".mp4" => ("sendVideo", "video", "video/mp4"),
            _ => ("sendDocument", "document", "audio/wav"),
        };
        using var sound = new ByteArrayContent(bytes);
        sound.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(kind);
        using var form = new MultipartFormDataContent
        {
            { new StringContent(TelegramChat), "chat_id" },
            { new StringContent("true"), "protect_content" },
            { new StringContent(text), "caption" },
            { sound, field, Path.GetFileName(path) },
        };
        using var response = await _http.PostAsync($"{TelegramBase}/bot{token}/{method}", form);
        if (response.IsSuccessStatusCode) AppLog.Write("INFO", "Messages", $"Sent a Guard {(field == "video" ? "video" : "sound clip")}");
        else
        {
            TryLater(response);
            AppLog.Write("WARN", "Messages", $"Telegram refused the recording ({(int)response.StatusCode})");
            await Send(text + "\nThe recording could not be sent.");
        }
    }

    public async Task Tick()
    {
        if (!await _busy.WaitAsync(0)) return;
        try
        {
            var url = Address();
            // Separately: one service being unreachable must not hold up the other
            await Try(() => PostNote(url));
            await Try(Deliver);
            await Try(() => Telegram(url));
        }
        finally { _busy.Release(); }
    }

    private async Task Try(Func<Task> work)
    {
        try { await work(); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            Problem = "Could not send; will try again when the network allows.";
        }
        // Said on the PC instead of being lost without a trace
        catch (Exception ex) { Problem = $"Messages hit a problem: {ex.Message}"; }
    }

    private async Task PostNote(string? url)
    {
        if (url is null || !FindLink || DateTime.UtcNow < _noteAfter) return;
        var key = _key.Text;
        var now = url + "|" + key;
        if (now == _posted && DateTime.UtcNow - _postedAt <= Repost) return;
        _noteAfter = DateTime.UtcNow.Add(Backoff); // lifted again if it works
        using var response = await _http.PostAsync($"{NtfyBase}/{Topic(key)}", new StringContent(Seal(key, url)));
        if (response.IsSuccessStatusCode) { _posted = now; _postedAt = DateTime.UtcNow; _noteAfter = default; Problem = ""; AppLog.Write("INFO", "Messages", "Posted the new address to ntfy.sh"); }
        else Problem = $"ntfy.sh refused the note ({(int)response.StatusCode}).";
    }

    private async Task Telegram(string? url)
    {
        if (!TelegramOn) return;
        if (DateTime.UtcNow >= _sendAfter)
        {
            await RemoveCodes();
            if (url is not null && url != _told
                && await Send($"Dhurta Host on {Environment.MachineName} is online.\n{url}\n\nOpen it on a paired device and sign in.")) _told = url;

            if (!_lines.IsEmpty)
            {
                var batch = _lines.Take(15).ToList();
                if (await Send($"{Environment.MachineName}:\n{string.Join("\n", batch)}"))
                    foreach (var _ in batch) _lines.TryDequeue(out var _);
            }
            await ShowMenu();
        }
        if (TelegramCommands && !Paused) await Listen(url);
    }

    private async Task<bool> Send(string text, object? markup = null)
    {
        if (Secret("telegram_token") is not { } token) return false;
        using var response = await _http.PostAsJsonAsync($"{TelegramBase}/bot{token}/sendMessage",
            new { chat_id = TelegramChat, text, disable_web_page_preview = true, reply_markup = markup ?? (TelegramCommands ? Buttons : null) },
            WithoutNulls);
        Problem = response.IsSuccessStatusCode ? "" : $"Telegram refused the message ({(int)response.StatusCode}). Check the token and chat number.";
        if (!response.IsSuccessStatusCode) _sendAfter = DateTime.UtcNow.Add(Backoff);
        if (response.IsSuccessStatusCode) AppLog.Write("INFO", "Messages", "Sent a Telegram message");
        return response.IsSuccessStatusCode;
    }

    /// <summary>Sends a first message with details that are not saved yet. Returns what went wrong, or null.</summary>
    public async Task<string?> Test(string token, string chat)
    {
        try
        {
            using var response = await _http.PostAsJsonAsync($"{TelegramBase}/bot{token}/sendMessage",
                new { chat_id = chat, text = $"Dhurta Host on {Environment.MachineName} can now message you here." });
            return response.IsSuccessStatusCode ? null : "Telegram did not accept it. Check the token and chat number, and press Start in your bot first.";
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { return "Telegram could not be reached."; }
    }

    /// <summary>The latest private chat that wrote to the bot, so the owner need not look up the number.</summary>
    public async Task<(string Chat, string Name)?> FindChat(string token)
    {
        try
        {
            using var answer = JsonDocument.Parse(await _http.GetStringAsync($"{TelegramBase}/bot{token}/getUpdates"));
            (string, string)? found = null;
            foreach (var update in answer.RootElement.GetProperty("result").EnumerateArray())
            {
                if (!update.TryGetProperty("message", out var message)) continue;
                var chat = message.GetProperty("chat");
                if (chat.GetProperty("type").GetString() != "private") continue;
                var name = chat.TryGetProperty("first_name", out var first) ? first.GetString() ?? "" : "";
                if (chat.TryGetProperty("username", out var user)) name += $" (@{user.GetString()})";
                found = (chat.GetProperty("id").GetInt64().ToString(), name);
            }
            return found;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException) { return null; }
    }

    public void Dispose()
    {
        _log.Added -= Note;
        _timer?.Dispose();
        _http.Dispose();
    }
}
