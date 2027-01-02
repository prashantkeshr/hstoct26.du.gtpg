using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Vortice.MediaFoundation;

namespace DhurtaHost.Services;

/// <summary>
/// Reads cameras and raises small JPEG packets: "CAM1", then the picture. A camera is open
/// only while somebody is watching it: a connected device, or Guard mode.
/// </summary>
public sealed class CameraService : IDisposable
{
    // Width, pictures a second, JPEG quality. A smaller picture travels sooner
    private sealed record Quality(int Width, int Rate, long Jpeg);
    private static Quality Pick(string? name) => name switch
    {
        "fast" => new(480, 15, 45),
        "sharp" => new(960, 10, 80),
        "guard" => new(640, 3, 60), // only looked at twice a second
        "guardvideo" => new(640, 8, 60), // enough for the short videos Guard keeps
        _ => new(640, 12, 60),
    };
    private readonly object _lock = new();
    private readonly ILogger<CameraService> _log;
    private readonly Dictionary<int, Run> _runs = [];

    private sealed class Run { public volatile bool Stop; public int Camera; public volatile Quality Quality = Pick(null); public Thread? Thread; public Action<byte[]>? Listeners; }

    public CameraService(ILogger<CameraService> log) => _log = log;

    /// <summary>Set while saving: fewer, smaller pictures, without reopening the camera.</summary>
    public volatile bool SavePower, SaveData;

    private Quality Spend(Quality asked)
    {
        var guardOnly = asked.Rate <= 3;
        if (guardOnly) return SavePower ? asked with { Rate = 1 } : asked;
        return SavePower || SaveData ? new(Math.Min(asked.Width, 480), Math.Min(asked.Rate, 8), 45) : asked;
    }

    // The camera is asked for a picture near the size that will be sent, not its largest
    private static int CaptureWidth(Quality quality) => quality.Width > 640 ? 1280 : 640;

    public static IReadOnlyList<string> Cameras()
    {
        using var devices = Devices();
        return devices.Select(d => d.GetString(CaptureDeviceAttributeKeys.FriendlyName)).ToList();
    }

    private static IMFActivateCollection Devices()
    {
        MediaFactory.MFStartup();
        return MediaFactory.MFEnumVideoDeviceSources();
    }

    /// <summary>Starts watching a camera, or moves this watcher to it. Returns what went wrong, or null.</summary>
    public string? Watch(Action<byte[]> listener, int camera, string? quality = null)
    {
        lock (_lock)
        {
            foreach (var other in _runs.Values.Where(r => r.Camera != camera).ToList()) Leave(other, listener);

            _runs.TryGetValue(camera, out var run);
            var alive = run is { Stop: false };
            // Guard mode takes a camera that is already open as it finds it
            var keep = alive && (quality?.StartsWith("guard") == true || CaptureWidth(run!.Quality) == CaptureWidth(Pick(quality)));
            if (!keep)
            {
                // The camera must be free before it can be opened again at another size
                if (run is not null) { run.Stop = true; run.Thread?.Join(3000); _runs.Remove(camera); }
                var next = new Run { Camera = camera, Quality = Pick(quality), Listeners = run?.Listeners };
                var ready = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
                next.Thread = new Thread(() => Capture(next, ready)) { IsBackground = true, Name = "camera" };
                next.Thread.Start();
                var problem = ready.Task.Wait(8000) ? ready.Task.Result : "The camera did not answer.";
                if (problem is not null) { next.Stop = true; return problem; }
                _runs[camera] = run = next;
            }
            if (quality?.StartsWith("guard") != true) run!.Quality = Pick(quality); // a change of mode does not reopen the camera
            run!.Listeners -= listener;
            run.Listeners += listener;
            return null;
        }
    }

    public void Unwatch(Action<byte[]> listener)
    {
        lock (_lock)
            foreach (var run in _runs.Values.ToList()) Leave(run, listener);
    }

    private void Leave(Run run, Action<byte[]> listener)
    {
        run.Listeners -= listener;
        if (run.Listeners is not null) return;
        run.Stop = true;
        run.Thread?.Join(3000);
        _runs.Remove(run.Camera);
    }

    private void Capture(Run run, TaskCompletionSource<string?> ready)
    {
        IMFMediaSource? source = null;
        try
        {
            using (var devices = Devices())
            {
                var index = 0;
                foreach (var device in devices)
                    if (index++ == run.Camera) { source = device.ActivateObject<IMFMediaSource>(); break; }
            }
            if (source is null) { ready.TrySetResult("That camera is not there."); return; }

            using var options = MediaFactory.MFCreateAttributes(1);
            options.Set(SourceReaderAttributeKeys.EnableVideoProcessing, 1u);
            using var reader = MediaFactory.MFCreateSourceReaderFromMediaSource(source, options);
            var chosen = UseSmallSize(reader, CaptureWidth(run.Quality));
            using (var wanted = MediaFactory.MFCreateMediaType())
            {
                if (chosen != 0) wanted.Set(MediaTypeAttributeKeys.FrameSize, chosen);
                wanted.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
                wanted.Set(MediaTypeAttributeKeys.Subtype, VideoFormatGuids.Rgb32);
                reader.SetCurrentMediaType(SourceReaderIndex.FirstVideoStream, wanted);
            }
            using var actual = reader.GetCurrentMediaType(SourceReaderIndex.FirstVideoStream);
            var size = actual.GetUInt64(MediaTypeAttributeKeys.FrameSize);
            int width = (int)(size >> 32), height = (int)(uint)size;
            // A negative stride means the rows arrive bottom first
            int stride;
            try { stride = unchecked((int)actual.GetUInt32(MediaTypeAttributeKeys.DefaultStride)); }
            catch (SharpGen.Runtime.SharpGenException) { stride = width * 4; }

            var next = 0L;
            while (!run.Stop)
            {
                using var sample = reader.ReadSample(SourceReaderIndex.FirstVideoStream, SourceReaderControlFlag.None, out _, out var flags, out _);
                if ((flags & (SourceReaderFlag.Error | SourceReaderFlag.EndOfStream)) != 0) break;
                if (sample is null || Environment.TickCount64 < next) continue;
                var quality = Spend(run.Quality);
                // Counting from the last due time keeps the asked rate; a slow camera just starts afresh
                next = Math.Max(next + 1000 / quality.Rate, Environment.TickCount64);

                var packet = Encode(sample, width, height, stride, quality);
                ready.TrySetResult(null);
                // Read without the lock: whoever holds it may be waiting for this thread to end
                var listeners = run.Stop ? null : Volatile.Read(ref run.Listeners);
                listeners?.Invoke(packet);
            }
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "The camera could not be read");
            ready.TrySetResult("The camera could not be opened. Another program may be using it, or Windows camera access is off for desktop apps.");
        }
        finally
        {
            ready.TrySetResult("The camera sent no picture.");
            run.Stop = true;
            try { source?.Shutdown(); } catch (SharpGen.Runtime.SharpGenException) { }
            source?.Dispose();
        }
    }

    /// <summary>Picks the camera's smallest size at least this wide. Returns it, or 0 to keep the default.</summary>
    private static ulong UseSmallSize(IMFSourceReader reader, int atLeast)
    {
        var best = -1;
        ulong size = 0;
        for (var i = 0; ; i++)
        {
            try
            {
                using var type = reader.GetNativeMediaType(SourceReaderIndex.FirstVideoStream, i);
                var found = type.GetUInt64(MediaTypeAttributeKeys.FrameSize);
                var rate = type.GetUInt64(MediaTypeAttributeKeys.FrameRate);
                if ((found >> 32) < (ulong)atLeast || (rate >> 32) < 15 * (rate & uint.MaxValue)) continue;
                if (best >= 0 && (found >> 32) * (uint)found >= (size >> 32) * (uint)size) continue;
                best = i;
                size = found;
            }
            catch (SharpGen.Runtime.SharpGenException) { break; } // no more types
        }
        if (best < 0) return 0;
        using var native = reader.GetNativeMediaType(SourceReaderIndex.FirstVideoStream, best);
        reader.SetCurrentMediaType(SourceReaderIndex.FirstVideoStream, native);
        return size;
    }

    private static readonly ImageCodecInfo Jpeg = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);

    private static byte[] Encode(IMFSample sample, int width, int height, int stride, Quality quality)
    {
        using var buffer = sample.ConvertToContiguousBuffer();
        buffer.Lock(out var data, out _, out var length);
        try
        {
            var row = Math.Abs(stride);
            if (length < row * height) throw new InvalidDataException("Short picture");
            var top = stride < 0 ? data + row * (height - 1) : data;
            using var picture = new Bitmap(width, height, stride, PixelFormat.Format32bppRgb, top);
            using var small = width > quality.Width ? new Bitmap(picture, quality.Width, height * quality.Width / width) : null;
            using var stream = new MemoryStream();
            stream.Write("CAM1"u8);
            using var settings = new EncoderParameters(1);
            settings.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality.Jpeg);
            (small ?? picture).Save(stream, Jpeg, settings);
            return stream.ToArray();
        }
        finally { buffer.Unlock(); }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            foreach (var run in _runs.Values) run.Stop = true;
            _runs.Clear();
        }
    }
}

/// <summary>A separate password set at this PC. Nothing behind it works until it is set.</summary>
public class PasswordGate(DatabaseService db, AuthService auth, string setting, string name, string off)
{
    private readonly object _lock = new();
    private int _wrong;
    private DateTime _lockedUntil;

    /// <summary>Raised when the password is changed or removed, so whoever is using it is stopped.</summary>
    public event Action? Changed;

    public bool IsOn => !string.IsNullOrEmpty(db.GetConfig(setting));

    public void Set(string password)
    {
        db.SetConfig(setting, auth.HashPassword(password));
        Unlock();
        Changed?.Invoke();
    }

    public void TurnOff()
    {
        db.SetConfig(setting, "");
        Changed?.Invoke();
    }

    public bool Locked { get { lock (_lock) return DateTime.UtcNow < _lockedUntil; } }

    public void Unlock() { lock (_lock) { _wrong = 0; _lockedUntil = default; } }

    /// <summary>Returns why the password was not accepted, or null. Five misses pause it for 15 minutes.</summary>
    public string? Check(string? password)
    {
        lock (_lock)
        {
            if (db.GetConfig(setting) is not { Length: > 0 } stored) return off;
            if (DateTime.UtcNow < _lockedUntil) return "Too many wrong passwords. Try again in 15 minutes.";
            if (!string.IsNullOrEmpty(password) && auth.VerifyPassword(password, stored)) { _wrong = 0; return null; }
            if (++_wrong >= 5) { _wrong = 0; _lockedUntil = DateTime.UtcNow.AddMinutes(15); }
            return $"Wrong {name} password.";
        }
    }
}

/// <summary>For the camera and microphone.</summary>
public sealed class CameraAccess(DatabaseService db, AuthService auth)
    : PasswordGate(db, auth, "camera_password", "camera", "Camera sharing is off on the PC.");

/// <summary>Optional: for clicking and typing in admin programs, admin prompts and the lock screen.</summary>
public sealed class AdminAccess(DatabaseService db, AuthService auth)
    : PasswordGate(db, auth, "admin_password", "admin", "No admin password is set on the PC.");

/// <summary>For using Dhurta Host's own window from a connected device.</summary>
public sealed class AppAccess(DatabaseService db, AuthService auth)
    : PasswordGate(db, auth, "app_password", "Dhurta Host", "Remote use of Dhurta Host is off on the PC.");
