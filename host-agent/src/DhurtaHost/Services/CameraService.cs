using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Vortice.MediaFoundation;

namespace DhurtaHost.Services;

/// <summary>
/// Reads one camera and raises small JPEG packets: "CAM1", then the picture. The camera is
/// open only while somebody is watching.
/// </summary>
public sealed class CameraService : IDisposable
{
    private const int FramesPerSecond = 10, MaxWidth = 960;
    private readonly object _lock = new();
    private readonly ILogger<CameraService> _log;
    private Action<byte[]>? _listeners;
    private Run? _run;

    private sealed class Run { public volatile bool Stop; public int Camera; }

    public CameraService(ILogger<CameraService> log) => _log = log;

    public int Current { get { lock (_lock) return _run?.Camera ?? 0; } }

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

    /// <summary>Starts watching, or moves everyone to another camera. Returns what went wrong, or null.</summary>
    public string? Watch(Action<byte[]> listener, int camera)
    {
        lock (_lock)
        {
            if (_run is null || _run.Camera != camera || _run.Stop)
            {
                if (_run is not null) _run.Stop = true;
                var run = new Run { Camera = camera };
                var ready = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
                new Thread(() => Capture(run, ready)) { IsBackground = true, Name = "camera" }.Start();
                var problem = ready.Task.Wait(8000) ? ready.Task.Result : "The camera did not answer.";
                if (problem is not null) { run.Stop = true; _run = null; return problem; }
                _run = run;
            }
            _listeners -= listener;
            _listeners += listener;
            return null;
        }
    }

    public void Unwatch(Action<byte[]> listener)
    {
        lock (_lock)
        {
            _listeners -= listener;
            if (_listeners is null && _run is not null) { _run.Stop = true; _run = null; }
        }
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
            using (var wanted = MediaFactory.MFCreateMediaType())
            {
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
                next = Environment.TickCount64 + 1000 / FramesPerSecond;

                var packet = Encode(sample, width, height, stride);
                ready.TrySetResult(null);
                Action<byte[]>? listeners;
                lock (_lock) listeners = run.Stop ? null : _listeners;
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

    private static byte[] Encode(IMFSample sample, int width, int height, int stride)
    {
        using var buffer = sample.ConvertToContiguousBuffer();
        buffer.Lock(out var data, out _, out var length);
        try
        {
            var row = Math.Abs(stride);
            if (length < row * height) throw new InvalidDataException("Short picture");
            var top = stride < 0 ? data + row * (height - 1) : data;
            using var picture = new Bitmap(width, height, stride, PixelFormat.Format32bppRgb, top);
            using var small = width > MaxWidth ? new Bitmap(picture, MaxWidth, height * MaxWidth / width) : null;
            using var stream = new MemoryStream();
            stream.Write("CAM1"u8);
            (small ?? picture).Save(stream, ImageFormat.Jpeg);
            return stream.ToArray();
        }
        finally { buffer.Unlock(); }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_run is not null) _run.Stop = true;
            _run = null;
            _listeners = null;
        }
    }
}

/// <summary>The separate password for camera and microphone. Nothing is shared until it is set on this PC.</summary>
public sealed class CameraAccess(DatabaseService db, AuthService auth)
{
    private const string Setting = "camera_password";
    private readonly object _lock = new();
    private int _wrong;
    private DateTime _lockedUntil;

    /// <summary>Raised when the password is changed or removed, so whoever is watching is stopped.</summary>
    public event Action? Changed;

    public bool IsOn => !string.IsNullOrEmpty(db.GetConfig(Setting));

    public void Set(string password)
    {
        db.SetConfig(Setting, auth.HashPassword(password));
        lock (_lock) { _wrong = 0; _lockedUntil = default; }
        Changed?.Invoke();
    }

    public void TurnOff()
    {
        db.SetConfig(Setting, "");
        Changed?.Invoke();
    }

    public bool Locked { get { lock (_lock) return DateTime.UtcNow < _lockedUntil; } }

    public void Unlock() { lock (_lock) { _wrong = 0; _lockedUntil = default; } }

    /// <summary>Returns why the password was not accepted, or null. Five misses pause it for 15 minutes.</summary>
    public string? Check(string? password)
    {
        lock (_lock)
        {
            if (db.GetConfig(Setting) is not { Length: > 0 } stored) return "Camera sharing is off on the PC.";
            if (DateTime.UtcNow < _lockedUntil) return "Too many wrong passwords. Try again in 15 minutes.";
            if (!string.IsNullOrEmpty(password) && auth.VerifyPassword(password, stored)) { _wrong = 0; return null; }
            if (++_wrong >= 5) { _wrong = 0; _lockedUntil = DateTime.UtcNow.AddMinutes(15); }
            return "Wrong camera password.";
        }
    }
}
