using System.Reflection;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace DhurtaHost.Services;

/// <summary>
/// Captures what the PC is playing (not the microphone) and raises small packets:
/// "AUD1", the sample rate, then 16-bit mono samples. Runs only while someone listens.
/// </summary>
public class AudioService : IDisposable
{
    protected virtual int TargetRate => 24000;
    private readonly object _lock = new();
    private readonly ILogger<AudioService> _log;
    private readonly List<short> _pending = new();
    private WasapiCapture? _capture;
    private Action<byte[]>? _listeners;
    private double _sum, _position;
    private int _count;

    public AudioService(ILogger<AudioService> log) => _log = log;

    /// <summary>While set, nothing is passed on.</summary>
    public volatile bool Paused;

    protected virtual WasapiCapture Open() => new WasapiLoopbackCapture();
    /// <summary>A second way to open it, tried when the first fails.</summary>
    protected virtual WasapiCapture? OpenPlain() => null;
    /// <summary>A last change to the samples before they are passed on.</summary>
    protected virtual void Polish(Span<short> samples) { }
    protected virtual ReadOnlySpan<byte> Tag => "AUD1"u8;

    public bool Subscribe(Action<byte[]> listener)
    {
        lock (_lock)
        {
            if (_capture is null && !Start()) return false;
            _listeners += listener;
            return true;
        }
    }

    public void Unsubscribe(Action<byte[]> listener)
    {
        WasapiCapture? idle = null;
        lock (_lock)
        {
            _listeners -= listener;
            if (_listeners is null) { idle = _capture; _capture = null; _pending.Clear(); }
        }
        // Disposing waits for the capture thread, which may be waiting for the lock
        idle?.Dispose();
    }

    private bool Start() => Start(Open) || Start(OpenPlain);

    private bool Start(Func<WasapiCapture?> open)
    {
        try
        {
            if (open() is not { } capture) return false;
            capture.DataAvailable += (_, e) => Convert(capture.WaveFormat, e.Buffer, e.BytesRecorded);
            // Unplugging headphones or changing the device ends the capture; carry on with the new one
            capture.RecordingStopped += (_, _) => _ = Task.Run(() => Reopen(capture));
            capture.StartRecording();
            _capture = capture;
            return true;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Sound capture is not available");
            return false;
        }
    }

    private async Task Reopen(WasapiCapture stopped)
    {
        lock (_lock)
        {
            if (_capture != stopped) return; // stopped on purpose
            _capture = null;
        }
        stopped.Dispose();
        for (var attempt = 0; attempt < 30; attempt++)
        {
            await Task.Delay(1000);
            lock (_lock)
            {
                if (_listeners is null || _capture is not null || Start()) return;
            }
        }
    }

    private void Convert(WaveFormat format, byte[] data, int length)
    {
        byte[]? packet = null;
        Action<byte[]>? listeners;
        lock (_lock)
        {
            var bytes = format.BitsPerSample / 8;
            var step = format.SampleRate / (double)TargetRate;
            for (var i = 0; i + format.BlockAlign <= length; i += format.BlockAlign)
            {
                double mono = 0;
                for (var c = 0; c < format.Channels; c++)
                {
                    var at = i + c * bytes;
                    mono += bytes == 4 ? BitConverter.ToSingle(data, at) : BitConverter.ToInt16(data, at) / 32768f;
                }
                // Average the input samples that fall into each output sample
                _sum += mono / format.Channels;
                _count++;
                if (++_position < step) continue;
                _position -= step;
                _pending.Add((short)(Math.Clamp(_sum / _count, -1, 1) * short.MaxValue));
                _sum = 0;
                _count = 0;
            }

            if (_pending.Count >= TargetRate / 25) // about 40 ms
            {
                packet = new byte[8 + _pending.Count * 2];
                Tag.CopyTo(packet);
                BitConverter.TryWriteBytes(packet.AsSpan(4), TargetRate);
                var samples = _pending.ToArray();
                Polish(samples);
                Buffer.BlockCopy(samples, 0, packet, 8, samples.Length * 2);
                _pending.Clear();
            }
            listeners = _listeners;
        }
        if (packet is not null && !Paused) listeners?.Invoke(packet);
    }

    public void Dispose()
    {
        WasapiCapture? last;
        lock (_lock) { last = _capture; _capture = null; _listeners = null; }
        last?.Dispose();
    }
}

/// <summary>
/// The same packets from the PC's microphone, tagged "MIC1". Only used while the camera is watched,
/// or by Guard mode. The sound is "raw", without the noise suppression many laptops apply, which
/// removes music and other steady sound entirely.
/// </summary>
public class MicrophoneService(ILogger<AudioService> log) : AudioService(log)
{
    private double _loudest;

    protected override int TargetRate => 16000; // plenty for voices, and a third less to send
    protected override ReadOnlySpan<byte> Tag => "MIC1"u8;
    protected override WasapiCapture? OpenPlain() => new();

    protected override WasapiCapture Open()
    {
        var capture = new WasapiCapture();
        try
        {
            // NAudio does not offer this, so its own Windows audio client is asked directly
            const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance;
            var client = typeof(WasapiCapture).GetField("audioClient", hidden)?.GetValue(capture);
            var windows = typeof(AudioClient).GetField("audioClientInterface", hidden)?.GetValue(client);
            var properties = new Properties { Size = 16, Options = 1 /* raw */ };
            var result = windows is IClient2 second ? second.SetClientProperties(ref properties) : -1;
            if (result != 0) AppLog.Write("WARN", "Microphone", $"Raw sound is not available (0x{result:X})");
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or ArgumentException)
        {
            AppLog.Write("WARN", "Microphone", $"Raw sound is not available: {ex.Message}");
        }
        return capture;
    }

    protected override void Polish(Span<short> samples) => Boost(samples);

    /// <summary>
    /// Raw sound is very quiet, so it is made louder for listening: at most 12 times, turned down at
    /// once when something loud comes, and back up over a couple of seconds.
    /// </summary>
    public virtual void Boost(Span<short> samples)
    {
        var peak = 0;
        foreach (var v in samples) peak = Math.Max(peak, Math.Abs((int)v));
        _loudest = Math.Max(peak, _loudest * 0.97);
        var gain = Math.Clamp(16_000 / Math.Max(1, _loudest), 1, 12);
        for (var i = 0; i < samples.Length; i++)
            samples[i] = (short)Math.Clamp(samples[i] * gain, short.MinValue, short.MaxValue);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Properties { public uint Size; public int Offload, Category, Options; }

    // Windows' IAudioClient2. The thirteen methods before the one used only hold its place
    [ComImport, Guid("726778CD-F60A-4eda-82DE-E47610CD78AA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IClient2
    {
        void M1(); void M2(); void M3(); void M4(); void M5(); void M6(); void M7();
        void M8(); void M9(); void M10(); void M11(); void M12(); void M13();
        [PreserveSig] int SetClientProperties(ref Properties properties);
    }
}

/// <summary>Guard mode's own microphone: unboosted, as it judges each sound against the room's level.</summary>
public sealed class GuardMicrophone(ILogger<AudioService> log) : MicrophoneService(log)
{
    public override void Boost(Span<short> samples) { }
}
