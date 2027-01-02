using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Vortice.MediaFoundation;

namespace DhurtaHost.Services;

/// <summary>Writes the camera pictures of one Guard event, and its sound if there is any, as an MP4 file.</summary>
public static class GuardVideo
{
    private const int SoundRate = 48_000, Chunk = SoundRate / 10 * 2; // a tenth of a second, in bytes

    /// <param name="frames">JPEG pictures with their time from the start, in order.</param>
    /// <param name="sound">48,000 Hz mono 16-bit samples, or null for a silent video.</param>
    public static void Write(string path, IReadOnlyList<(TimeSpan At, byte[] Jpeg)> frames, byte[]? sound)
    {
        int width, height;
        using (var first = Picture(frames[0].Jpeg)) (width, height) = (first.Width & ~1, first.Height & ~1);

        MediaFactory.MFStartup();
        using var writer = MediaFactory.MFCreateSinkWriterFromURL(path, null, null);
        using var pictureOut = VideoType(VideoFormatGuids.H264, width, height);
        pictureOut.Set(MediaTypeAttributeKeys.AvgBitrate, 700_000u);
        var video = writer.AddStream(pictureOut);
        var audio = -1;
        if (sound is not null)
        {
            using var soundOut = SoundType(AudioFormatGuids.Aac);
            soundOut.Set(MediaTypeAttributeKeys.AudioAvgBytesPerSecond, 12_000u);
            audio = writer.AddStream(soundOut);
        }
        using var pictureIn = VideoType(VideoFormatGuids.Rgb32, width, height);
        pictureIn.Set(MediaTypeAttributeKeys.DefaultStride, (uint)(width * 4)); // top row first
        writer.SetInputMediaType(video, pictureIn, null);
        if (audio >= 0)
        {
            using var soundIn = SoundType(AudioFormatGuids.Pcm);
            soundIn.Set(MediaTypeAttributeKeys.AudioBlockAlignment, 2u);
            soundIn.Set(MediaTypeAttributeKeys.AudioAvgBytesPerSecond, (uint)(SoundRate * 2));
            writer.SetInputMediaType(audio, soundIn, null);
        }
        writer.BeginWriting();

        var heard = 0; // bytes of sound written so far
        void Sound(TimeSpan until)
        {
            while (audio >= 0 && heard < sound!.Length && TimeSpan.FromSeconds(heard / 2.0 / SoundRate) < until)
            {
                var count = Math.Min(Chunk, sound.Length - heard);
                Sample(writer, audio, sound.AsSpan(heard, count).ToArray(),
                    TimeSpan.FromSeconds(heard / 2.0 / SoundRate), TimeSpan.FromSeconds(count / 2.0 / SoundRate));
                heard += count;
            }
        }

        var pixels = new byte[width * height * 4];
        for (var i = 0; i < frames.Count; i++)
        {
            var at = frames[i].At;
            var lasts = i + 1 < frames.Count ? frames[i + 1].At - at : TimeSpan.FromMilliseconds(200);
            Sound(at + lasts);
            using var picture = Picture(frames[i].Jpeg);
            var bits = picture.LockBits(new Rectangle(0, 0, Math.Min(width, picture.Width), Math.Min(height, picture.Height)),
                ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
            try
            {
                for (var y = 0; y < bits.Height; y++)
                    Marshal.Copy(bits.Scan0 + y * bits.Stride, pixels, y * width * 4, bits.Width * 4);
            }
            finally { picture.UnlockBits(bits); }
            Sample(writer, video, pixels, at, lasts);
        }
        Sound(TimeSpan.MaxValue);
        writer.Finalize();
    }

    private static Bitmap Picture(byte[] jpeg)
    {
        using var stream = new MemoryStream(jpeg);
        using var loaded = new Bitmap(stream);
        return new Bitmap(loaded); // a copy that no longer needs the stream
    }

    private static void Sample(IMFSinkWriter writer, int stream, byte[] data, TimeSpan at, TimeSpan lasts)
    {
        using var buffer = MediaFactory.MFCreateMemoryBuffer(data.Length);
        buffer.Lock(out var to, out _, out _);
        Marshal.Copy(data, 0, to, data.Length);
        buffer.Unlock();
        buffer.CurrentLength = data.Length;
        using var sample = MediaFactory.MFCreateSample();
        sample.AddBuffer(buffer);
        sample.SampleTime = at.Ticks;
        sample.SampleDuration = Math.Max(1, lasts.Ticks);
        writer.WriteSample(stream, sample);
    }

    private static IMFMediaType VideoType(Guid format, int width, int height)
    {
        var type = MediaFactory.MFCreateMediaType();
        type.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
        type.Set(MediaTypeAttributeKeys.Subtype, format);
        type.Set(MediaTypeAttributeKeys.FrameSize, ((ulong)width << 32) | (uint)height);
        type.Set(MediaTypeAttributeKeys.FrameRate, (8UL << 32) | 1u);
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
}
