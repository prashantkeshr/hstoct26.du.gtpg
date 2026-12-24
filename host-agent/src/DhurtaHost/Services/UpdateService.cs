using System.Security.Cryptography;
using System.Text.Json;

namespace DhurtaHost.Services;

public sealed record Release(Version Version, string Url, string Sha256, long Size);

/// <summary>
/// Looks for a newer release on GitHub and downloads it. Nothing is installed without a
/// click, and a file is only run if it matches the fingerprint published with the release.
/// </summary>
public sealed class UpdateService
{
    private const string Repository = "prashantkeshr/hstoct26.du.gtpg";
    private static readonly HttpClient Http = CreateClient();

    public static Version Current => typeof(UpdateService).Assembly.GetName().Version is { } v
        ? new Version(v.Major, v.Minor, v.Build) : new Version(0, 0, 0);

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("DhurtaHost-updater");
        return client;
    }

    /// <summary>The newer release, or null when this one is current.</summary>
    public async Task<Release?> FindNewerAsync(Version current)
    {
        using var reply = await Http.GetAsync($"https://api.github.com/repos/{Repository}/releases/latest");
        reply.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await reply.Content.ReadAsStringAsync());
        return Parse(json.RootElement, current);
    }

    public static Release? Parse(JsonElement release, Version current)
    {
        if (!Version.TryParse(release.GetProperty("tag_name").GetString()?.TrimStart('v'), out var version)
            || version <= current) return null;
        var name = $"DhurtaHost-Setup-v{version}.exe";
        foreach (var asset in release.GetProperty("assets").EnumerateArray())
        {
            if (asset.GetProperty("name").GetString() != name) continue;
            var url = asset.GetProperty("browser_download_url").GetString()!;
            var digest = asset.TryGetProperty("digest", out var d) ? d.GetString() : null;
            // Only this project's own downloads, and only with a fingerprint to check
            if (url != $"https://github.com/{Repository}/releases/download/v{version}/{name}"
                || digest is null || !digest.StartsWith("sha256:")) return null;
            return new Release(version, url, digest[7..], asset.GetProperty("size").GetInt64());
        }
        return null;
    }

    /// <summary>
    /// Downloads and checks the installer. The returned stream keeps the file from being
    /// changed until it is disposed, so what runs is what was checked.
    /// </summary>
    public async Task<(string Path, FileStream Lock)> DownloadAsync(Release release, string folder, IProgress<int>? progress = null)
    {
        Directory.CreateDirectory(folder);
        var path = System.IO.Path.Combine(folder, $"DhurtaHost-Setup-v{release.Version}.exe");
        using (var reply = await Http.GetAsync(release.Url, HttpCompletionOption.ResponseHeadersRead))
        {
            reply.EnsureSuccessStatusCode();
            await using var source = await reply.Content.ReadAsStreamAsync();
            await using var target = File.Create(path);
            var buffer = new byte[1 << 16];
            long done = 0;
            for (int read; (read = await source.ReadAsync(buffer)) > 0;)
            {
                await target.WriteAsync(buffer.AsMemory(0, read));
                done += read;
                if (release.Size > 0) progress?.Report((int)Math.Min(100, done * 100 / release.Size));
            }
        }
        var held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (!string.Equals(Convert.ToHexString(await SHA256.HashDataAsync(held)), release.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            held.Dispose();
            File.Delete(path);
            throw new InvalidDataException("The download does not match the published fingerprint.");
        }
        return (path, held);
    }
}
