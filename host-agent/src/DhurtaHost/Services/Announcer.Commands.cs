using System.Text.Json;

namespace DhurtaHost.Services;

/// <summary>
/// Messages the owner sends to their bot. Anything that changes or reveals something needs a current
/// code from an authenticator app, which then keeps the bot open for a while.
/// </summary>
public sealed partial class Announcer
{
    private const int MostWrongCodes = 5;
    private static readonly TimeSpan Pause = TimeSpan.FromMinutes(15);
    private const string Help = "/status: is it running, and the link\n/devices: who is connected\n/history: recent activity\n"
        + "/disconnect: end every connection\n/lock: lock Windows\n/off and /on: remote access\n/restart: restart Dhurta Host\n/end: close this unlock";

    private DateTime _unlockedUntil, _pausedUntil;
    private int _wrongCodes;
    private string _waiting = ""; // the command that asked for a code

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
        _wrongCodes = 0;
        _pausedUntil = default;
        return true;
    }

    public void CommandsOff()
    {
        _db.SetConfig("telegram_code", "");
        CloseUnlock();
    }

    private void CloseUnlock() => (_unlockedUntil, _waiting) = (default, "");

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
        var messages = new List<string>();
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
                messages.Add(text.GetString()?.Trim().ToLowerInvariant() ?? "");
            }
            // Saved before acting, so the restarted app does not obey the same message again
            if (next != from) _db.SetConfig("telegram_offset", next.ToString());
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) { return; }

        foreach (var message in messages)
            if (!await Obey(message, url)) break;
    }

    /// <summary>False when nothing after this message should be looked at.</summary>
    private async Task<bool> Obey(string message, string? url)
    {
        var digits = message.Replace(" ", "");
        if (digits.Length == 6 && digits.All(char.IsAsciiDigit)) return await TryCode(digits, url);

        switch (message)
        {
            case "/status":
                await Send($"Dhurta Host on {Environment.MachineName} is running.\n{url ?? "No internet link right now."}");
                return true;
            case "/end":
                CloseUnlock();
                await Send("Closed. A code is needed again.");
                return true;
            case "/devices" or "/history" or "/disconnect" or "/lock" or "/off" or "/on" or "/restart":
                if (UtcNow < _unlockedUntil) return await Run(message);
                _waiting = message;
                await Send("Send the 6-digit code from your authenticator app.");
                return true;
            default:
                await Send(Help);
                return true;
        }
    }

    private async Task<bool> TryCode(string code, string? url)
    {
        if (UtcNow < _pausedUntil) { await Send("Too many wrong codes. Try again in 15 minutes."); return true; }
        var right = Secret("telegram_code") is { } secret && SecurityService.Match(secret, code) is { } step
            && !(long.TryParse(_db.GetConfig("telegram_code_last"), out var last) && step <= last) && Used(step);
        if (!right)
        {
            _log.Add("Wrong Telegram code", new ClientInfo("", "Telegram"));
            if (++_wrongCodes >= MostWrongCodes) { _wrongCodes = 0; _pausedUntil = UtcNow + Pause; CloseUnlock(); }
            await Send("That code is not right, or was already used.");
            return true;
        }
        _wrongCodes = 0;
        _unlockedUntil = UtcNow.AddMinutes(UnlockMinutes);
        _log.Add("Telegram commands unlocked", new ClientInfo("", "Telegram"));
        var next = _waiting;
        _waiting = "";
        if (next.Length > 0) return await Run(next);
        await Send($"Unlocked for {UnlockMinutes} minutes.\n{Help}");
        return true;
    }

    // A code works once
    private bool Used(long step)
    {
        _db.SetConfig("telegram_code_last", step.ToString());
        return true;
    }

    private async Task<bool> Run(string command)
    {
        _log.Add($"Telegram command {command}", new ClientInfo("", "Telegram"));
        if (command == "/restart")
        {
            await Send($"Restarting Dhurta Host on {Environment.MachineName}. The new link follows when it is back.");
            RestartAsked?.Invoke();
            return false;
        }
        await Send(Perform?.Invoke(command) ?? "Dhurta Host could not do that.");
        return true;
    }
}
