using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace DhurtaHost.Services;

/// <summary>
/// Captures the primary display at a configurable frame rate and fires
/// FrameReady with JPEG-encoded bytes. Skips identical frames to save
/// bandwidth when the desktop is static.
/// </summary>
public sealed class ScreenCaptureService : IDisposable
{
    private readonly ILogger<ScreenCaptureService> _log;
    private readonly object _lock = new();

    private int _targetFps = 15;
    private int _jpegQuality = 70;
    private System.Threading.Timer? _timer;
    private ImageCodecInfo? _jpegCodec;
    private EncoderParameters? _encoderParams;
    private byte[]? _lastFrameHash;
    private int _maxWidth = 1600;
    private int _busy;
    private bool _disposed;

    public event Action<byte[]>? FrameReady;

    public int ScreenWidth { get; private set; }
    public int ScreenHeight { get; private set; }

    public ScreenCaptureService(ILogger<ScreenCaptureService> log)
    {
        _log = log;
    }

    public void Configure(int fps = 15, int jpegQuality = 70, int maxWidth = 1600)
    {
        _maxWidth = Math.Clamp(maxWidth, 640, 3840);
        _targetFps = Math.Clamp(fps, 1, 30);
        _jpegQuality = Math.Clamp(jpegQuality, 20, 95);
    }

    public void Restart(int fps, int jpegQuality, int maxWidth)
    {
        Stop();
        Configure(fps, jpegQuality, maxWidth);
        Start();
    }

    // A new viewer needs a picture even if the desktop has not changed
    public void ForceNextFrame() => _lastFrameHash = null;

    public void Start()
    {
        lock (_lock)
        {
            if (_timer is not null) return;

            // Sample screen size once (full virtual screen spanning all monitors)
            ScreenWidth = SystemInformation.VirtualScreen.Width;
            ScreenHeight = SystemInformation.VirtualScreen.Height;

            // Cache JPEG codec + quality parameter
            _jpegCodec = GetJpegCodec();
            _encoderParams = new EncoderParameters(1);
            _encoderParams.Param[0] = new EncoderParameter(
                Encoder.Quality, (long)_jpegQuality);

            var interval = TimeSpan.FromMilliseconds(1000.0 / _targetFps);
            _timer = new System.Threading.Timer(CaptureFrame, null, TimeSpan.Zero, interval);

            _log.LogInformation(
                "Screen capture started: {W}x{H} @ {Fps} fps, JPEG q{Q}",
                ScreenWidth, ScreenHeight, _targetFps, _jpegQuality);
        }
    }

    public void Stop()
    {
        lock (_lock)
        {
            _timer?.Dispose();
            _timer = null;
        }
    }

    private void CaptureFrame(object? _)
    {
        if (FrameReady is null) return; // no subscribers — skip work
        // A slow capture must not pile up behind the timer
        if (Interlocked.Exchange(ref _busy, 1) == 1) return;

        try
        {
            int w = ScreenWidth;
            int h = ScreenHeight;

            using var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(bmp);
            g.CopyFromScreen(
                SystemInformation.VirtualScreen.Left,
                SystemInformation.VirtualScreen.Top,
                0, 0,
                new Size(w, h),
                CopyPixelOperation.SourceCopy);
            DrawPointer(g, Math.Max(1.0, w / (double)_maxWidth));

            using var scaled = w > _maxWidth ? Downscale(bmp, _maxWidth) : null;

            // Encode to JPEG
            using var ms = new MemoryStream(capacity: w * h / 8);
            (scaled ?? bmp).Save(ms, _jpegCodec!, _encoderParams!);
            var jpeg = ms.ToArray();

            // Skip identical frames (desktop static)
            var hash = MD5.HashData(jpeg);
            if (_lastFrameHash is not null && hash.AsSpan().SequenceEqual(_lastFrameHash))
                return;

            _lastFrameHash = hash;
            FrameReady?.Invoke(jpeg);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Frame capture failed");
        }
        finally
        {
            Volatile.Write(ref _busy, 0);
        }
    }

    private static Bitmap Downscale(Bitmap source, int width)
    {
        var target = new Bitmap(width, (int)((long)source.Height * width / source.Width), PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(target);
        g.InterpolationMode = InterpolationMode.Bilinear;
        g.PixelOffsetMode = PixelOffsetMode.HighSpeed;
        g.DrawImage(source, 0, 0, target.Width, target.Height);
        return target;
    }

    // Screen copies do not include the mouse pointer, so draw it on top
    private static void DrawPointer(Graphics g, double zoom)
    {
        var info = new CursorInfo { Size = Marshal.SizeOf<CursorInfo>() };
        // 1 = showing, 2 = hidden because a touchscreen was used last; draw it in both cases
        if (!GetCursorInfo(ref info) || (info.Flags & 3) == 0 || info.Cursor == IntPtr.Zero) return;
        if (!GetIconInfo(info.Cursor, out var icon)) return;

        // Enlarged by the same amount the picture is shrunk, so it stays easy to see
        var size = SystemInformation.CursorSize.Width;
        if (icon.Mask != IntPtr.Zero)
        {
            using var mask = Image.FromHbitmap(icon.Mask);
            size = mask.Width;
        }
        var scaled = (int)Math.Round(size * zoom);
        var x = info.X - (int)Math.Round(icon.HotspotX * zoom) - SystemInformation.VirtualScreen.Left;
        var y = info.Y - (int)Math.Round(icon.HotspotY * zoom) - SystemInformation.VirtualScreen.Top;
        if (icon.Mask != IntPtr.Zero) DeleteObject(icon.Mask);
        if (icon.Color != IntPtr.Zero) DeleteObject(icon.Color);

        var hdc = g.GetHdc();
        try { DrawIconEx(hdc, x, y, info.Cursor, scaled, scaled, 0, IntPtr.Zero, 3); }
        finally { g.ReleaseHdc(hdc); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CursorInfo { public int Size, Flags; public IntPtr Cursor; public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct IconInfo { public int IsIcon, HotspotX, HotspotY; public IntPtr Mask, Color; }

    [DllImport("user32.dll")] private static extern bool GetCursorInfo(ref CursorInfo info);
    [DllImport("user32.dll")] private static extern bool GetIconInfo(IntPtr icon, out IconInfo info);
    [DllImport("user32.dll")] private static extern bool DrawIconEx(IntPtr hdc, int x, int y, IntPtr icon, int width, int height, int step, IntPtr brush, int flags);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr handle);

    private static ImageCodecInfo GetJpegCodec()
    {
        foreach (var c in ImageCodecInfo.GetImageEncoders())
            if (c.FormatID == ImageFormat.Jpeg.Guid)
                return c;
        throw new InvalidOperationException("JPEG codec not found");
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
        _encoderParams?.Dispose();
    }
}
