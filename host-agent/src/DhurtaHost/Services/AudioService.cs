using NAudio.Wave;

namespace DhurtaHost.Services;

/// <summary>
/// Captures what the PC is playing (not the microphone) and raises small packets:
/// "AUD1", the sample rate, then 16-bit mono samples. Runs only while someone listens.
/// </summary>
public sealed class AudioService : IDisposable
{
    private const int TargetRate = 24000;
    private readonly object _lock = new();
    private readonly ILogger<AudioService> _log;
    private readonly List<short> _pending = new();
    private WasapiLoopbackCapture? _capture;
    private Action<byte[]>? _listeners;
    private double _sum, _position;
    private int _count;

    public AudioService(ILogger<AudioService> log) => _log = log;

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
        WasapiLoopbackCapture? idle = null;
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
            var capture = new WasapiLoopbackCapture();
            capture.DataAvailable += (_, e) => Convert(capture.WaveFormat, e.Buffer, e.BytesRecorded);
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
                "AUD1"u8.CopyTo(packet);
                BitConverter.TryWriteBytes(packet.AsSpan(4), TargetRate);
                Buffer.BlockCopy(_pending.ToArray(), 0, packet, 8, _pending.Count * 2);
                _pending.Clear();
            }
            listeners = _listeners;
        }
        if (packet is not null) listeners?.Invoke(packet);
    }

    public void Dispose()
    {
        _capture?.Dispose();
        _capture = null;
    }
}
