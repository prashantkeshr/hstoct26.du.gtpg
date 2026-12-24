using DhurtaHost.Services;

namespace DhurtaHost.Api;

public static class FileEndpoints
{
    public static void MapFileEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/files");

        group.MapGet("/", (FileTransferService files, AgentSettings settings, HttpContext ctx) =>
            Allowed(files, settings, ctx) is null ? Denied(settings)
                : Results.Ok(files.Shared.Select(f => new { id = f.Id, name = f.Name, size = f.Size })));

        group.MapPost("/{id}/ticket", (string id, FileTransferService files, AgentSettings settings, HttpContext ctx) =>
        {
            if (Allowed(files, settings, ctx) is null) return Denied(settings);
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

        // Puts just-sent files where the user dropped or pasted them
        group.MapPost("/place", async (PlaceRequest req, FileTransferService files, AgentSettings settings,
            DropTargetService targets, ClipboardService clipboard, InputService input, ScreenCaptureService capture,
            HttpContext ctx) =>
        {
            if (Allowed(files, settings, ctx) is not { } grant) return Denied(settings);
            var names = (req.Names ?? []).Take(100).Where(grant.Received.ContainsKey).Distinct().ToList();
            // Putting files elsewhere is remote control, so view-only keeps them in Downloads
            if (names.Count == 0 || !settings.AllowInput) return Results.Ok(new { where = "downloads" });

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
                    return Results.Ok(new { where = "folder", folder = Path.GetFileName(folder.TrimEnd('\\')) });
                }
                if (!settings.AllowClipboard) return Results.Ok(new { where = "downloads" });

                await clipboard.SetFilesAsync(names.Select(n => grant.Received[n]).ToList());
                if (drop)
                {
                    input.MouseMove(x, y);
                    input.MouseButton("left", true);
                    input.MouseButton("left", false);
                    await Task.Delay(150);
                }
                foreach (var (code, down) in new[] { ("ControlLeft", true), ("KeyV", true), ("KeyV", false), ("ControlLeft", false) })
                    input.KeyEvent(null, code, down);
                return Results.Ok(new { where = "app" });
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
            if (ctx.Request.ContentLength is not { } length || length > FileTransferService.MaxChunkBytes)
                return Results.StatusCode(413);
            try
            {
                var saved = await files.WriteChunkAsync(uploadId, name, batch, offset, total, ctx.Request.Body, ctx.RequestAborted);
                if (saved is not null)
                {
                    // A folder is placed as one thing, under its top name
                    var top = saved.Split('/')[0];
                    grant.Received[top] = Path.Combine(files.ReceiveFolder, top);
                    log.Add("File received", grant.Client.Note($"File: {saved}"));
                }
                return Results.Ok(new { saved });
            }
            catch (ArgumentException ex) { return Results.BadRequest(new { error = ex.Message }); }
            catch (IOException) { return Results.Conflict(new { error = "The file could not be written. Try again." }); }
        });
    }

    private static string? Key(HttpContext ctx) => ctx.Request.Headers["X-File-Key"].FirstOrDefault();

    private static FileGrant? Allowed(FileTransferService files, AgentSettings settings, HttpContext ctx) =>
        settings.AllowFiles ? files.Find(Key(ctx)) : null;

    private static IResult Denied(AgentSettings settings) =>
        settings.AllowFiles ? Results.Unauthorized() : Results.StatusCode(403);
}

public sealed record PlaceRequest(string[]? Names, string? Mode, double X, double Y);
