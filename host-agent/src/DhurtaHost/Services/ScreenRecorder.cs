using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Vortice.MediaFoundation;

namespace DhurtaHost.Services;

/// <summary>
/// Records this PC's screen, with or without the sound it is playing, into an MP4 file in
/// Videos\Dhurta. The microphone is never recorded.
/// </summary>
public sealed class ScreenRecorder(ScreenCaptureService capture, AudioService audio, ILogger<ScreenRecorder> log) : IDisposable
{
    private const int Fps = 15;
    // Windows' AAC encoder takes 48 kHz; the capture delivers 24 kHz
    private const int SoundRate = 48000;

    private readonly object _lock = new();
    private readonly Stopwatch _clock = new();
    private IMFSinkWriter? _writer;
    private Bitmap? _canvas;
    private int _video, _sound = -1;
    private long _soundSamples, _lastVideo;
    private bool _wrote;

    public static string Folder => Environment.GetEnvironmentVariable("DHURTA_DATA_DIR") is { } test
        ? Path.Combine(test, "recordings")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Dhurta");

    public string? FilePath { get; private set; }
    public bool Recording => _writer is not null;
    public bool WithSound => _sound >= 0;
    public TimeSpan Elapsed => Recording ? _clock.Elapsed : TimeSpan.Zero;

    /// <summary>Returns null when it started, otherwise why not.</summary>
    public string? Start(bool withSound)
    {
        lock (_lock)
        {
            if (_writer is not null) return "A recording is already running.";
            try
            {
                Directory.CreateDirectory(Folder);
                var path = System.IO.Path.Combine(Folder, $"dhurta-{DateTime.Now:yyyy-MM-dd-HH-mm-ss}.mp4");
                var area = capture.Area.Width > 0 ? capture.Area : SystemInformation.VirtualScreen;
                // Kept to 1920 wide, with even sides as the video format needs
                var width = Math.Min(area.Width, 1920) & ~1;
                var height = (int)((long)area.Height * width / area.Width) & ~1;

                MediaFactory.MFStartup();
                var writer = MediaFactory.MFCreateSinkWriterFromURL(path, null, null);

                using (var output = VideoType(VideoFormatGuids.H264, width, height))
                {
                    output.Set(MediaTypeAttributeKeys.AvgBitrate, 5_000_000u);
                    _video = writer.AddStream(output);
                }
                _sound = -1;
                if (withSound)
                {
                    using var output = SoundType(AudioFormatGuids.Aac);
                    output.Set(MediaTypeAttributeKeys.AudioAvgBytesPerSecond, 16_000u);
                    _sound = writer.AddStream(output);
                }
                using (var input = VideoType(VideoFormatGuids.Rgb32, width, height))
                {
                    input.Set(MediaTypeAttributeKeys.DefaultStride, (uint)(width * 4)); // top row first
                    writer.SetInputMediaType(_video, input, null);
                }
                if (withSound)
                {
                    using var input = SoundType(AudioFormatGuids.Pcm);
                    input.Set(MediaTypeAttributeKeys.AudioBlockAlignment, 2u);
                    input.Set(MediaTypeAttributeKeys.AudioAvgBytesPerSecond, (uint)(SoundRate * 2));
                    writer.SetInputMediaType(_sound, input, null);
                }
                writer.BeginWriting();

                (_writer, FilePath, _soundSamples, _lastVideo, _wrote) = (writer, path, 0, -1, false);
                _canvas = new Bitmap(width, height, PixelFormat.Format32bppArgb);
                _clock.Restart();
            }
            catch (Exception ex)
            {
                log.LogWarning(ex, "Could not start recording");
                Release();
                return "Windows could not start the recording.";
            }
        }
        if (withSound && !audio.Subscribe(OnSound))
        {
            Stop();
            return "This PC has no sound device to record. Choose recording without sound.";
        }
        capture.RawFrame += OnPicture;
        capture.ForceNextFrame();
        return null;
    }

    /// <summary>Finishes the file and returns its path, or null when nothing was recorded.</summary>
    public string? Stop()
    {
        // Outside the lock: the capture threads take it
        capture.RawFrame -= OnPicture;
        audio.Unsubscribe(OnSound);
        lock (_lock)
        {
            if (_writer is null) return null;
            var path = FilePath;
            try
            {
                // Silent stretches send no sound, so fill the end too
                if (_sound >= 0) FillSound(_clock.Elapsed.Ticks);
                if (_wrote) _writer.Finalize();
            }
            catch (Exception ex) { log.LogWarning(ex, "Could not finish the recording"); }
            var keep = _wrote;
            Release();
            if (!keep && path is not null) File.Delete(path);
            return keep ? path : null;
        }
    }

    private void Release()
    {
        _writer?.Dispose();
        _writer = null;
        _canvas?.Dispose();
        _canvas = null;
        _clock.Reset();
    }

    private static IMFMediaType VideoType(Guid format, int width, int height)
    {
        var type = MediaFactory.MFCreateMediaType();
        type.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
        type.Set(MediaTypeAttributeKeys.Subtype, format);
        type.Set(MediaTypeAttributeKeys.FrameSize, ((ulong)width << 32) | (uint)height);
        type.Set(MediaTypeAttributeKeys.FrameRate, ((ulong)Fps << 32) | 1u);
        type.Set(MediaTypeAttributeKeys.InterlaceMode, 2u);
        return type;
    }

    private static IMFMediaType SoundType(Guid format)
    {
        var type = MediaFactory.MFCreateMediaType();
        type.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Audio);
        type.Set(MediaTypeAttributeKeys.Subtype, format);
        type.Set(MediaTypeAttributeKeys.AudioNumChannels, 1u);
        type.Set(MediaTypeAttributeKeys.AudioSamplesPerSecond, (uint)SoundRate);
        type.Set(MediaTypeAttributeKeys.AudioBitsPerSample, 16u);
        return type;
    }

    private void OnPicture(Bitmap picture)
    {
        lock (_lock)
        {
            if (_writer is null || _canvas is null) return;
            var at = _clock.Elapsed.Ticks;
            if (_lastVideo >= 0 && at - _lastVideo < TimeSpan.TicksPerSecond / Fps - 100_000) return;

            // The screen shown can change size (another monitor, another mode): fit it into the video
            using (var g = Graphics.FromImage(_canvas))
            {
                g.Clear(Color.Black);
                g.InterpolationMode = InterpolationMode.Bilinear;
                var zoom = Math.Min((double)_canvas.Width / picture.Width, (double)_canvas.Height / picture.Height);
                var (w, h) = ((int)Math.Round(picture.Width * zoom), (int)Math.Round(picture.Height * zoom));
                g.DrawImage(picture, (_canvas.Width - w) / 2, (_canvas.Height - h) / 2, w, h);
            }
            var bits = _canvas.LockBits(new Rectangle(Point.Empty, _canvas.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                var pixels = new byte[_canvas.Width * _canvas.Height * 4];
                Marshal.Copy(bits.Scan0, pixels, 0, pixels.Length);
                Write(_video, pixels, at, TimeSpan.TicksPerSecond / Fps);
                _lastVideo = at;
                _wrote = true;
            }
            catch (Exception ex) { log.LogWarning(ex, "Could not record a picture"); }
            finally { _canvas.UnlockBits(bits); }
        }
    }

    private void OnSound(byte[] packet)
    {
        lock (_lock)
        {
            if (_writer is null || _sound < 0 || packet.Length <= 8) return;
            var count = (packet.Length - 8) / 2;
            // Each sample twice: 24 kHz becomes 48 kHz
            var doubled = new byte[count * 4];
            for (var i = 0; i < count; i++)
            {
                Buffer.BlockCopy(packet, 8 + i * 2, doubled, i * 4, 2);
                Buffer.BlockCopy(packet, 8 + i * 2, doubled, i * 4 + 2, 2);
            }
            try
            {
                FillSound(_clock.Elapsed.Ticks - TimeSpan.TicksPerSecond / 4);
                WriteSound(doubled);
            }
            catch (Exception ex) { log.LogWarning(ex, "Could not record sound"); }
        }
    }

    // Windows delivers nothing while the PC is quiet; without silence the sound would run ahead
    private void FillSound(long until)
    {
        var missing = until * SoundRate / TimeSpan.TicksPerSecond - _soundSamples;
        if (missing > SoundRate / 20) WriteSound(new byte[Math.Min(missing, SoundRate * 600L) * 2]);
    }

    private void WriteSound(byte[] pcm)
    {
        var samples = pcm.Length / 2;
        Write(_sound, pcm, _soundSamples * TimeSpan.TicksPerSecond / SoundRate, samples * TimeSpan.TicksPerSecond / SoundRate);
        _soundSamples += samples;
    }

    private void Write(int stream, byte[] data, long time, long duration)
    {
        using var buffer = MediaFactory.MFCreateMemoryBuffer(data.Length);
        buffer.Lock(out var to, out _, out _);
        Marshal.Copy(data, 0, to, data.Length);
        buffer.Unlock();
        buffer.CurrentLength = data.Length;
        using var sample = MediaFactory.MFCreateSample();
        sample.AddBuffer(buffer);
        sample.SampleTime = time;
        sample.SampleDuration = duration;
        _writer!.WriteSample(stream, sample);
    }

    public void Dispose() => Stop();
}
