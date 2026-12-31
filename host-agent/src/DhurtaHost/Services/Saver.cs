namespace DhurtaHost.Services;

/// <summary>Decides when to spend less power and data.</summary>
public static class Saver
{
    public const int Off = 0, Automatic = 1, Always = 2;
    public const int Low = 20, Recovered = 23; // percent; the gap stops it switching to and fro

    /// <param name="battery">Percent left, or null on a PC with no battery or when unknown.</param>
    /// <param name="saving">Whether it is saving power already.</param>
    public static bool Power(int mode, bool pluggedIn, int? battery, bool saving) => mode switch
    {
        Always => true,
        Automatic => !pluggedIn && battery is { } left && left < (saving ? Recovered : Low),
        _ => false,
    };
}
