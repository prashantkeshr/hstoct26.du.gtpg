using DhurtaHost.Services;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace DhurtaHost.Secure;

/// <summary>
/// The app's side: notices when Windows shows something this program may not see or click (the
/// lock screen, an admin prompt, a window of a program running as administrator) and asks the
/// helper to do it, when the owner has turned that on.
/// </summary>
public sealed class SecureDesktop(string pipeName = SecureHelper.PipeName, bool expectSystem = true) : IDisposable
{
    private readonly object _lock = new();
    private NamedPipeClientStream? _pipe;
    private long _retryAt, _checkedElevated;
    private bool _elevated;

    /// <summary>Set from the owner's preference.</summary>
    public volatile bool Enabled;

    /// <summary>The lock screen or an admin prompt is in front.</summary>
    public static bool Blocked
    {
        get
        {
            var desktop = Native.OpenInputDesktop(0, false, Native.DesktopReadObjects);
            if (desktop == IntPtr.Zero) return true;
            try { return !Native.DesktopName(desktop).Equals("Default", StringComparison.OrdinalIgnoreCase); }
            finally { Native.CloseDesktop(desktop); }
        }
    }

    /// <summary>Windows ignores input from a normal program to one running as administrator.</summary>
    public bool ElevatedInFront()
    {
        lock (_lock)
        {
            if (Environment.TickCount64 - _checkedElevated < 250) return _elevated;
            _checkedElevated = Environment.TickCount64;
            Native.GetCursorPos(out var at);
            return _elevated = IsElevated(Native.GetForegroundWindow()) || IsElevated(Native.WindowFromPoint(at));
        }
    }

    private static bool IsElevated(IntPtr window)
    {
        if (window == IntPtr.Zero || Native.GetWindowThreadProcessId(window, out var id) == 0) return false;
        var process = Native.OpenProcess(0x1000, false, id);
        if (process == IntPtr.Zero) return true;
        try
        {
            if (!Native.OpenProcessToken(process, 0x0008, out var token)) return Marshal.GetLastWin32Error() == 5; // access denied
            // Windows lets the token of an admin program, or of its sign-in box, be opened: compare levels
            try { return Level(token) > OwnLevel; }
            finally { Native.CloseHandle(token); }
        }
        finally { Native.CloseHandle(process); }
    }

    private static readonly uint OwnLevel = ReadOwnLevel();

    private static uint ReadOwnLevel()
    {
        using var own = WindowsIdentity.GetCurrent();
        return Level(own.Token);
    }

    // The integrity level: 0x2000 is a normal program, 0x3000 one running as administrator
    private static uint Level(IntPtr token)
    {
        const int TokenIntegrityLevel = 25;
        var buffer = Marshal.AllocHGlobal(128);
        try
        {
            if (!Native.GetTokenInformation(token, TokenIntegrityLevel, buffer, 128, out _)) return uint.MaxValue; // unknown: ask the helper
            var sid = Marshal.ReadIntPtr(buffer);
            var last = Marshal.ReadByte(Native.GetSidSubAuthorityCount(sid)) - 1;
            return (uint)Marshal.ReadInt32(Native.GetSidSubAuthority(sid, (uint)last));
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    public Bitmap? Capture(Rectangle area)
    {
        lock (_lock)
        {
            if (!Enabled || !Connect()) return null;
            try
            {
                var writer = new BinaryWriter(_pipe!);
                writer.Write(SecureHelper.Frame);
                writer.Write(area.X); writer.Write(area.Y); writer.Write(area.Width); writer.Write(area.Height);
                writer.Flush();
                var reader = new BinaryReader(_pipe!);
                var length = reader.ReadInt32();
                if (length != area.Width * area.Height * 4) return null;
                var pixels = reader.ReadBytes(length);
                if (pixels.Length != length) throw new IOException("The helper stopped");
                var picture = new Bitmap(area.Width, area.Height, PixelFormat.Format32bppArgb);
                var bits = picture.LockBits(new Rectangle(Point.Empty, area.Size), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                Marshal.Copy(pixels, 0, bits.Scan0, length);
                picture.UnlockBits(bits);
                return picture;
            }
            catch (IOException) { Drop(); return null; }
        }
    }

    internal bool Send(INPUT input)
    {
        lock (_lock)
        {
            if (!Enabled || !Connect()) return false;
            try
            {
                var bytes = new byte[Marshal.SizeOf<INPUT>()];
                MemoryMarshal.Write(bytes, in input);
                var writer = new BinaryWriter(_pipe!);
                writer.Write(SecureHelper.Input);
                writer.Write(bytes);
                writer.Flush();
                return new BinaryReader(_pipe!).ReadBoolean();
            }
            catch (IOException) { Drop(); return false; }
        }
    }

    private bool Connect()
    {
        if (_pipe is { IsConnected: true }) return true;
        Drop();
        if (Environment.TickCount64 < _retryAt) return false;
        var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.None, TokenImpersonationLevel.Identification);
        try
        {
            pipe.Connect(200);
            // What is typed goes through here, including a lock screen password: only the real helper gets it
            if (expectSystem && !(pipe.GetAccessControl().GetOwner(typeof(SecurityIdentifier)) is SecurityIdentifier owner
                && owner.IsWellKnown(WellKnownSidType.LocalSystemSid)))
            {
                pipe.Dispose();
                _retryAt = Environment.TickCount64 + 30_000;
                return false;
            }
            _pipe = pipe;
            return true;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
        {
            pipe.Dispose();
            _retryAt = Environment.TickCount64 + 2000;
            return false;
        }
    }

    private void Drop()
    {
        _pipe?.Dispose();
        _pipe = null;
    }

    public void Dispose() { lock (_lock) Drop(); }
}
