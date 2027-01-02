using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32;

namespace DhurtaHost.Services;

/// <summary>
/// Restarts Windows so that it comes back by itself: "shutdown /g" signs the same person in
/// again and locks the screen at once, so this app starts behind the lock and can be reached.
/// Windows does not do this after a power cut or a full shut down.
/// </summary>
public static class PcLock
{
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool LockWorkStation();

    public static Func<bool> Run { get; set; } = LockWorkStation; // a test replaces it
}

public static class PcRestart
{
    /// <summary>Time for the reply to reach whoever asked, in seconds.</summary>
    public const int Delay = 20;

    public static Func<bool> Run { get; set; } = () => // a test replaces it
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "shutdown.exe")) { CreateNoWindow = true, UseShellExecute = false };
        foreach (var a in new[] { "/g", "/t", Delay.ToString(), "/c", "Restart asked from Dhurta Host. Unsaved work will be lost." })
            start.ArgumentList.Add(a);
        using var shutdown = Process.Start(start);
        return shutdown is not null && shutdown.WaitForExit(10_000) && shutdown.ExitCode == 0;
    };

    /// <summary>Whether Windows has been told not to sign back in after a restart.</summary>
    public static bool SignBackInBlocked()
    {
        try
        {
            using var policy = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System");
            if (policy?.GetValue("DisableAutomaticRestartSignOn") is 1) return true;
            using var chosen = Registry.LocalMachine.OpenSubKey(
                $@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon\UserARSO\{WindowsIdentity.GetCurrent().User?.Value}");
            return chosen?.GetValue("OptOut") is 1;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return false; }
    }

    /// <summary>Asks Windows to start the app again after a restart, besides "Start with Windows".</summary>
    public static void StartAfterRestart() => RegisterApplicationRestart("--tray", 0);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegisterApplicationRestart(string commandLine, int flags);
}
