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
    /// <summary>The picture before it is compressed, for viewers that take video. Valid only during the call.</summary>
    public event Action<Bitmap>? RawFrame;

    public int ScreenWidth { get; private set; }
    public int ScreenHeight { get; private set; }

    /// <summary>The part of the desktop being shown, in Windows' own coordinates.</summary>
    public Rectangle Area { get; private set; }

    /// <summary>-1 shows every monitor at once.</summary>
    public int SelectedScreen { get; private set; } = -1;

    public static int ScreenCount => Screen.AllScreens.Length;

    public void SelectScreen(int index)
    {
        var screens = Screen.AllScreens;
        SelectedScreen = index >= 0 && index < screens.Length ? index : -1;
        Area = SelectedScreen < 0 ? SystemInformation.VirtualScreen : screens[SelectedScreen].Bounds;
        (ScreenWidth, ScreenHeight) = (Area.Width, Area.Height);
        ForceNextFrame();
    }

    private readonly DhurtaHost.Secure.SecureDesktop? _secure;

    public ScreenCaptureService(ILogger<ScreenCaptureService> log, DhurtaHost.Secure.SecureDesktop? secure = null)
    {
        _log = log;
        _secure = secure;
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplaysChanged;
    }

    /// <summary>The size of what is shown changed, so viewers must be told.</summary>
    public event Action? AreaChanged;

    private void OnDisplaysChanged(object? sender, EventArgs e) => RefreshArea();

    /// <summary>After a monitor is added or removed, or the resolution changes.</summary>
    public void RefreshArea()
    {
        var before = Area;
        if (before.IsEmpty) return;
        SelectScreen(SelectedScreen);
        if (Area != before) AreaChanged?.Invoke();
    }

    // The lock screen and admin prompts cannot be copied by a normal program
    private Bitmap Take(Rectangle area)
    {
        var blocked = DhurtaHost.Secure.SecureDesktop.Blocked;
        if (blocked && _secure?.Capture(area) is { } seen) return seen;

        var bmp = new Bitmap(area.Width, area.Height, PixelFormat.Format32bppArgb);
        try { Paint(bmp, area, blocked); }
        catch { bmp.Dispose(); throw; } // each one is many megabytes
        return bmp;
    }

    private void Paint(Bitmap bmp, Rectangle area, bool blocked)
    {
        using var g = Graphics.FromImage(bmp);
        if (!blocked)
        {
            g.CopyFromScreen(area.Left, area.Top, 0, 0, area.Size, CopyPixelOperation.SourceCopy);
            DrawPointer(g, Math.Max(1.0, area.Width / (double)_maxWidth), area.Location);
            return;
        }
        // Say why there is nothing to see, instead of leaving an old picture
        g.Clear(Color.FromArgb(15, 15, 18));
        using var font = new Font("Segoe UI", area.Height / 34f, GraphicsUnit.Pixel);
        using var centre = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString("The PC is locked or showing an admin prompt.\nTo control it from here, turn on lock screen control\nin Dhurta Host → Security.",
            font, Brushes.White, new RectangleF(0, 0, area.Width, area.Height), centre);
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

            // Sample the size of what is shown (one monitor, or all of them)
            SelectScreen(SelectedScreen);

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
        if (FrameReady is null && RawFrame is null) return; // no subscribers — skip work
        // A slow capture must not pile up behind the timer
        if (Interlocked.Exchange(ref _busy, 1) == 1) return;

        try
        {
            var area = Area;
            var (w, h) = (area.Width, area.Height);

            using var bmp = Take(area);

            using var scaled = w > _maxWidth ? Downscale(bmp, _maxWidth) : null;

            RawFrame?.Invoke(scaled ?? bmp);
            if (FrameReady is null) return;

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
    internal static void DrawPointer(Graphics g, double zoom, Point origin)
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
        var x = info.X - (int)Math.Round(icon.HotspotX * zoom) - origin.X;
        var y = info.Y - (int)Math.Round(icon.HotspotY * zoom) - origin.Y;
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
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplaysChanged;
        Stop();
        _encoderParams?.Dispose();
    }
}
