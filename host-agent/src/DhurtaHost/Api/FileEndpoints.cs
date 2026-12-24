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
            log.Add("File sent", found.Grant.Client);
            return Results.File(found.File.Path, "application/octet-stream", found.File.Name, enableRangeProcessing: true);
        });

        group.MapPost("/upload/{uploadId}", async (string uploadId, string name, long offset, long total,
            FileTransferService files, AgentSettings settings, AccessLog log, HttpContext ctx) =>
        {
            if (Allowed(files, settings, ctx) is not { } grant) return Denied(settings);
            if (ctx.Request.ContentLength is not { } length || length > FileTransferService.MaxChunkBytes)
                return Results.StatusCode(413);
            try
            {
                var saved = await files.WriteChunkAsync(uploadId, name, offset, total, ctx.Request.Body, ctx.RequestAborted);
                if (saved is not null) log.Add("File received", grant.Client);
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
