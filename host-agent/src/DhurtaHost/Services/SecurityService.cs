using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DhurtaHost.Services;

public sealed record TrustedDevice(string Hash, string Name, DateTime Added, bool ViewOnly);

/// <summary>Two-step sign-in codes and the devices that may connect without being asked.</summary>
public sealed class SecurityService
{
    private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
    private readonly DatabaseService _db;
    private readonly object _gate = new();

    public SecurityService(DatabaseService db) => _db = db;

    /// <summary>Shown only in the window on this PC, and needed to create the first account.</summary>
    public string SetupCode { get; } = RandomNumberGenerator.GetInt32(1_000_000).ToString("D6");

    public bool TwoFactorOn => !string.IsNullOrEmpty(_db.GetConfig("totp_secret"));

    public static string NewSecret() =>
        string.Concat(Enumerable.Range(0, 32).Select(_ => Alphabet[RandomNumberGenerator.GetInt32(32)]));

    /// <summary>Turns two-step sign-in on if the code proves the app has the secret. Returns backup codes.</summary>
    public IReadOnlyList<string>? Enable(string secret, string code)
    {
        lock (_gate)
        {
            if (Match(secret, code) is not { } step) return null;
            var backups = Enumerable.Range(0, 8).Select(_ => Convert.ToHexString(RandomNumberGenerator.GetBytes(5))).ToList();
            _db.SetSecret("totp_secret", secret);
            _db.SetConfig("totp_last", step.ToString());
            _db.SetConfig("totp_backup", JsonSerializer.Serialize(backups.Select(Hash)));
            return backups;
        }
    }

    public void Disable()
    {
        foreach (var key in new[] { "totp_secret", "totp_last", "totp_backup" }) _db.SetConfig(key, "");
    }

    /// <summary>Accepts a current app code once, or an unused backup code once.</summary>
    public bool VerifyCode(string code)
    {
        lock (_gate)
        {
            code = code.Replace(" ", "").Replace("-", "");
            // Unreadable (copied from another account): only the backup codes work
            if (_db.GetSecret("totp_secret") is { } secret && Match(secret, code) is { } step)
            {
                if (long.TryParse(_db.GetConfig("totp_last"), out var last) && step <= last) return false;
                _db.SetConfig("totp_last", step.ToString());
                return true;
            }
            var backups = JsonSerializer.Deserialize<List<string>>(_db.GetConfig("totp_backup") is { Length: > 0 } json ? json : "[]")!;
            if (!backups.Remove(Hash(code.ToUpperInvariant()))) return false;
            _db.SetConfig("totp_backup", JsonSerializer.Serialize(backups));
            return true;
        }
    }

    public static string CodeFor(string secret, long step)
    {
        var key = new byte[secret.Length * 5 / 8];
        int buffer = 0, bits = 0, index = 0;
        foreach (var c in secret)
        {
            buffer = (buffer << 5) | Alphabet.IndexOf(c);
            bits += 5;
            if (bits >= 8 && index < key.Length) key[index++] = (byte)(buffer >> (bits -= 8));
        }
        var counter = BitConverter.GetBytes(System.Net.IPAddress.HostToNetworkOrder(step));
        var hash = HMACSHA1.HashData(key, counter);
        var offset = hash[^1] & 0x0F;
        var value = ((hash[offset] & 0x7F) << 24) | (hash[offset + 1] << 16) | (hash[offset + 2] << 8) | hash[offset + 3];
        return (value % 1_000_000).ToString("D6");
    }

    public static long CurrentStep => DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30;

    // One step either side allows for a phone clock that is slightly off
    internal static long? Match(string secret, string code)
    {
        for (var drift = -1; drift <= 1; drift++)
            if (CryptographicOperations.FixedTimeEquals(
                    Encoding.ASCII.GetBytes(CodeFor(secret, CurrentStep + drift)), Encoding.ASCII.GetBytes(code)))
                return CurrentStep + drift;
        return null;
    }

    // ── Trusted devices ──────────────────────────────────────────────────

    public IReadOnlyList<TrustedDevice> Trusted =>
        _db.GetConfig("trusted_devices") is { Length: > 0 } json ? JsonSerializer.Deserialize<List<TrustedDevice>>(json)! : [];

    /// <summary>Returns the secret the browser keeps; only its hash is stored here.</summary>
    public string Trust(string name, bool viewOnly)
    {
        lock (_gate)
        {
            var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            var list = Trusted.Append(new TrustedDevice(Hash(token), name, DateTime.Now, viewOnly)).TakeLast(20);
            _db.SetConfig("trusted_devices", JsonSerializer.Serialize(list));
            return token;
        }
    }

    public TrustedDevice? Find(string? token) =>
        string.IsNullOrEmpty(token) ? null : Trusted.FirstOrDefault(d => d.Hash == Hash(token));

    public void ForgetAll() => _db.SetConfig("trusted_devices", "");

    private static string Hash(string value) => Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
