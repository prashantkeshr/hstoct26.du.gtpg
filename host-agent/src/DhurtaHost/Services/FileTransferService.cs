using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace DhurtaHost.Services;

public sealed record SharedFile(string Id, string Name, long Size, string Path);
public sealed record FileGrant(ClientInfo Client)
{
    /// <summary>Saved name → full path, for files this connection sent.</summary>
    public ConcurrentDictionary<string, string> Received { get; } = new();
    /// <summary>Set on encrypted connections.</summary>
    public byte[]? Key { get; init; }
}

/// <summary>
/// Files move only for a device with a live connection (its grant key), only into one
/// folder, and only out of the list picked in the desktop window.
/// </summary>
public sealed partial class FileTransferService
{
    public const long MaxFileBytes = 2L * 1024 * 1024 * 1024;
    public const int MaxChunkBytes = 8 * 1024 * 1024;

    private readonly ConcurrentDictionary<string, FileGrant> _grants = new();
    // One folder per send, so a new send never mixes into an older folder
    private readonly ConcurrentDictionary<string, Lazy<string>> _folders = new();
    private readonly ConcurrentDictionary<string, SharedFile> _shared = new();
    private readonly ConcurrentDictionary<string, (string Key, string FileId, DateTime Until)> _tickets = new();

    public string ReceiveFolder { get; } = Environment.GetEnvironmentVariable("DHURTA_DATA_DIR") is { } test
        ? System.IO.Path.Combine(test, "received")
        : System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "Dhurta");

    // ── Grants: one per live connection ───────────────────────────────────
    public string Grant(ClientInfo client, byte[]? encryption = null)
    {
        var key = Random();
        _grants[key] = new FileGrant(client) { Key = encryption };
        return key;
    }

    public void Revoke(string key) => _grants.TryRemove(key, out _);

    public FileGrant? Find(string? key) => key is not null && _grants.TryGetValue(key, out var g) ? g : null;

    // ── PC → device ───────────────────────────────────────────────────────
    public IReadOnlyList<SharedFile> Shared => _shared.Values.OrderBy(f => f.Name).ToList();

    public void Share(IEnumerable<string> paths)
    {
        foreach (var path in paths)
        {
            var info = new FileInfo(path);
            if (!info.Exists || _shared.Values.Any(f => f.Path == info.FullName)) continue;
            var file = new SharedFile(Random(), info.Name, info.Length, info.FullName);
            _shared[file.Id] = file;
        }
    }

    public void StopSharing()
    {
        _shared.Clear();
        // Zips made for sharing are copies; remove them
        var shared = System.IO.Path.Combine(DatabaseService.DataDirectory, "shared");
        try { if (Directory.Exists(shared)) Directory.Delete(shared, recursive: true); }
        catch (IOException) { /* still being downloaded */ }
    }

    public string? Ticket(string key, string fileId)
    {
        if (!_shared.ContainsKey(fileId)) return null;
        var ticket = Random();
        _tickets[ticket] = (key, fileId, DateTime.UtcNow.AddMinutes(10));
        return ticket;
    }

    // A ticket dies with its connection, with "Stop sharing" and after ten minutes
    public (SharedFile File, FileGrant Grant)? Redeem(string ticket)
    {
        if (!_tickets.TryGetValue(ticket, out var t) || t.Until < DateTime.UtcNow) return null;
        return Find(t.Key) is { } grant && _shared.TryGetValue(t.FileId, out var file) && System.IO.File.Exists(file.Path)
            ? (file, grant) : null;
    }

    /// <summary>Moves received files into a folder the PC itself chose.</summary>
    public static void Move(FileGrant grant, IEnumerable<string> names, string folder)
    {
        foreach (var name in names)
        {
            if (!grant.Received.TryGetValue(name, out var path)) continue;
            var target = FreeName(folder, name);
            if (System.IO.File.Exists(path)) System.IO.File.Move(path, target);
            else if (Directory.Exists(path)) Directory.Move(path, target);
            else continue;
            grant.Received.TryRemove(name, out _);
        }
    }

    // ── Device → PC, in chunks because the tunnel limits request size ─────
    /// <returns>The saved name once the last chunk has arrived, otherwise null.</returns>
    public async Task<string?> WriteChunkAsync(
        string uploadId, string name, string? batch, long offset, long total, Stream body, CancellationToken ct)
    {
        if (!UploadId().IsMatch(uploadId) || total < 0 || total > MaxFileBytes || offset < 0 || offset > total)
            throw new ArgumentException("Bad upload request");

        Directory.CreateDirectory(ReceiveFolder);
        var part = System.IO.Path.Combine(ReceiveFolder, $".{uploadId}.part");
        await using (var file = new FileStream(part, offset == 0 ? FileMode.Create : FileMode.Open,
                         FileAccess.Write, FileShare.None))
        {
            if (file.Length != offset) throw new IOException("Chunk out of order");
            file.Position = offset;
            var buffer = new byte[81920];
            int read;
            while ((read = await body.ReadAsync(buffer, ct)) > 0)
            {
                if (file.Position + read > total) throw new ArgumentException("More data than announced");
                await file.WriteAsync(buffer.AsMemory(0, read), ct);
            }
            if (file.Length < total) return null;
        }

        // "." and ".." are dropped rather than turned into folders
        var parts = name.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Where(p => p is not ("." or "..")).ToArray();
        if (parts.Length > 20) throw new ArgumentException("Folders are nested too deeply");
        if (parts.Length <= 1)
        {
            var target = FreeName(ReceiveFolder, SafeName(name));
            System.IO.File.Move(part, target);
            return System.IO.Path.GetFileName(target);
        }

        // Every part is cleaned separately, so nothing can climb out of the receive folder
        var clean = parts.Select(SafeName).ToArray();
        clean[0] = _folders.GetOrAdd($"{batch}/{clean[0]}", _ => new Lazy<string>(() =>
        {
            var folder = FreeName(ReceiveFolder, clean[0]);
            Directory.CreateDirectory(folder);
            return System.IO.Path.GetFileName(folder);
        })).Value;
        var directory = System.IO.Path.Combine([ReceiveFolder, .. clean[..^1]]);
        Directory.CreateDirectory(directory);
        var file2 = FreeName(directory, clean[^1]);
        System.IO.File.Move(part, file2);
        return string.Join('/', [.. clean[..^1], System.IO.Path.GetFileName(file2)]);
    }

    public long Received(string uploadId)
    {
        if (!UploadId().IsMatch(uploadId)) return 0;
        var part = new FileInfo(System.IO.Path.Combine(ReceiveFolder, $".{uploadId}.part"));
        return part.Exists ? part.Length : 0;
    }

    /// <summary>A whole folder is offered as one zip file.</summary>
    public async Task ShareFolderAsync(string folder)
    {
        var shared = System.IO.Path.Combine(DatabaseService.DataDirectory, "shared");
        Directory.CreateDirectory(shared);
        var zip = FreeName(shared, new DirectoryInfo(folder).Name.TrimEnd('\\', ':') + ".zip");
        await Task.Run(() => System.IO.Compression.ZipFile.CreateFromDirectory(folder, zip));
        Share([zip]);
    }

    // The name comes from the other device: no folders, no characters or names Windows treats specially
    public static string SafeName(string name)
    {
        var bare = name.Replace('\\', '/').Split('/')[^1];
        var clean = string.Concat(bare.Select(c => System.IO.Path.GetInvalidFileNameChars().Contains(c) || char.IsControl(c) ? '_' : c))
            .Trim().TrimEnd('.', ' ').TrimStart('.');
        if (clean.Length == 0) clean = "file";
        if (ReservedName().IsMatch(clean)) clean = "_" + clean;
        if (clean.Length > 120) clean = clean[^120..];
        return clean;
    }

    private static string FreeName(string folder, string name)
    {
        var path = System.IO.Path.Combine(folder, name);
        for (var n = 2; System.IO.File.Exists(path) || Directory.Exists(path); n++)
            path = System.IO.Path.Combine(folder,
                $"{System.IO.Path.GetFileNameWithoutExtension(name)} ({n}){System.IO.Path.GetExtension(name)}");
        return path;
    }

    private static string Random() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();

    [GeneratedRegex("^[a-f0-9]{32}$")] private static partial Regex UploadId();
    [GeneratedRegex(@"^(CON|PRN|AUX|NUL|COM\d|LPT\d)(\..*)?$", RegexOptions.IgnoreCase)] private static partial Regex ReservedName();
}
