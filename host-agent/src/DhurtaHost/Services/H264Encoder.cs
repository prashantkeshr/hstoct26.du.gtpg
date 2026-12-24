using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Vortice.MediaFoundation;

namespace DhurtaHost.Services;

/// <summary>
/// Turns screen pictures into H.264 video with the encoder built into Windows, so only what
/// changed travels. Each viewer has its own, so dropping a picture before it is encoded is safe.
/// </summary>
public sealed class H264Encoder : IDisposable
{
    private static readonly Guid EncoderClass = new("6ca50344-051a-4ded-9779-a43305165e35");
    private static readonly Guid TransformInterface = new("bf94c121-5b05-4e6f-8000-ba598961414d");
    private static readonly Guid LowLatency = new("9c27891a-ed7a-40e1-88e8-b22727a024ee");
    private const int Fps = 20;
    // Still pictures sent after the last change, so text sharpens up
    private const int Refinements = 6;

    private readonly object _lock = new();
    private readonly int _bitrate;
    private IMFTransform? _transform;
    private byte[] _nv12 = [], _previous = [];
    private int _width, _height, _unchanged, _outputSize;
    private long _frames;
    private bool _disposed;

    public H264Encoder(int bitrate) => _bitrate = bitrate;

    public static bool Available { get; } = Probe();

    private static bool Probe()
    {
        try
        {
            using var test = new H264Encoder(2_000_000);
            using var picture = new Bitmap(320, 240, PixelFormat.Format32bppArgb);
            return test.Encode(picture) is not null;
        }
        catch (Exception) { return false; }
    }

    /// <summary>"H264", one byte that is 1 for a keyframe, then the video. Null when there is nothing to send.</summary>
    public byte[]? Encode(Bitmap picture)
    {
        lock (_lock)
        {
            if (_disposed) return null;
            var (width, height) = (picture.Width & ~1, picture.Height & ~1);
            if (_transform is null || width != _width || height != _height) Open(width, height);

            ToNv12(picture, _nv12, width, height);
            if (_frames > 0 && _nv12.AsSpan().SequenceEqual(_previous))
            {
                if (++_unchanged > Refinements) return null;
            }
            else _unchanged = 0;
            Buffer.BlockCopy(_nv12, 0, _previous, 0, _nv12.Length);
            return Run();
        }
    }

    private void Open(int width, int height)
    {
        Close();
        MediaFactory.MFStartup();
        var clsid = EncoderClass;
        var iid = TransformInterface;
        Marshal.ThrowExceptionForHR(CoCreateInstance(ref clsid, IntPtr.Zero, 1, ref iid, out var pointer));
        var transform = new IMFTransform(pointer);
        using (var attributes = transform.Attributes) attributes.Set(LowLatency, 1u);

        using var output = VideoType(VideoFormatGuids.H264, width, height);
        output.Set(MediaTypeAttributeKeys.AvgBitrate, (uint)_bitrate);
        output.Set(MediaTypeAttributeKeys.Mpeg2Profile, 66u); // baseline: every browser plays it
        transform.SetOutputType(0, output, 0);
        using var input = VideoType(VideoFormatGuids.NV12, width, height);
        transform.SetInputType(0, input, 0);
        transform.ProcessMessage(TMessageType.MessageNotifyBeginStreaming, UIntPtr.Zero);

        _outputSize = Math.Max(transform.GetOutputStreamInfo(0).Size, width * height);
        _transform = transform;
        (_width, _height, _frames, _unchanged) = (width, height, 0, 0);
        _nv12 = new byte[width * height * 3 / 2];
        _previous = new byte[_nv12.Length];
    }

    private static IMFMediaType VideoType(Guid format, int width, int height)
    {
        var type = MediaFactory.MFCreateMediaType();
        type.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
        type.Set(MediaTypeAttributeKeys.Subtype, format);
        type.Set(MediaTypeAttributeKeys.FrameSize, ((ulong)width << 32) | (uint)height);
        type.Set(MediaTypeAttributeKeys.FrameRate, ((ulong)Fps << 32) | 1u);
        type.Set(MediaTypeAttributeKeys.InterlaceMode, 2u); // progressive
        return type;
    }

    private byte[]? Run()
    {
        using (var buffer = MediaFactory.MFCreateMemoryBuffer(_nv12.Length))
        {
            buffer.Lock(out var at, out _, out _);
            Marshal.Copy(_nv12, 0, at, _nv12.Length);
            buffer.Unlock();
            buffer.CurrentLength = _nv12.Length;
            using var sample = MediaFactory.MFCreateSample();
            sample.AddBuffer(buffer);
            sample.SampleDuration = 10_000_000 / Fps;
            sample.SampleTime = _frames++ * (10_000_000 / Fps);
            _transform!.ProcessInput(0, sample, 0);
        }

        using var holder = MediaFactory.MFCreateSample();
        using var room = MediaFactory.MFCreateMemoryBuffer(_outputSize);
        holder.AddBuffer(room);
        var data = new OutputDataBuffer { StreamID = 0, Sample = holder };
        if (_transform.ProcessOutput(ProcessOutputFlags.None, 1, ref data, out _).Failure) return null;

        room.Lock(out var from, out _, out var length);
        var packet = new byte[length + 5];
        "H264"u8.CopyTo(packet);
        Marshal.Copy(from, packet, 5, length);
        room.Unlock();
        packet[4] = IsKeyframe(packet.AsSpan(5)) ? (byte)1 : (byte)0;
        return packet;
    }

    // A keyframe holds a unit of type 5 after a 00 00 01 marker
    private static bool IsKeyframe(ReadOnlySpan<byte> video)
    {
        for (var i = 0; i + 3 < video.Length; i++)
        {
            if (video[i] != 0 || video[i + 1] != 0 || video[i + 2] != 1) continue;
            var kind = video[i + 3] & 0x1F;
            if (kind == 5) return true;
            if (kind == 1) return false;
        }
        return false;
    }

    private static unsafe void ToNv12(Bitmap picture, byte[] target, int width, int height)
    {
        var bits = picture.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var source = (byte*)bits.Scan0;
            var stride = bits.Stride;
            fixed (byte* start = target)
            {
                var output = start;
                Parallel.For(0, height / 2, row =>
                {
                    var top = source + row * 2 * stride;
                    var luma = output + row * 2 * width;
                    var chroma = output + width * height + row * width;
                    for (var x = 0; x < width; x += 2)
                    {
                        int red = 0, green = 0, blue = 0;
                        for (var dy = 0; dy < 2; dy++)
                        for (var dx = 0; dx < 2; dx++)
                        {
                            var p = top + dy * stride + (x + dx) * 4;
                            luma[dy * width + x + dx] = (byte)(((66 * p[2] + 129 * p[1] + 25 * p[0] + 128) >> 8) + 16);
                            blue += p[0]; green += p[1]; red += p[2];
                        }
                        red >>= 2; green >>= 2; blue >>= 2;
                        chroma[x] = (byte)(((-38 * red - 74 * green + 112 * blue + 128) >> 8) + 128);
                        chroma[x + 1] = (byte)(((112 * red - 94 * green - 18 * blue + 128) >> 8) + 128);
                    }
                });
            }
        }
        finally { picture.UnlockBits(bits); }
    }

    private void Close()
    {
        _transform?.Dispose();
        _transform = null;
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            Close();
        }
    }

    [DllImport("ole32.dll")]
    private static extern int CoCreateInstance(ref Guid clsid, IntPtr outer, int context, ref Guid iid, out IntPtr instance);
}
