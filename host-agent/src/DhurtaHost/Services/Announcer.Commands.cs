using System.Net.Http.Headers;
using System.Text.Json;
using QRCoder;

namespace DhurtaHost.Services;

/// <summary>
/// Messages the owner sends to their bot. Anything that changes or reveals something needs a current
/// code from an authenticator app, which then keeps the bot open for a while.
/// </summary>
public sealed partial class Announcer
{
    private const int MostWrongCodes = 5, TooManyWrongCodes = 10;
    private static readonly TimeSpan Pause = TimeSpan.FromMinutes(15);
    private const string Help = "/status: is it running, and the link\n/qr: QR code to connect a device\n/devices: who is connected\n/history: recent activity\n"
        + "/disconnect: end every connection\n/lock: lock Windows\n/lockpc: lock Windows with the camera password\n/off and /on: remote access\n/restart: restart Dhurta Host\n/reboot: restart the PC\n/end: close this unlock";

    // Shown in the bot's menu, and as buttons under the message box
    private static readonly (string Command, string About)[] Menu =
    [
        ("status", "Is it running, and the link"), ("qr", "QR code to connect a device"), ("devices", "Who is connected"), ("history", "Recent activity"),
        ("disconnect", "End every connection"), ("lock", "Lock Windows"), ("lockpc", "Lock with the camera password"), ("end", "Ask for a code again"),
        ("off", "Turn remote access off"), ("on", "Turn remote access on"), ("restart", "Restart Dhurta Host"), ("reboot", "Restart the PC"),
    ];
    private static readonly object Buttons = new
    {
        keyboard = Menu.Chunk(3).Select(row => row.Select(c => new { text = "/" + c.Command })),
        resize_keyboard = true,
        is_persistent = true,
    };

    private DateTime _unlockedUntil, _pausedUntil;
    private string _waiting = ""; // the command that asked for a code
    private DateTime _waitingUntil;
    private DateTime _passwordUntil, _passwordAsked; // /lockpc waits for the camera password

    /// <summary>Says why a camera password is refused, or null when it is right.</summary>
    public Func<string, string?>? CameraPassword { get; set; }

    public DateTime Clock { get; set; } // a test moves time on; zero means now
    private DateTime UtcNow => Clock == default ? DateTime.UtcNow : Clock;

    public event Action? RestartAsked;
    /// <summary>Does a command on the PC and returns what to reply.</summary>
    public Func<string, string>? Perform { get; set; }

    /// <summary>The bot takes commands only once an authenticator app has been set up for it.</summary>
    public bool TelegramCommands => TelegramOn && Secret("telegram_code") is not null;

    public int UnlockMinutes => int.TryParse(_db.GetConfig("telegram_minutes"), out var m) && m is >= 1 and <= 60 ? m : 10;

    /// <summary>Saves the secret if the code proves the authenticator app has it.</summary>
    public bool EnableCommands(string secret, string code, int minutes)
    {
        if (SecurityService.Match(secret, code.Replace(" ", "")) is not { } step) return false;
        _db.SetConfig("telegram_code", Protect(secret));
        _db.SetConfig("telegram_code_last", step.ToString());
        _db.SetConfig("telegram_minutes", minutes.ToString());
        CloseUnlock();
        _db.SetConfig("telegram_wrong", "0");
        _pausedUntil = default;
        return true;
    }

    public void CommandsOff()
    {
        _db.SetConfig("telegram_code", "");
        CloseUnlock();
    }

    private void CloseUnlock() => (_unlockedUntil, _waiting, _passwordUntil) = (default, "", default);

    // Puts the menu and buttons into the owner's chat, and takes them away when commands are turned off
    private async Task ShowMenu()
    {
        // The number goes up when the list changes, so an older menu is replaced
        var want = TelegramCommands ? $"{TelegramChat}|4" : "";
        var shown = _db.GetConfig("telegram_menu") ?? "";
        if (want == shown || Secret("telegram_token") is not { } token) return;
        var scope = new { type = "chat", chat_id = (want.Length > 0 ? want : shown).Split('|')[0] };
        using var response = want.Length > 0
            ? await _http.PostAsJsonAsync($"{TelegramBase}/bot{token}/setMyCommands",
                new { scope, commands = Menu.Select(c => new { command = c.Command, description = c.About }) })
            : await _http.PostAsJsonAsync($"{TelegramBase}/bot{token}/deleteMyCommands", new { scope });
        if (!response.IsSuccessStatusCode) return;
        _db.SetConfig("telegram_menu", want);
        await Send(want.Length > 0 ? "Commands are on. Tap one below; you will be asked for a code when it is needed."
            : "Commands are off.", want.Length > 0 ? Buttons : new { remove_keyboard = true });
    }

    // Only the saved private chat is obeyed, and only while the message is fresh
    private async Task Listen(string? url)
    {
        if (Secret("telegram_token") is not { } token) return;
        var from = long.TryParse(_db.GetConfig("telegram_offset"), out var saved) ? saved : 0;
        using var response = await _http.GetAsync($"{TelegramBase}/bot{token}/getUpdates?offset={from}");
        if (!response.IsSuccessStatusCode)
        {
            if (response.StatusCode == System.Net.HttpStatusCode.Conflict)
                Problem = "Something else is reading this bot's messages. Give each PC its own bot.";
            return;
        }
        // Telegram's clock, so a PC with a wrong time still tells old messages from new
        var now = (response.Headers.Date ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds();
        var messages = new List<(string Text, long Id)>();
        try
        {
            using var answer = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var next = from;
            foreach (var update in answer.RootElement.GetProperty("result").EnumerateArray())
            {
                next = Math.Max(next, update.GetProperty("update_id").GetInt64() + 1);
                if (!update.TryGetProperty("message", out var message) || !message.TryGetProperty("text", out var text)) continue;
                var chat = message.GetProperty("chat");
                if (chat.GetProperty("type").GetString() != "private" || chat.GetProperty("id").GetInt64().ToString() != TelegramChat) continue;
                if (now - message.GetProperty("date").GetInt64() > 120) continue;
                messages.Add((text.GetString()?.Trim() ?? "", message.TryGetProperty("message_id", out var number) ? number.GetInt64() : 0));
            }
            // Saved before acting, so the restarted app does not obey the same message again
            if (next != from) _db.SetConfig("telegram_offset", next.ToString());
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) { return; }

        foreach (var (text, id) in messages)
            if (!await Obey(text, id, url)) break;
    }

    /// <summary>False when nothing after this message should be looked at.</summary>
    private async Task<bool> Obey(string sent, long id, string? url)
    {
        // A password keeps its capitals; commands do not care about them
        var message = sent.ToLowerInvariant();
        if (message.StartsWith("/lockpc ", StringComparison.Ordinal)) { await LockWith(sent[8..].Trim(), id); return true; }
        if (message.StartsWith('/')) _passwordUntil = _passwordAsked = default;
        else if (UtcNow < _passwordUntil) { await LockWith(sent, id); return true; }
        else if (UtcNow < _passwordAsked.AddMinutes(30))
        {
            // Very likely the password, sent too late: it must not stay in the chat either
            _passwordAsked = default;
            await Forget(id);
            await Send("That came too late. Send /lockpc again.");
            return true;
        }
        var digits = message.Replace(" ", "");
        if (digits.Length == 6 && digits.All(char.IsAsciiDigit)) return await TryCode(digits, url);

        switch (message)
        {
            case "/status":
                await Send($"Dhurta Host on {Environment.MachineName} is running.\n{url ?? "No internet link right now."}");
                return true;
            case "/lockpc":
                (_passwordUntil, _passwordAsked) = (UtcNow.AddMinutes(2), UtcNow);
                await Send("Send the camera password. I delete your message once I have read it.");
                return true;
            case "/end":
                CloseUnlock();
                await Send("Closed. A code is needed again.");
                return true;
            case "/qr" or "/devices" or "/history" or "/disconnect" or "/lock" or "/off" or "/on" or "/restart" or "/reboot":
                if (UtcNow < _unlockedUntil) return await Run(message, url);
                (_waiting, _waitingUntil) = (message, UtcNow.AddMinutes(2));
                await Send("Send the 6-digit code from your authenticator app.");
                return true;
            default:
                await Send(Help);
                return true;
        }
    }

    // Locking only protects the PC, so the camera password is enough: no authenticator code
    private async Task LockWith(string password, long id)
    {
        _passwordUntil = _passwordAsked = default;
        await Forget(id);
        var refusal = CameraPassword is null ? "Dhurta Host could not check that." : CameraPassword(password);
        if (refusal is not null)
        {
            _log.Add("Camera password refused for /lockpc", new ClientInfo("", "Telegram"));
            await Send(refusal);
            return;
        }
        _log.Add("Telegram command /lockpc", new ClientInfo("", "Telegram"));
        await Send(Perform?.Invoke("/lock") ?? "Dhurta Host could not do that.");
    }

    // Takes a message with a password in it out of the chat
    private async Task Forget(long id)
    {
        if (Secret("telegram_token") is not { } token) return;
        var gone = false;
        try
        {
            using var response = await _http.PostAsJsonAsync($"{TelegramBase}/bot{token}/deleteMessage", new { chat_id = TelegramChat, message_id = id });
            gone = response.IsSuccessStatusCode;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { }
        if (!gone) await Send("I could not delete your message. Delete it yourself.");
    }

    private async Task<bool> TryCode(string code, string? url)
    {
        if (UtcNow < _pausedUntil) { await Send("Too many wrong codes. Try again in 15 minutes."); return true; }
        var right = Secret("telegram_code") is { } secret && SecurityService.Match(secret, code) is { } step
            && !(long.TryParse(_db.GetConfig("telegram_code_last"), out var last) && step <= last) && Used(step);
        if (!right)
        {
            _log.Add("Wrong Telegram code", new ClientInfo("", "Telegram"));
            // Counted until a right code, and kept across restarts
            var wrong = (int.TryParse(_db.GetConfig("telegram_wrong"), out var before) ? before : 0) + 1;
            _db.SetConfig("telegram_wrong", wrong.ToString());
            if (wrong >= TooManyWrongCodes)
            {
                _log.Add("Telegram commands turned off after wrong codes", new ClientInfo("", "Telegram"));
                await Send("Too many wrong codes. Commands are now off; turn them on again in Dhurta Host on the PC.");
                CommandsOff();
                return false;
            }
            if (wrong % MostWrongCodes == 0) { _pausedUntil = UtcNow + Pause; CloseUnlock(); }
            await Send("That code is not right, or was already used.");
            return true;
        }
        _db.SetConfig("telegram_wrong", "0");
        _unlockedUntil = UtcNow.AddMinutes(UnlockMinutes);
        _log.Add("Telegram commands unlocked", new ClientInfo("", "Telegram"));
        // An old request is not carried out by a code typed much later
        var next = UtcNow < _waitingUntil ? _waiting : "";
        _waiting = "";
        if (next.Length > 0) return await Run(next, url);
        await Send($"Unlocked for {UnlockMinutes} minutes.\n{Help}");
        return true;
    }

    // ── The QR code ──────────────────────────────────────────────────────────

    public static readonly TimeSpan CodeShownFor = TimeSpan.FromMinutes(2);
    private const string SentCodes = "telegram_qr"; // messages still to be removed, as number:when

    // The same code the window shows. It carries the encryption key, so it does not stay in the chat
    private async Task SendCode(string? url)
    {
        if (url is null) { await Send("No internet link right now, so there is nothing to scan."); return; }
        if (Secret("telegram_token") is not { } token) return;

        var link = $"{Tray.MainForm.WebAppUrl}#host={Uri.EscapeDataString(url)}&key={_key.Text}";
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(link, QRCodeGenerator.ECCLevel.M);
        var picture = new ByteArrayContent(new PngByteQRCode(data).GetGraphic(8));
        picture.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        using var form = new MultipartFormDataContent
        {
            { new StringContent(TelegramChat), "chat_id" },
            { new StringContent("true"), "protect_content" }, // cannot be forwarded or saved from the chat
            { new StringContent($"Scan with the device you want to connect, then sign in. Removed in {(int)CodeShownFor.TotalMinutes} minutes."), "caption" },
            { picture, "photo", "dhurta.png" },
        };
        using var response = await _http.PostAsync($"{TelegramBase}/bot{token}/sendPhoto", form);
        if (!response.IsSuccessStatusCode) { await Send("Telegram did not accept the picture. Try again."); return; }
        try
        {
            using var answer = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var id = answer.RootElement.GetProperty("result").GetProperty("message_id").GetInt64();
            var waiting = _db.GetConfig(SentCodes);
            _db.SetConfig(SentCodes, $"{(waiting is { Length: > 0 } ? waiting + "," : "")}{id}:{(UtcNow + CodeShownFor).Ticks}");
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            await Send("Delete that picture yourself: it could not be noted for removal.");
        }
    }

    // Kept in the database, so a restart does not leave a picture behind
    private async Task RemoveCodes(bool all = false)
    {
        if (_db.GetConfig(SentCodes) is not { Length: > 0 } waiting || Secret("telegram_token") is not { } token) return;
        var chat = TelegramChat; // read before the first wait: "Turn Telegram off" clears it
        foreach (var entry in waiting.Split(','))
        {
            var parts = entry.Split(':');
            if (parts.Length != 2 || !long.TryParse(parts[0], out var id) || !long.TryParse(parts[1], out var due)) continue;
            if (!all && UtcNow.Ticks < due) continue;
            using var response = await _http.PostAsJsonAsync($"{TelegramBase}/bot{token}/deleteMessage", new { chat_id = chat, message_id = id });
            // "Bad request" means it is already gone, or too old to remove: either way, stop trying
            if (!response.IsSuccessStatusCode && response.StatusCode != System.Net.HttpStatusCode.BadRequest) continue;
            var left = (_db.GetConfig(SentCodes) ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Where(e => e != entry);
            _db.SetConfig(SentCodes, string.Join(",", left));
        }
    }

    // A code works once
    private bool Used(long step)
    {
        _db.SetConfig("telegram_code_last", step.ToString());
        return true;
    }

    private async Task<bool> Run(string command, string? url)
    {
        _log.Add($"Telegram command {command}", new ClientInfo("", "Telegram"));
        if (command == "/restart")
        {
            await Send($"Restarting Dhurta Host on {Environment.MachineName}. The new link follows when it is back.");
            RestartAsked?.Invoke();
            return false;
        }
        if (command == "/qr") { await SendCode(url); return true; }
        await Send(Perform?.Invoke(command) ?? "Dhurta Host could not do that.");
        return true;
    }
}
