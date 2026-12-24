using System.Runtime.InteropServices;

namespace DhurtaHost.Services;

/// <summary>
/// Stops Windows from idling into sleep. The screen is kept on too, because PCs with
/// Modern Standby go to sleep as soon as the screen turns off.
/// Closing the lid or pressing the power button still sleeps the PC.
/// </summary>
public static class PowerKeeper
{
    private const uint Continuous = 0x80000000, SystemRequired = 0x1, DisplayRequired = 0x2;

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint flags);

    /// <summary>The request belongs to the calling thread, so always call from the UI thread.</summary>
    public static void Set(bool keepAwake) =>
        SetThreadExecutionState(keepAwake ? Continuous | SystemRequired | DisplayRequired : Continuous);
}
