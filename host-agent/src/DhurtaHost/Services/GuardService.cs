using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text.Json;
using NAudio.Wave;

namespace DhurtaHost.Services;

public sealed record GuardSettings(
    bool On = false, string[]? Cameras = null, bool Noise = true, string Level = "medium",
    int QuietMinutes = 5, bool Photo = false, int Megabytes = 200, bool Clip = false,
    string Watch = "", bool Movement = true, bool Lights = true, string SoundLevel = "", int ClipSeconds = 10,
    int From = 0, int Until = 0, int VideoSeconds = 0)
{
    public string[] Cameras { get; init; } = Cameras ?? [];

    /// <summary>Whether an hour of the day is inside the chosen hours. The same start and end means all day.</summary>
    public bool ActiveAt(int hour) => From == Until || (From < Until ? hour >= From && hour < Until : hour >= From || hour < Until);
}

public sealed record GuardEvent(DateTime At, string What, string Photo, string Clip = "");

/// <summary>
/// Watches the chosen cameras for movement and the microphone for noise while the owner is away.
/// Off until the owner turns it on. Snapshots stay on this PC, up to a size limit.
/// </summary>
public sealed class GuardService : IDisposable
{
    private const string Noise = "Noise heard near the PC";
    private const int Wide = 64, High = 48, Kept = 200, SampleMs = 500, StaleMs = 15_000;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly DatabaseService _db;
    private readonly CameraService _camera;
    private readonly GuardMicrophone _microphone;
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
    private int _loud, _heard;
    // A noise clip: the moments just before it, then the rest as it comes
    private const int Rate = 16_000, Before = Rate * 2;
    private readonly List<short> _recent = [];
    private Recording? _recording;

    private sealed record Recording(List<short> Sound, byte[]? Picture, GuardSettings Settings, bool Alert);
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

    // A video: the last two seconds of each camera's pictures, then the one being made
    private static readonly TimeSpan Lead = TimeSpan.FromSeconds(2);
    private readonly Dictionary<string, Queue<(DateTime At, byte[] Jpeg)>> _lately = [];
    private Film? _film;

    private sealed record Film(string Camera, string What, byte[]? Picture, GuardSettings Settings, bool Alert, DateTime Until,
        List<(DateTime At, byte[] Jpeg)> Frames, List<short> Sound);

    /// <summary>What happened, with a picture and a sound clip's file if the owner wants those sent.</summary>
    public event Action<string, byte[]?, string?>? Noticed;

    /// <summary>Why something chosen is not being watched; empty when all is well.</summary>
    public string Problem { get; private set; } = "";

    public DateTime Clock { get; set; } // a test moves time on; zero means now
    private DateTime UtcNow => Clock == default ? DateTime.UtcNow : Clock;

    public GuardService(DatabaseService db, CameraService camera, GuardMicrophone microphone, AccessLog log) =>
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

    private static GuardSettings Clean(GuardSettings s)
    {
        // Choices saved before there was a "watch" setting only said whether to listen
        var watch = s.Watch is "both" or "video" or "audio" ? s.Watch : s.Noise ? "both" : "video";
        return s with
        {
        Watch = watch,
        Noise = watch != "video",
        SoundLevel = s.SoundLevel is "low" or "medium" or "high" ? s.SoundLevel : s.Level is "low" or "high" ? s.Level : "medium",
        ClipSeconds = Math.Clamp(s.ClipSeconds, 5, 30),
        VideoSeconds = s.VideoSeconds <= 0 ? 0 : Math.Clamp(s.VideoSeconds, 5, 30),
        From = Math.Clamp(s.From, 0, 23),
        Until = Math.Clamp(s.Until, 0, 23),
        Cameras = s.Cameras.Distinct().Take(8).ToArray(),
        Level = s.Level is "low" or "high" ? s.Level : "medium",
        QuietMinutes = Math.Clamp(s.QuietMinutes, 1, 60),
        Megabytes = Math.Clamp(s.Megabytes, 20, 2000),
        };
    }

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
            lock (_seen) { _armedAt = UtcNow + delay; _armed = true; _told.Clear(); _kept.Clear(); _floor = 0; _loud = 0; _heard = 0; _recent.Clear(); _recording = null; _film = null; _lately.Clear(); }

            var chosen = settings.Watch == "audio" ? [] : settings.Cameras;
            var names = chosen.Length > 0 ? CameraService.Cameras() : [];
            foreach (var name in chosen)
            {
                var index = names.ToList().IndexOf(name);
                if (index < 0) { Problem = $"{name} is not connected."; continue; }
                var eye = new Eye(name) { Seen = Environment.TickCount64 };
                eye.Listener = packet => See(eye, packet);
                lock (_seen) _eyes.Add(eye);
                if (_camera.Watch(eye.Listener, index, settings.VideoSeconds > 0 ? "guardvideo" : "guard") is { } problem) Problem = problem;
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
        lock (_seen) { eyes = [.. _eyes]; _eyes.Clear(); _armed = false; _recording = null; _recent.Clear(); _film = null; _lately.Clear(); }
        foreach (var eye in eyes) _camera.Unwatch(eye.Listener!);
        if (_ear is not null) _microphone.Unsubscribe(_ear);
        _ear = null;
    }

    // A camera that was unplugged, or taken by another program, is opened again when it can be
    private void Revive()
    {
        // A camera that stops sending must not leave a video unfinished for ever
        Film? due;
        lock (_seen) due = Finished();
        Save(due);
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
        OnFrame(eye.Name, packet.AsSpan(4));
        if (now - eye.Sampled < SampleMs) return;
        eye.Sampled = now;
        try { OnPicture(eye.Name, packet.AsSpan(4).ToArray()); }
        catch (Exception ex) when (ex is ArgumentException or ExternalException or IOException) { AppLog.Write("WARN", "Guard", ex.Message); }
    }

    /// <summary>Every picture a camera sends, kept for a moment in case a video is wanted.</summary>
    public void OnFrame(string camera, ReadOnlySpan<byte> picture)
    {
        if (Settings.VideoSeconds == 0) return;
        var jpeg = picture.ToArray();
        Film? due;
        lock (_seen)
        {
            if (!_armed) return;
            if (!_lately.TryGetValue(camera, out var frames)) _lately[camera] = frames = new();
            frames.Enqueue((UtcNow, jpeg));
            while (UtcNow - frames.Peek().At > Lead) frames.Dequeue();
            if (_film?.Camera == camera) _film.Frames.Add((UtcNow, jpeg));
            due = Finished();
        }
        Save(due);
    }

    // Called with _seen held
    private Film? Finished()
    {
        if (_film is not { } film || UtcNow < film.Until) return null;
        _film = null;
        return film;
    }

    private void Save(Film? film)
    {
        if (film is not null) _ = Task.Run(() => Keep(film.What, film.Picture, film.Settings, film.Alert, film: film));
    }

    // Starts a video of what is happening. False when there is no camera picture to make one of.
    // Called with _seen held
    private bool Filming(string? camera, string source, string what, byte[]? jpeg, GuardSettings settings)
    {
        if (settings.VideoSeconds == 0) return false;
        camera ??= _lately.Keys.FirstOrDefault();
        if (camera is null || !_lately.TryGetValue(camera, out var frames)) return false;
        // One at a time: what happens meanwhile is in the one being made
        if (_film is not null || _recording is not null || !Claim(source, settings, out var alert)) return true;
        _film = new Film(camera, what, jpeg ?? frames.LastOrDefault().Jpeg, settings, alert,
            UtcNow.AddSeconds(settings.VideoSeconds), [.. frames], settings.Noise ? [.. _recent] : []);
        _recent.Clear();
        if (alert) _log.Add(what, new ClientInfo("", "Guard"));
        return true;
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
            var settings = Settings;
            lit = settings.Lights && LightChanged(before, now);
            var share = settings.Level switch { "low" => 0.08, "high" => 0.01, _ => 0.03 };
            eye.Moved = settings.Movement && Changed(before, now) > share ? eye.Moved + 1 : 0;
            // Twice running, so one odd picture is not reported
            if (eye.Moved >= 2) { eye.Moved = 0; moved = true; }
        }
        if (lit) Notice(camera + " light", $"Light changed at {camera}", jpeg, camera);
        if (moved) Notice(camera, $"Movement seen by {camera}", jpeg, camera);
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
        Recording? finished = null;
        var report = false;
        Film? due;
        var settings = Settings;
        lock (_seen)
        {
            if (!_armed) return;
            if (_film is { } filming) filming.Sound.AddRange(samples);
            due = Finished();
            if (_recording is { } running)
            {
                running.Sound.AddRange(samples);
                if (running.Sound.Count >= Rate * Math.Clamp(running.Settings.ClipSeconds, 5, 30)) (finished, _recording) = (running, null);
            }
            else if (_film is null && (settings.Clip || settings.VideoSeconds > 0))
            {
                _recent.AddRange(samples);
                if (_recent.Count > Before) _recent.RemoveRange(0, _recent.Count - Before);
            }
            var (least, times) = (settings.SoundLevel.Length > 0 ? settings.SoundLevel : settings.Level) switch { "low" => (0.02, 5.0), "high" => (0.0035, 2.0), _ => (0.006, 3.0) };
            var loud = level > Math.Max(least, _floor * times);
            // The usual noise of the room, learnt slowly, so a fan does not count
            _floor = _floor == 0 ? level : _floor * 0.98 + level * 0.02;
            if (UtcNow < _armedAt) { Save(due); return; }
            // Once, in the log: what this room sounds like, for when it seems deaf or jumpy
            if (++_heard == 100)
                AppLog.Write("INFO", "Guard", FormattableString.Invariant($"Listening: usual level {_floor:0.0000}, a noise needs more than {Math.Max(least, _floor * times):0.0000}"));
            _loud = loud ? _loud + 1 : 0;
            // Twice in a row: long enough for a clap, not for a single click
            var heard = _loud >= 2 && _recording is null && finished is null && _film is null;
            if (_loud >= 2) _loud = 0;
            if (heard) picture = _eyes.Select(e => e.Last).FirstOrDefault(p => p is not null);
            // With a camera watching, a noise gets a video with its sound
            if (heard && Filming(null, "noise", Noise, picture, settings)) heard = false;
            report = heard && !settings.Clip;
            if (heard && settings.Clip && Claim("noise", settings, out var alert))
            {
                _recording = new Recording([.. _recent], picture, settings, alert);
                _recent.Clear();
                if (alert) _log.Add(Noise, new ClientInfo("", "Guard"));
                Save(due);
                return;
            }
        }
        Save(due);
        if (finished is { } clip) _ = Task.Run(() => Keep(Noise, clip.Picture, clip.Settings, clip.Alert, [.. clip.Sound]));
        else if (report) Notice("noise", Noise, picture);
    }

    // ── What was noticed ──────────────────────────────────────────────────────

    private void Notice(string source, string what, byte[]? jpeg, string? camera = null)
    {
        var settings = Settings;
        bool alert;
        lock (_seen)
        {
            if (Filming(camera, source, what, jpeg, settings)) return;
            if (!Claim(source, settings, out alert)) return;
        }
        // Not on the camera or microphone's own thread: it has to keep reading
        _ = Task.Run(() => Keep(what, jpeg, settings, alert));
        if (alert) _log.Add(what, new ClientInfo("", "Guard"));
    }

    // Whether this is saved, and whether the owner is also told. Called with _seen held
    private bool Claim(string source, GuardSettings settings, out bool alert)
    {
        alert = false;
        if (!settings.ActiveAt(UtcNow.ToLocalTime().Hour)) return false;
        if (_kept.TryGetValue(source, out var saved) && UtcNow - saved < KeepEvery) return false;
        _kept[source] = UtcNow;
        alert = !_told.TryGetValue(source, out var last) || UtcNow - last >= TimeSpan.FromMinutes(settings.QuietMinutes);
        if (alert) _told[source] = UtcNow;
        return true;
    }

    private void Keep(string what, byte[]? jpeg, GuardSettings settings, bool alert, short[]? sound = null, Film? film = null)
    {
        var at = DateTime.Now;
        var photo = "";
        var clip = "";
        // Outside the lock: making a video takes a moment, and the list must stay readable
        if (film is not null) clip = SaveVideo(film, $"{at:yyyyMMdd-HHmmss-fff}.mp4");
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
                if (sound is not null) clip = SaveSound(sound, $"{at:yyyyMMdd-HHmmss-fff}");
                var events = Read();
                events.Insert(0, new GuardEvent(at, what, photo, clip));
                File.WriteAllText(Index, JsonSerializer.Serialize(events.Take(Kept), Json));
                Trim(settings.Megabytes * 1024L * 1024);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppLog.Write("WARN", "Guard", $"Could not save the event: {ex.Message}"); }
        // A video already shows what a snapshot would
        if (alert) Noticed?.Invoke(what, settings.Photo && !clip.EndsWith(".mp4") ? jpeg : null, clip.Length > 0 ? Path.Combine(Folder, clip) : null);
    }

    private static string SaveVideo(Film film, string name)
    {
        if (film.Frames.Count == 0) return "";
        var path = Path.Combine(Folder, name);
        try
        {
            Directory.CreateDirectory(Folder);
            var from = film.Frames[0].At;
            GuardVideo.Write(path, [.. film.Frames.Select(f => (f.At - from, f.Jpeg))], film.Sound.Count > 0 ? Loud48k([.. film.Sound]) : null);
            return name;
        }
        catch (Exception ex)
        {
            // Whatever Windows says, the event and its snapshot are still kept
            AppLog.Write("WARN", "Guard", $"Could not make the video: {ex.Message}");
            try { File.Delete(path); } catch (IOException) { }
            return "";
        }
    }

    // MP3 plays inside Telegram and in any browser. Windows' encoder wants 48,000 samples a second
    private static byte[] Loud48k(short[] sound)
    {
        // Raw microphone sound is quiet; bring the loudest moment up to where it can be heard
        var peak = sound.Length == 0 ? 0 : sound.Max(v => Math.Abs((int)v));
        var gain = peak == 0 ? 1 : Math.Clamp(23_000.0 / peak, 1, 40);
        sound = Array.ConvertAll(sound, v => (short)(v * gain));
        var wide = new byte[sound.Length * 3 * 2];
        for (var i = 0; i < sound.Length; i++)
        {
            var next = i + 1 < sound.Length ? sound[i + 1] : sound[i];
            for (var step = 0; step < 3; step++)
                BitConverter.TryWriteBytes(wide.AsSpan((i * 3 + step) * 2), (short)(sound[i] + (next - sound[i]) * step / 3));
        }
        return wide;
    }

    private static string SaveSound(short[] sound, string name)
    {
        var wide = Loud48k(sound);
        using var source = new RawSourceWaveStream(new MemoryStream(wide), new WaveFormat(48_000, 16, 1));
        try
        {
            MediaFoundationEncoder.EncodeToMp3(source, Path.Combine(Folder, name + ".mp3"), 64_000);
            return name + ".mp3";
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
            AppLog.Write("WARN", "Guard", $"No MP3 encoder, saving the sound as WAV: {ex.Message}");
            source.Position = 0;
            WaveFileWriter.CreateWaveFile(Path.Combine(Folder, name + ".wav"), source);
            return name + ".wav";
        }
    }

    /// <summary>Deletes the oldest snapshots past the size limit.</summary>
    public static void Trim(long most)
    {
        long total = 0;
        foreach (var file in new DirectoryInfo(Folder).GetFiles("*").Where(f => f.Extension is ".jpg" or ".mp3" or ".wav" or ".mp4").OrderByDescending(f => f.Name, StringComparer.Ordinal))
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

    /// <summary>A snapshot or clip by the name in the list; no other file can be asked for.</summary>
    public byte[]? Saved(string name)
    {
        lock (_files)
        {
            if (name.Length == 0 || !Read().Any(e => e.Photo == name || e.Clip == name)) return null;
            var path = Path.Combine(Folder, name);
            return File.Exists(path) ? File.ReadAllBytes(path) : null;
        }
    }

    public void Dispose() { lock (_devices) StopDevices(); }
}
