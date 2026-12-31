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

    private bool Start()
    {
        try
        {
            var capture = Open();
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
                Buffer.BlockCopy(_pending.ToArray(), 0, packet, 8, _pending.Count * 2);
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

/// <summary>The same packets from the PC's microphone, tagged "MIC1". Only used while the camera is watched.</summary>
public sealed class MicrophoneService(ILogger<AudioService> log) : AudioService(log)
{
    protected override WasapiCapture Open() => new();
    protected override int TargetRate => 16000; // plenty for voices, and a third less to send
    protected override ReadOnlySpan<byte> Tag => "MIC1"u8;
}
