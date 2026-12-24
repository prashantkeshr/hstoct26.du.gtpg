using System.Security.Cryptography;
using System.Text;

namespace DhurtaHost.Services;

/// <summary>
/// The secret shared by this PC and the devices that scanned its code. It travels only in the
/// part of the link after "#", which browsers never send anywhere, so the tunnel cannot learn it.
/// </summary>
public sealed class EncryptionKey(DatabaseService db)
{
    private const string Setting = "e2e_key";
    private readonly object _lock = new();
    private byte[]? _key;

    public byte[] Value
    {
        get
        {
            lock (_lock)
            {
                if (_key is not null) return _key;
                try
                {
                    if (db.GetConfig(Setting) is { } saved)
                        return _key = ProtectedData.Unprotect(Convert.FromBase64String(saved), null, DataProtectionScope.CurrentUser);
                }
                catch (Exception ex) when (ex is CryptographicException or FormatException) { /* copied from another PC: make a new one */ }
                return _key = Create();
            }
        }
    }

    public string Text => Convert.ToBase64String(Value).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>Every device has to scan the code again.</summary>
    public void Renew() { lock (_lock) _key = Create(); }

    private byte[] Create()
    {
        var key = RandomNumberGenerator.GetBytes(32);
        db.SetConfig(Setting, Convert.ToBase64String(ProtectedData.Protect(key, null, DataProtectionScope.CurrentUser)));
        return key;
    }
}

/// <summary>
/// One connection's encryption: separate keys for each direction, made from the shared secret and
/// a random number from each side, and a message counter so nothing can be replayed or reordered.
/// </summary>
public sealed class SecureChannel
{
    private const int TagBytes = 16;
    private readonly AesGcm _send, _receive;
    private ulong _sent, _received;

    /// <summary>Encrypts this connection's file transfers.</summary>
    public byte[] FileKey { get; }

    public SecureChannel(byte[] key, byte[] clientNonce, byte[] hostNonce)
    {
        byte[] salt = [.. clientNonce, .. hostNonce];
        byte[] Derive(string use) => HKDF.DeriveKey(HashAlgorithmName.SHA256, key, 32, salt, Encoding.ASCII.GetBytes(use));
        _send = new AesGcm(Derive("dhurta host to viewer"), TagBytes);
        _receive = new AesGcm(Derive("dhurta viewer to host"), TagBytes);
        FileKey = Derive("dhurta files");
    }

    private static byte[] Counter(ulong n)
    {
        var nonce = new byte[12];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt64BigEndian(nonce.AsSpan(4), n);
        return nonce;
    }

    /// <summary>Calls must be made in the order the results are sent.</summary>
    public byte[] Seal(bool binary, ReadOnlySpan<byte> data)
    {
        var plain = new byte[data.Length + 1];
        plain[0] = binary ? (byte)1 : (byte)0;
        data.CopyTo(plain.AsSpan(1));
        var packet = new byte[plain.Length + TagBytes];
        _send.Encrypt(Counter(_sent++), plain, packet.AsSpan(0, plain.Length), packet.AsSpan(plain.Length));
        return packet;
    }

    /// <summary>Returns a text message, or null when it is not what the other side sealed next.</summary>
    public string? Open(ReadOnlySpan<byte> packet)
    {
        if (packet.Length <= TagBytes) return null;
        var plain = new byte[packet.Length - TagBytes];
        try { _receive.Decrypt(Counter(_received++), packet[..plain.Length], packet[plain.Length..], plain); }
        catch (CryptographicException) { return null; }
        return plain[0] == 0 ? Encoding.UTF8.GetString(plain, 1, plain.Length - 1) : null;
    }
}

/// <summary>For file pieces and lists sent over HTTP: a random nonce, then the data. The label ties it to its place.</summary>
public static class Sealed
{
    public static byte[] Seal(byte[] key, ReadOnlySpan<byte> data, string label)
    {
        var packet = new byte[12 + data.Length + 16];
        RandomNumberGenerator.Fill(packet.AsSpan(0, 12));
        using var aes = new AesGcm(key, 16);
        aes.Encrypt(packet.AsSpan(0, 12), data, packet.AsSpan(12, data.Length), packet.AsSpan(12 + data.Length), Encoding.UTF8.GetBytes(label));
        return packet;
    }

    public static byte[] Open(byte[] key, ReadOnlySpan<byte> packet, string label)
    {
        if (packet.Length < 28) throw new CryptographicException("Too short");
        var plain = new byte[packet.Length - 28];
        using var aes = new AesGcm(key, 16);
        aes.Decrypt(packet[..12], packet.Slice(12, plain.Length), packet[^16..], plain, Encoding.UTF8.GetBytes(label));
        return plain;
    }
}
