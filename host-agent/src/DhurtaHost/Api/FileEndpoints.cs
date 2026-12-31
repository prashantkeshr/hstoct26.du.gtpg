using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DhurtaHost.Services;

namespace DhurtaHost.Api;

// On an encrypted connection (the grant has a key) names, lists and file contents are all sealed,
// so the tunnel sees only sizes and timing.
public static class FileEndpoints
{
    private const int DownloadPiece = 2 * 1024 * 1024;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static void MapFileEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/files");

        group.MapGet("/", (FileTransferService files, AgentSettings settings, HttpContext ctx) =>
            Allowed(files, settings, ctx) is not { } grant ? Denied(settings)
                : Reply(grant, "list", files.Shared.Select(f => new { id = f.Id, name = f.Name, size = f.Size })));

        group.MapPost("/{id}/ticket", (string id, FileTransferService files, AgentSettings settings, HttpContext ctx) =>
        {
            if (Allowed(files, settings, ctx) is not { } grant) return Denied(settings);
            // The browser's own downloader cannot decrypt
            if (grant.Key is not null) return Results.BadRequest(new { error = "This connection downloads in encrypted pieces." });
            var ticket = files.Ticket(Key(ctx)!, id);
            return ticket is null ? Results.NotFound() : Results.Ok(new { ticket });
        });

        // Opened by the browser's own downloader, which cannot send headers
        group.MapGet("/download/{ticket}", (string ticket, FileTransferService files, AgentSettings settings,
            AccessLog log) =>
        {
            if (!settings.AllowFiles || files.Redeem(ticket) is not { } found) return Results.NotFound();
            log.Add("File sent", found.Grant.Client.Note($"File: {found.File.Name}"));
            return Results.File(found.File.Path, "application/octet-stream", found.File.Name, enableRangeProcessing: true);
        });

        group.MapGet("/{id}/piece", async (string id, long offset, FileTransferService files, AgentSettings settings,
            AccessLog log, HttpContext ctx) =>
        {
            if (Allowed(files, settings, ctx) is not { Key: { } key } grant) return Denied(settings);
            if (files.Shared.FirstOrDefault(f => f.Id == id) is not { } file || offset < 0) return Results.NotFound();
            try
            {
                await using var stream = new FileStream(file.Path, FileMode.Open, FileAccess.Read, FileShare.Read);
                var size = stream.Length;
                if (offset > size) return Results.NotFound();
                var piece = new byte[(int)Math.Min(DownloadPiece, size - offset)];
                stream.Position = offset;
                await stream.ReadExactlyAsync(piece, ctx.RequestAborted);
                if (offset == 0) log.Add("File sent", grant.Client.Note($"File: {file.Name}"));
                return Results.Bytes(Sealed.Seal(key, piece, $"down|{id}|{offset}|{size}"), "application/octet-stream");
            }
            catch (IOException) { return Results.NotFound(); }
        });

        // Puts just-sent files where the user dropped or pasted them
        group.MapPost("/place", async (FileTransferService files, AgentSettings settings,
            DropTargetService targets, ClipboardService clipboard, InputService input, ScreenCaptureService capture,
            AdminAccess admin, HttpContext ctx) =>
        {
            if (Allowed(files, settings, ctx) is not { } grant) return Denied(settings);
            PlaceRequest? req;
            try
            {
                if (ctx.Request.ContentLength is not { } length || length > 65_536) return Results.StatusCode(413);
                var body = await ReadAll(ctx, (int)length);
                if (grant.Key is { } key) body = Sealed.Open(key, body, "place");
                req = JsonSerializer.Deserialize<PlaceRequest>(body, Json);
            }
            catch (Exception ex) when (ex is JsonException or CryptographicException) { return Results.BadRequest(new { error = "Bad request" }); }
            if (req is null) return Results.BadRequest(new { error = "Bad request" });

            var names = (req.Names ?? []).Take(100).Where(grant.Received.ContainsKey).Distinct().ToList();
            // Putting files elsewhere is remote control, so view-only keeps them in Downloads
            if (names.Count == 0 || !settings.AllowInput) return Reply(grant, "placed", new { where = "downloads" });

            var drop = req.Mode == "drop";
            var (x, y) = ((int)req.X, (int)req.Y);
            var folder = drop
                ? await targets.FolderAtAsync(x + capture.Area.Left, y + capture.Area.Top)
                : await targets.ForegroundFolderAsync();
            try
            {
                if (folder is not null)
                {
                    FileTransferService.Move(grant, names, folder);
                    return Reply(grant, "placed", new { where = "folder", folder = Path.GetFileName(folder.TrimEnd('\\')) });
                }
                if (!settings.AllowClipboard) return Reply(grant, "placed", new { where = "downloads" });

                await clipboard.SetFilesAsync(names.Select(n => grant.Received[n]).ToList());
                // This request cannot say who entered the admin password, so it never uses the helper
                InputService.NoHelper = admin.IsOn;
                if (drop)
                {
                    input.MouseMove(x, y);
                    input.MouseButton("left", true);
                    input.MouseButton("left", false);
                    InputService.NoHelper = false;
                    await Task.Delay(150);
                    InputService.NoHelper = admin.IsOn;
                }
                foreach (var (code, down) in new[] { ("ControlLeft", true), ("KeyV", true), ("KeyV", false), ("ControlLeft", false) })
                    input.KeyEvent(null, code, down);
                InputService.NoHelper = false;
                return Reply(grant, "placed", new { where = "app" });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.ExternalException)
            {
                return Results.Conflict(new { error = "Could not place it there. The file is in Downloads\\Dhurta." });
            }
        });

        // How much of an interrupted upload arrived, so it can carry on from there
        group.MapGet("/upload/{uploadId}", (string uploadId, FileTransferService files, AgentSettings settings,
            HttpContext ctx) => Allowed(files, settings, ctx) is null ? Denied(settings)
                : Results.Ok(new { received = files.Received(uploadId) }));

        group.MapPost("/upload/{uploadId}", async (string uploadId, string name, long offset, long total, string? batch,
            FileTransferService files, AgentSettings settings, AccessLog log, HttpContext ctx) =>
        {
            if (Allowed(files, settings, ctx) is not { } grant) return Denied(settings);
            if (ctx.Request.ContentLength is not { } length || length > FileTransferService.MaxChunkBytes + 64)
                return Results.StatusCode(413);
            try
            {
                Stream content = ctx.Request.Body;
                var realName = name;
                if (grant.Key is { } key)
                {
                    var sealedName = Convert.FromBase64String(name.Replace('-', '+').Replace('_', '/').PadRight((name.Length + 3) / 4 * 4, '='));
                    realName = Encoding.UTF8.GetString(Sealed.Open(key, sealedName, "name"));
                    content = new MemoryStream(Sealed.Open(key, await ReadAll(ctx, (int)length), $"up|{uploadId}|{offset}|{total}|{batch}|{name}"));
                }
                var saved = await files.WriteChunkAsync(uploadId, realName, batch, offset, total, content, ctx.RequestAborted);
                if (saved is not null)
                {
                    // A folder is placed as one thing, under its top name
                    var top = saved.Split('/')[0];
                    grant.Received[top] = Path.Combine(files.ReceiveFolder, top);
                    log.Add("File received", grant.Client.Note($"File: {saved}"));
                }
                return Reply(grant, "saved", new { saved });
            }
            catch (ArgumentException ex) { return Results.BadRequest(new { error = ex.Message }); }
            catch (Exception ex) when (ex is CryptographicException or FormatException) { return Results.BadRequest(new { error = "Bad request" }); }
            catch (IOException) { return Results.Conflict(new { error = "The file could not be written. Try again." }); }
        });
    }

    private static async Task<byte[]> ReadAll(HttpContext ctx, int length)
    {
        var body = new byte[length];
        await ctx.Request.Body.ReadExactlyAsync(body, ctx.RequestAborted);
        return body;
    }

    private static IResult Reply(FileGrant grant, string label, object value) => grant.Key is { } key
        ? Results.Bytes(Sealed.Seal(key, JsonSerializer.SerializeToUtf8Bytes(value, Json), label), "application/octet-stream")
        : Results.Json(value, Json);

    private static string? Key(HttpContext ctx) => ctx.Request.Headers["X-File-Key"].FirstOrDefault();

    private static FileGrant? Allowed(FileTransferService files, AgentSettings settings, HttpContext ctx) =>
        settings.AllowFiles ? files.Find(Key(ctx)) : null;

    private static IResult Denied(AgentSettings settings) =>
        settings.AllowFiles ? Results.Unauthorized() : Results.StatusCode(403);
}

public sealed record PlaceRequest(string[]? Names, string? Mode, double X, double Y);
