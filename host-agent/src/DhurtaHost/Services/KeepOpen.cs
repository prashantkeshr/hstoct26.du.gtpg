using System.Diagnostics;
using System.Security;
using System.Security.Principal;

namespace DhurtaHost.Services;

/// <summary>
/// Opens the app again if it was killed or crashed. A Windows scheduled task looks every two
/// minutes; a mark left while the app runs tells it apart from the owner choosing Exit.
/// </summary>
public static class KeepOpen
{
    public const string TaskName = "Dhurta Host keep open";
    private static string Mark => Path.Combine(DatabaseService.DataDirectory, "keep-open.txt");

    public static void Running()
    {
        try { File.WriteAllText(Mark, DateTime.UtcNow.ToString("O")); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Exit was chosen, or Windows is signing out: leave it closed.</summary>
    public static void Closed()
    {
        try { File.Delete(Mark); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    // A mark from before the last restart of the PC says nothing: "Start with Windows" decides that
    public static bool ShouldReopen =>
        File.Exists(Mark) && File.GetLastWriteTimeUtc(Mark) > DateTime.UtcNow - TimeSpan.FromMilliseconds(Environment.TickCount64);

    /// <summary>What the task runs. Does nothing when the app is running or was closed on purpose.</summary>
    public static void Check(string singleInstance)
    {
        if (Mutex.TryOpenExisting(singleInstance, out var running)) { running.Dispose(); return; }
        if (ShouldReopen) Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--tray") { UseShellExecute = false });
    }

    /// <summary>Only for the installed app: a copy being developed or tested adds nothing to Windows.</summary>
    public static void Apply(bool on)
    {
        var program = Environment.ProcessPath!;
        if (!program.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return;
        if (!on) { Schedule("/delete", "/tn", TaskName, "/f"); return; }
        if (!Register(TaskName, program, "--keep-alive"))
            AppLog.Write("WARN", "KeepOpen", "Windows did not accept the task that reopens the app");
    }

    public static bool Register(string name, string program, string arguments)
    {
        var file = Path.Combine(DatabaseService.DataDirectory, "keep-open.xml");
        try
        {
            File.WriteAllText(file, Definition(program, arguments, WindowsIdentity.GetCurrent().Name), System.Text.Encoding.Unicode);
            return Schedule("/create", "/tn", name, "/xml", file, "/f");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        finally { try { File.Delete(file); } catch (IOException) { } }
    }

    // Written out in full: the defaults would skip it on battery and end it after three days
    private static string Definition(string program, string arguments, string user) => $"""
        <?xml version="1.0" encoding="UTF-16"?>
        <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
          <Triggers>
            <TimeTrigger>
              <Repetition><Interval>PT2M</Interval></Repetition>
              <StartBoundary>2020-01-01T00:00:00</StartBoundary>
            </TimeTrigger>
          </Triggers>
          <Principals>
            <Principal id="Author">
              <UserId>{SecurityElement.Escape(user)}</UserId>
              <LogonType>InteractiveToken</LogonType>
              <RunLevel>LeastPrivilege</RunLevel>
            </Principal>
          </Principals>
          <Settings>
            <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
            <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
            <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
            <StartWhenAvailable>true</StartWhenAvailable>
            <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
          </Settings>
          <Actions Context="Author">
            <Exec>
              <Command>{SecurityElement.Escape(program)}</Command>
              <Arguments>{SecurityElement.Escape(arguments)}</Arguments>
            </Exec>
          </Actions>
        </Task>
        """;

    public static bool Schedule(params string[] arguments)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe")) { CreateNoWindow = true, UseShellExecute = false };
        foreach (var a in arguments) start.ArgumentList.Add(a);
        try
        {
            using var tool = Process.Start(start)!;
            return tool.WaitForExit(20_000) && tool.ExitCode == 0;
        }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }
}
