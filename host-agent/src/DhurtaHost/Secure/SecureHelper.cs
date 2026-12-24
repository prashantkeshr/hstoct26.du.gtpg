using System.Drawing;
using System.Drawing.Imaging;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using DhurtaHost.Services;

namespace DhurtaHost.Secure;

/// <summary>
/// Runs with system rights in the signed-in session and does only two things for Dhurta Host:
/// copy the screen and pass on mouse and keyboard input, including on the lock screen and admin
/// prompts. It answers only the Dhurta Host program it was installed with.
/// </summary>
public sealed class SecureHelper(string pipeName, string allowedProgram, bool asSystem)
{
    public const string PipeName = "DhurtaHostSecure";
    public const byte Frame = 1, Input = 2;
    private const int MaxSide = 16384;

    public void Run(CancellationToken stop)
    {
        // A new thread has no windows of its own, which Windows requires before it may move to the lock screen
        var worker = new Thread(() => Listen(stop));
        worker.Start();
        worker.Join();
    }

    private void Listen(CancellationToken stop)
    {
        var first = true;
        while (!stop.IsCancellationRequested)
        {
            // One caller at a time, on one thread: a thread can then be moved between desktops
            using var pipe = Create(first);
            first = false;
            try
            {
                pipe.WaitForConnectionAsync(stop).GetAwaiter().GetResult();
                if (IsAllowed(pipe)) Serve(pipe);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) when (ex is IOException or InvalidDataException) { /* the caller went away or sent nonsense */ }
        }
    }

    private NamedPipeServerStream Create(bool first)
    {
        var options = first ? PipeOptions.FirstPipeInstance | PipeOptions.Asynchronous : PipeOptions.Asynchronous;
        if (!asSystem) return new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, options | PipeOptions.CurrentUserOnly);
        var rules = new PipeSecurity();
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        // The app checks this owner, so another program cannot pose as the helper
        rules.SetOwner(system);
        rules.AddAccessRule(new PipeAccessRule(system, PipeAccessRights.FullControl, AccessControlType.Allow));
        rules.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        rules.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.InteractiveSid, null), PipeAccessRights.ReadWrite, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, options, 0, 0, rules);
    }

    private bool IsAllowed(NamedPipeServerStream pipe) =>
        Native.GetNamedPipeClientProcessId(pipe.SafePipeHandle.DangerousGetHandle(), out var id)
        && string.Equals(Native.ProcessPath((int)id), allowedProgram, StringComparison.OrdinalIgnoreCase);

    private static void Serve(NamedPipeServerStream pipe)
    {
        using var reader = new BinaryReader(pipe);
        using var writer = new BinaryWriter(pipe);
        var desktop = IntPtr.Zero;
        while (pipe.IsConnected)
        {
            var request = reader.ReadByte();
            desktop = Follow(desktop);
            if (request == Frame)
            {
                var area = new Rectangle(reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32());
                if (area.Width is <= 0 or > MaxSide || area.Height is <= 0 or > MaxSide) throw new InvalidDataException();
                var pixels = Capture(area);
                writer.Write(pixels.Length);
                writer.Write(pixels);
            }
            else if (request == Input)
            {
                var bytes = reader.ReadBytes(Marshal.SizeOf<INPUT>());
                if (bytes.Length != Marshal.SizeOf<INPUT>()) throw new InvalidDataException();
                var input = MemoryMarshal.Read<INPUT>(bytes);
                if (input.type is not (0 or 1)) throw new InvalidDataException();
                // Marked as remote, so Dhurta Host's own window ignores it
                if (input.type == 0) input.mi.dwExtraInfo = InputService.RemoteTag;
                else input.ki.dwExtraInfo = InputService.RemoteTag;
                writer.Write(NativeMethods.SendInput(1, [input], Marshal.SizeOf<INPUT>()) == 1);
            }
            else throw new InvalidDataException();
            writer.Flush();
        }
    }

    /// <summary>Moves this thread to whichever desktop is on the screen now.</summary>
    private static IntPtr Follow(IntPtr current)
    {
        var active = Native.OpenInputDesktop(0, false, Native.GenericAll);
        if (active == IntPtr.Zero) return current;
        if (!Native.SetThreadDesktop(active))
        {
            Native.CloseDesktop(active);
            return current;
        }
        if (current != IntPtr.Zero) Native.CloseDesktop(current);
        return active;
    }

    private static byte[] Capture(Rectangle area)
    {
        try
        {
            using var picture = new Bitmap(area.Width, area.Height, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(picture))
            {
                g.CopyFromScreen(area.Location, Point.Empty, area.Size);
                ScreenCaptureService.DrawPointer(g, 1.0, area.Location);
            }
            var bits = picture.LockBits(new Rectangle(Point.Empty, area.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                var pixels = new byte[area.Width * area.Height * 4];
                Marshal.Copy(bits.Scan0, pixels, 0, pixels.Length);
                return pixels;
            }
            finally { picture.UnlockBits(bits); }
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or ExternalException) { return []; }
    }
}
