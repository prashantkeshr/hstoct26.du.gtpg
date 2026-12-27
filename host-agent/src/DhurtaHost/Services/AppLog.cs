using System.Text.RegularExpressions;

namespace DhurtaHost.Services;

/// <summary>
/// What the app has been doing, kept on this PC only. Two files of half the limit each: when the
/// newer one fills up it replaces the older one, so the oldest lines go by themselves.
/// </summary>
public static partial class AppLog
{
    private const int LongestEntry = 4000;
    private static readonly object Gate = new();
    private static string _last = "";
    private static int _repeats;

    public static string Folder => Path.Combine(DatabaseService.DataDirectory, "logs");
    private static string Current => Path.Combine(Folder, "app.log");
    private static string Older => Path.Combine(Folder, "app.old.log");

    public static long Limit { get; private set; } = 5 * 1024 * 1024;

    public static void SetLimit(long bytes)
    {
        lock (Gate)
        {
            Limit = bytes;
            // A smaller limit takes effect at once
            Try(() => { if (new FileInfo(Older) is { Exists: true } old && old.Length > Limit / 2) old.Delete(); });
            Try(() => { if (new FileInfo(Current) is { Exists: true } now && now.Length > Limit / 2) now.Delete(); });
        }
    }

    public static void Write(string level, string source, string message)
    {
        message = Scrub(message);
        if (message.Length > LongestEntry) message = message[..LongestEntry] + "…";
        lock (Gate)
        {
            // Something failing every frame must not push everything else out
            var entry = $"{level,-4} {source}: {message}";
            if (entry == _last) { _repeats++; return; }
            var text = _repeats > 0 ? $"{Stamp()}      (the line above happened {_repeats} more times){Environment.NewLine}" : "";
            (_last, _repeats) = (entry, 0);
            text += $"{Stamp()} {entry}{Environment.NewLine}";
            Try(() =>
            {
                Directory.CreateDirectory(Folder);
                if (new FileInfo(Current) is { Exists: true } file && file.Length + text.Length > Limit / 2) File.Move(Current, Older, overwrite: true);
                File.AppendAllText(Current, text);
            });
        }
    }

    /// <summary>The newest part of the log, oldest line first.</summary>
    public static string Read(int most = 400_000)
    {
        lock (Gate)
        {
            var text = "";
            Try(() => text = (File.Exists(Older) ? File.ReadAllText(Older) : "") + (File.Exists(Current) ? File.ReadAllText(Current) : ""));
            if (text.Length <= most) return text;
            var from = text.IndexOf('\n', text.Length - most);
            return text[(from + 1)..];
        }
    }

    public static void Clear()
    {
        lock (Gate)
        {
            (_last, _repeats) = ("", 0);
            Try(() => File.Delete(Older));
            Try(() => File.Delete(Current));
        }
    }

    private static string Stamp() => DateTime.Now.ToString("dd MMM HH:mm:ss");

    // A log gets copied and shared, so nothing that opens anything may be in it
    public static string Scrub(string text) => Secrets().Replace(text, "[hidden]");

    [GeneratedRegex(@"\d{5,}:[\w-]{30,}|eyJ[\w-]+\.[\w-]+\.[\w-]+|rt_[A-Za-z0-9+/=]{20,}|dh_[A-Z2-7]{40,}|(?<=[#&?]key=)[\w-]+|(?<=//)[\w-]+(?=\.trycloudflare\.com)")]
    private static partial Regex Secrets();

    private static void Try(Action work)
    {
        try { work(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // logging never stops the app
    }
}

/// <summary>Sends the app's own messages, and the framework's warnings, to the log file.</summary>
public sealed class AppLogProvider : ILoggerProvider
{
    public ILogger CreateLogger(string category) => new Logger(category);
    public void Dispose() { }

    private sealed class Logger(string category) : ILogger
    {
        // The framework's ordinary chatter includes addresses of single requests
        private readonly LogLevel _least = category.StartsWith("Microsoft") || category.StartsWith("System")
            ? LogLevel.Warning : LogLevel.Information;
        private readonly string _source = category.Split('.')[^1].Replace("Service", "");

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => level >= _least && level != LogLevel.None;

        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? error, Func<TState, Exception?, string> format)
        {
            if (!IsEnabled(level)) return;
            var short_ = level switch { LogLevel.Warning => "WARN", LogLevel.Error or LogLevel.Critical => "ERR", _ => "INFO" };
            AppLog.Write(short_, _source, error is null ? format(state, error) : $"{format(state, error)} | {error.GetType().Name}: {error.Message}");
        }
    }
}
