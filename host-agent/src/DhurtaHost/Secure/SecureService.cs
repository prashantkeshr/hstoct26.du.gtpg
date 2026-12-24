using System.Diagnostics;
using System.Runtime.InteropServices;

namespace DhurtaHost.Secure;

/// <summary>The Windows service: all it does is keep one helper running in the session at the screen.</summary>
internal static class SecureService
{
    public const string Name = "DhurtaHostSecure";
    private static readonly ManualResetEventSlim Stopping = new();
    private static IntPtr _status;
    private static ServiceMain? _main;
    private static Handler? _handler;

    public static bool Installed
    {
        get
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{Name}");
            return key is not null;
        }
    }

    // ── Install and remove: run as administrator ──────────────────────────

    /// <returns>0 when done.</returns>
    public static int Install()
    {
        var program = Environment.ProcessPath!;
        // A service with system rights must not run a file that a normal program could replace
        var protectedFolder = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) + Path.DirectorySeparatorChar;
        if (!program.StartsWith(protectedFolder, StringComparison.OrdinalIgnoreCase)) return 2;
        if (Installed) Remove();
        var code = Sc("create", Name, "binPath=", $"\"{program}\" --service", "start=", "auto", "obj=", "LocalSystem", "DisplayName=", "Dhurta Host lock screen helper");
        if (code != 0) return code;
        Sc("description", Name, "Lets Dhurta Host show and control the lock screen and admin prompts.");
        Sc("failure", Name, "reset=", "86400", "actions=", "restart/5000/restart/30000//");
        return Sc("start", Name);
    }

    public static int Remove()
    {
        Sc("stop", Name);
        for (var i = 0; i < 40 && Process.GetProcessesByName("DhurtaHost").Any(p => p.SessionId == 0); i++) Thread.Sleep(250);
        return Sc("delete", Name);
    }

    private static int Sc(params string[] arguments)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "sc.exe")) { CreateNoWindow = true, UseShellExecute = false };
        foreach (var a in arguments) start.ArgumentList.Add(a);
        using var sc = Process.Start(start)!;
        sc.WaitForExit(30_000);
        return sc.HasExited ? sc.ExitCode : 1;
    }

    // ── Running as the service ────────────────────────────────────────────

    public static void Run()
    {
        _main = Begin;
        var table = new[] { new ServiceEntry { Name = Name, Main = Marshal.GetFunctionPointerForDelegate(_main) }, default };
        StartServiceCtrlDispatcher(table);
    }

    private static void Begin(int count, IntPtr arguments)
    {
        _handler = (control, _, _, _) =>
        {
            if (control is 1 or 5) { Report(3); Stopping.Set(); } // stop, shutdown
            return 0;
        };
        _status = RegisterServiceCtrlHandlerEx(Name, _handler, IntPtr.Zero);
        Report(4); // running
        Process? helper = null;
        uint session = 0xFFFFFFFF;
        try
        {
            do
            {
                var now = WTSGetActiveConsoleSessionId();
                if (now != session || helper is null || helper.HasExited)
                {
                    Kill(helper);
                    session = now;
                    helper = now == 0xFFFFFFFF ? null : StartHelper(now);
                }
            }
            while (!Stopping.Wait(2000));
        }
        finally
        {
            Kill(helper);
            Report(1); // stopped
        }
    }

    private static void Kill(Process? process)
    {
        try { process?.Kill(); process?.WaitForExit(3000); }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }

    // This service's own token, moved into the session at the screen
    private static Process? StartHelper(uint session)
    {
        if (!Native.OpenProcessToken(Native.GetCurrentProcess(), 0x02000000, out var own)) return null;
        var token = IntPtr.Zero;
        try
        {
            if (!DuplicateTokenEx(own, 0x02000000, IntPtr.Zero, 2, 1, out token)) return null;
            if (!SetTokenInformation(token, 12, ref session, 4)) return null; // session id
            var program = Environment.ProcessPath!;
            var startup = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>(), Desktop = @"winsta0\default" };
            if (!CreateProcessAsUser(token, program, $"\"{program}\" --helper", IntPtr.Zero, IntPtr.Zero, false, 0x08000000, IntPtr.Zero,
                    Path.GetDirectoryName(program)!, ref startup, out var info)) return null;
            Native.CloseHandle(info.Thread);
            Native.CloseHandle(info.Process);
            return Process.GetProcessById(info.ProcessId);
        }
        catch (ArgumentException) { return null; }
        finally
        {
            if (token != IntPtr.Zero) Native.CloseHandle(token);
            Native.CloseHandle(own);
        }
    }

    private static void Report(int state)
    {
        var status = new ServiceStatus { Type = 0x10, State = state, Accepts = state == 4 ? 5 : 0 };
        SetServiceStatus(_status, ref status);
    }

    private delegate void ServiceMain(int count, IntPtr arguments);
    private delegate int Handler(int control, int eventType, IntPtr data, IntPtr context);

    [StructLayout(LayoutKind.Sequential)] private struct ServiceEntry { [MarshalAs(UnmanagedType.LPWStr)] public string? Name; public IntPtr Main; }
    [StructLayout(LayoutKind.Sequential)] private struct ServiceStatus { public int Type, State, Accepts, ExitCode, SpecificCode, CheckPoint, WaitHint; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public int Size; public string? Reserved, Desktop, Title;
        public int X, Y, XSize, YSize, XChars, YChars, Fill, Flags; public short Show, Reserved2;
        public IntPtr Reserved3, Input, Output, Error;
    }
    [StructLayout(LayoutKind.Sequential)] private struct ProcessInfo { public IntPtr Process, Thread; public int ProcessId, ThreadId; }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] private static extern bool StartServiceCtrlDispatcher(ServiceEntry[] table);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr RegisterServiceCtrlHandlerEx(string name, Handler handler, IntPtr context);
    [DllImport("advapi32.dll")] private static extern bool SetServiceStatus(IntPtr handle, ref ServiceStatus status);
    [DllImport("kernel32.dll")] private static extern uint WTSGetActiveConsoleSessionId();
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool DuplicateTokenEx(IntPtr token, uint access, IntPtr attributes, int level, int type, out IntPtr copy);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool SetTokenInformation(IntPtr token, int kind, ref uint value, int length);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcessAsUser(IntPtr token, string program, string commandLine, IntPtr processAttributes, IntPtr threadAttributes,
        bool inherit, uint flags, IntPtr environment, string folder, ref StartupInfo startup, out ProcessInfo info);
}
