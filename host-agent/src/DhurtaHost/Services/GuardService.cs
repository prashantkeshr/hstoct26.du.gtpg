using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace DhurtaHost.Services;

public sealed record GuardSettings(
    bool On = false, string[]? Cameras = null, bool Noise = true, string Level = "medium",
    int QuietMinutes = 5, bool Photo = false, int Megabytes = 200)
{
    public string[] Cameras { get; init; } = Cameras ?? [];
}

public sealed record GuardEvent(DateTime At, string What, string Photo);

/// <summary>
/// Watches the chosen cameras for movement and the microphone for noise while the owner is away.
/// Off until the owner turns it on. Snapshots stay on this PC, up to a size limit.
/// </summary>
public sealed class GuardService : IDisposable
{
    private const int Wide = 64, High = 48, Kept = 200, SampleMs = 500, StaleMs = 15_000;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly DatabaseService _db;
    private readonly CameraService _camera;
    private readonly MicrophoneService _microphone;
    private readonly AccessLog _log;
    private readonly object _devices = new(); // opening a camera takes seconds: one change at a time
    private readonly object _seen = new();    // what the detectors remember
    private readonly object _files = new();   // the list of events and the snapshots
    private readonly List<Eye> _eyes = [];
    private readonly Dictionary<string, DateTime> _told = [], _kept = [];
    // However often alerts are wanted, what happens is saved, though not a picture every second
    private static readonly TimeSpan KeepEvery = TimeSpan.FromSeconds(10);
    private Action<byte[]>? _ear;
    private System.Threading.Timer? _timer;
    private DateTime _armedAt;
    private double _floor;
    private int _loud;
    private bool _armed;

    private sealed class Eye(string name)
    {
        public readonly string Name = name;
        public Action<byte[]>? Listener;
        public byte[]? Before, Last;
        public long Sampled, Seen;
        public int Moved;
        public bool Seeing;
    }

    /// <summary>What happened, and a picture if the owner wants one sent.</summary>
    public event Action<string, byte[]?>? Noticed;

    /// <summary>Why something chosen is not being watched; empty when all is well.</summary>
    public string Problem { get; private set; } = "";

    public DateTime Clock { get; set; } // a test moves time on; zero means now
    private DateTime UtcNow => Clock == default ? DateTime.UtcNow : Clock;

    public GuardService(DatabaseService db, CameraService camera, MicrophoneService microphone, AccessLog log) =>
        (_db, _camera, _microphone, _log) = (db, camera, microphone, log);

    public static string Folder => Path.Combine(DatabaseService.DataDirectory, "guard");
    private static string Index => Path.Combine(Folder, "events.json");

    public GuardSettings Settings
    {
        get
        {
            try { return JsonSerializer.Deserialize<GuardSettings>(_db.GetConfig("guard") ?? "{}", Json) ?? new(); }
            catch (JsonException) { return new(); }
        }
    }

    public bool On => Settings.On;

    private static GuardSettings Clean(GuardSettings s) => s with
    {
        Cameras = s.Cameras.Distinct().Take(8).ToArray(),
        Level = s.Level is "low" or "high" ? s.Level : "medium",
        QuietMinutes = Math.Clamp(s.QuietMinutes, 1, 60),
        Megabytes = Math.Clamp(s.Megabytes, 20, 2000),
    };

    /// <summary>Saves the choices and starts or stops watching. The delay lets whoever turned it on leave the room.</summary>
    public void Apply(GuardSettings settings, TimeSpan delay)
    {
        _db.SetConfig("guard", JsonSerializer.Serialize(Clean(settings), Json));
        Start(delay);
    }

    public void TurnOff() => Apply(Settings with { On = false }, TimeSpan.Zero);

    /// <summary>Starts watching what is saved, or stops. Safe to call again.</summary>
    public void Start(TimeSpan delay)
    {
        lock (_devices)
        {
            StopDevices();
            var settings = Settings;
            Problem = "";
            if (!settings.On) return;
            lock (_seen) { _armedAt = UtcNow + delay; _armed = true; _told.Clear(); _kept.Clear(); _floor = 0; _loud = 0; }

            var names = settings.Cameras.Length > 0 ? CameraService.Cameras() : [];
            foreach (var name in settings.Cameras)
            {
                var index = names.ToList().IndexOf(name);
                if (index < 0) { Problem = $"{name} is not connected."; continue; }
                var eye = new Eye(name) { Seen = Environment.TickCount64 };
                eye.Listener = packet => See(eye, packet);
                lock (_seen) _eyes.Add(eye);
                if (_camera.Watch(eye.Listener, index, "guard") is { } problem) Problem = problem;
            }
            if (settings.Noise)
            {
                _ear = OnSound;
                if (!_microphone.Subscribe(_ear)) Problem = "The microphone could not be opened.";
            }
            _timer = new System.Threading.Timer(_ => Revive(), null, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10));
        }
    }

    private void StopDevices()
    {
        _timer?.Dispose();
        _timer = null;
        List<Eye> eyes;
        lock (_seen) { eyes = [.. _eyes]; _eyes.Clear(); _armed = false; }
        foreach (var eye in eyes) _camera.Unwatch(eye.Listener!);
        if (_ear is not null) _microphone.Unsubscribe(_ear);
        _ear = null;
    }

    // A camera that was unplugged, or taken by another program, is opened again when it can be
    private void Revive()
    {
        if (!Monitor.TryEnter(_devices)) return;
        try
        {
            List<Eye> stale;
            lock (_seen) stale = _eyes.Where(e => Environment.TickCount64 - e.Seen > StaleMs).ToList();
            if (stale.Count == 0) return;
            var names = CameraService.Cameras().ToList();
            foreach (var eye in stale)
            {
                _camera.Unwatch(eye.Listener!);
                eye.Seen = Environment.TickCount64;
                eye.Before = null;
                var index = names.IndexOf(eye.Name);
                var problem = index < 0 ? $"{eye.Name} is not connected." : _camera.Watch(eye.Listener!, index, "guard");
                Problem = problem ?? "";
            }
        }
        catch (Exception ex) { AppLog.Write("WARN", "Guard", $"The camera could not be opened again: {ex.Message}"); }
        finally { Monitor.Exit(_devices); }
    }

    // ── Movement ──────────────────────────────────────────────────────────────

    private void See(Eye eye, byte[] packet)
    {
        var now = Environment.TickCount64;
        eye.Seen = now;
        if (!eye.Seeing)
        {
            eye.Seeing = true;
            AppLog.Write("INFO", "Guard", $"Watching {eye.Name}: pictures are arriving");
        }
        if (now - eye.Sampled < SampleMs) return;
        eye.Sampled = now;
        try { OnPicture(eye.Name, packet.AsSpan(4).ToArray()); }
        catch (Exception ex) when (ex is ArgumentException or ExternalException or IOException) { AppLog.Write("WARN", "Guard", ex.Message); }
    }

    /// <summary>Compares a picture with the one before it from the same camera.</summary>
    public void OnPicture(string camera, byte[] jpeg)
    {
        var now = Gray(jpeg);
        var moved = false;
        var lit = false;
        lock (_seen)
        {
            if (!_armed) return;
            var eye = _eyes.FirstOrDefault(e => e.Name == camera);
            if (eye is null) _eyes.Add(eye = new Eye(camera) { Seen = long.MaxValue / 2 });
            var before = eye.Before;
            (eye.Before, eye.Last) = (now, jpeg);
            if (before is null || UtcNow < _armedAt) return;
            lit = LightChanged(before, now);
            var share = Settings.Level switch { "low" => 0.08, "high" => 0.01, _ => 0.03 };
            eye.Moved = Changed(before, now) > share ? eye.Moved + 1 : 0;
            // Twice running, so one odd picture is not reported
            if (eye.Moved >= 2) { eye.Moved = 0; moved = true; }
        }
        if (lit) Notice(camera + " light", $"Light changed at {camera}", jpeg);
        if (moved) Notice(camera, $"Movement seen by {camera}", jpeg);
    }

    // A light switched on or off turns most of the picture brighter, or darker, at once.
    // Something walking into view changes only the part it covers
    private static bool LightChanged(byte[] before, byte[] now)
    {
        int brighter = 0, darker = 0;
        for (var i = 0; i < now.Length; i++)
        {
            if (now[i] - before[i] > 15) brighter++;
            else if (before[i] - now[i] > 15) darker++;
        }
        return Math.Max(brighter, darker) > now.Length * 0.6;
    }

    // The share of the picture that changed, leaving out an overall change in brightness
    private static double Changed(byte[] before, byte[] now)
    {
        var shift = (now.Sum(b => (long)b) - before.Sum(b => (long)b)) / (double)now.Length;
        var changed = 0;
        for (var i = 0; i < now.Length; i++)
            if (Math.Abs(now[i] - before[i] - shift) > 25) changed++;
        return changed / (double)now.Length;
    }

    private static byte[] Gray(byte[] jpeg)
    {
        using var stream = new MemoryStream(jpeg);
        using var picture = new Bitmap(stream);
        using var small = new Bitmap(picture, Wide, High);
        var bits = small.LockBits(new Rectangle(0, 0, Wide, High), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
        try
        {
            var raw = new byte[Wide * High * 4];
            Marshal.Copy(bits.Scan0, raw, 0, raw.Length);
            var gray = new byte[Wide * High];
            for (var i = 0; i < gray.Length; i++) gray[i] = (byte)((raw[i * 4] * 11 + raw[i * 4 + 1] * 59 + raw[i * 4 + 2] * 30) / 100);
            return gray;
        }
        finally { small.UnlockBits(bits); }
    }

    // ── Noise ─────────────────────────────────────────────────────────────────

    /// <summary>A packet from the microphone: 8 bytes of heading, then 16-bit samples.</summary>
    public void OnSound(byte[] packet)
    {
        var samples = MemoryMarshal.Cast<byte, short>(packet.AsSpan(8));
        if (samples.Length == 0) return;
        double sum = 0;
        foreach (var s in samples) sum += (s / 32768.0) * (s / 32768.0);
        var level = Math.Sqrt(sum / samples.Length);

        byte[]? picture = null;
        lock (_seen)
        {
            if (!_armed) return;
            var (least, times) = Settings.Level switch { "low" => (0.15, 6.0), "high" => (0.025, 3.0), _ => (0.06, 4.0) };
            var loud = level > Math.Max(least, _floor * times);
            // The usual noise of the room, learnt slowly, so a fan does not count
            _floor = _floor == 0 ? level : _floor * 0.98 + level * 0.02;
            if (UtcNow < _armedAt) return;
            _loud = loud ? _loud + 1 : 0;
            if (_loud < 3) return;
            _loud = 0;
            picture = _eyes.Select(e => e.Last).FirstOrDefault(p => p is not null);
        }
        Notice("noise", "Noise heard near the PC", picture);
    }

    // ── What was noticed ──────────────────────────────────────────────────────

    private void Notice(string source, string what, byte[]? jpeg)
    {
        var settings = Settings;
        bool alert;
        lock (_seen)
        {
            if (_kept.TryGetValue(source, out var saved) && UtcNow - saved < KeepEvery) return;
            _kept[source] = UtcNow;
            alert = !_told.TryGetValue(source, out var last) || UtcNow - last >= TimeSpan.FromMinutes(settings.QuietMinutes);
            if (alert) _told[source] = UtcNow;
        }
        // Not on the camera or microphone's own thread: it has to keep reading
        _ = Task.Run(() => Keep(what, jpeg, settings, alert));
        if (alert) _log.Add(what, new ClientInfo("", "Guard"));
    }

    private void Keep(string what, byte[]? jpeg, GuardSettings settings, bool alert)
    {
        var at = DateTime.Now;
        var photo = "";
        try
        {
            lock (_files)
            {
                Directory.CreateDirectory(Folder);
                if (jpeg is not null)
                {
                    photo = $"{at:yyyyMMdd-HHmmss-fff}.jpg";
                    File.WriteAllBytes(Path.Combine(Folder, photo), jpeg);
                }
                var events = Read();
                events.Insert(0, new GuardEvent(at, what, photo));
                File.WriteAllText(Index, JsonSerializer.Serialize(events.Take(Kept), Json));
                Trim(settings.Megabytes * 1024L * 1024);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppLog.Write("WARN", "Guard", $"Could not save the event: {ex.Message}"); }
        if (alert) Noticed?.Invoke(what, settings.Photo ? jpeg : null);
    }

    /// <summary>Deletes the oldest snapshots past the size limit.</summary>
    public static void Trim(long most)
    {
        long total = 0;
        foreach (var file in new DirectoryInfo(Folder).GetFiles("*.jpg").OrderByDescending(f => f.Name, StringComparer.Ordinal))
            if ((total += file.Length) > most) file.Delete();
    }

    private static List<GuardEvent> Read()
    {
        try { return File.Exists(Index) ? JsonSerializer.Deserialize<List<GuardEvent>>(File.ReadAllText(Index), Json) ?? [] : []; }
        catch (Exception ex) when (ex is JsonException or IOException) { return []; }
    }

    public IReadOnlyList<GuardEvent> Events(int most = 20)
    {
        lock (_files) return Read().Take(most).ToList();
    }

    /// <summary>A snapshot by the name in the list; no other file can be asked for.</summary>
    public byte[]? Photo(string name)
    {
        lock (_files)
        {
            if (name.Length == 0 || !Read().Any(e => e.Photo == name)) return null;
            var path = Path.Combine(Folder, name);
            return File.Exists(path) ? File.ReadAllBytes(path) : null;
        }
    }

    public void Dispose() { lock (_devices) StopDevices(); }
}
