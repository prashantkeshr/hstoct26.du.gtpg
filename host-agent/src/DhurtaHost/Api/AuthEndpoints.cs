using DhurtaHost.Models;
using DhurtaHost.Services;

namespace DhurtaHost.Api;

public static class AuthEndpoints
{
    public static void MapAuthEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/auth");

        // ── Setup: create owner account (first-run only) ──────────────────
        group.MapPost("/setup", async (SetupRequest req, DatabaseService db,
            AuthService auth, DeviceService device, SecurityService security, RateLimiterService limiter,
            AccessLog log, HttpContext ctx) =>
        {
            if (db.HasOwner())
                return Results.Conflict(new { error = "Owner already configured." });

            if (limiter.IsAuthLocked(GetClientIp(ctx)) || limiter.IsSignInLocked)
                return Results.StatusCode(429);
            if (req.Code?.Trim() != security.SetupCode)
            {
                AuthFailure(limiter, GetClientIp(ctx), log, ctx);
                return Results.BadRequest(new { error = "Enter the setup code shown in Dhurta Host on your PC." });
            }

            if (string.IsNullOrWhiteSpace(req.Username) || req.Username.Length > 64)
                return Results.BadRequest(new { error = "Invalid username." });

            if (string.IsNullOrWhiteSpace(req.Password) || req.Password.Length < 12)
                return Results.BadRequest(new { error = "Password must be at least 12 characters." });

            var user = new User
            {
                Id = AuthService.NewId(),
                Username = req.Username.Trim().ToLowerInvariant(),
                PasswordHash = auth.HashPassword(req.Password),
                CreatedAt = DateTime.UtcNow,
                IsOwner = true,
            };
            db.InsertUser(user);

            return Results.Ok(new { message = "Owner account created. You can now log in." });
        });

        // ── Login ─────────────────────────────────────────────────────────
        group.MapPost("/login", async (LoginRequest req, DatabaseService db,
            AuthService auth, DeviceService device, RateLimiterService limiter, AccessLog log, SecurityService security, HttpContext ctx) =>
        {
            var ip = GetClientIp(ctx);

            if (limiter.IsAuthLocked(ip) || limiter.IsSignInLocked)
                return Results.StatusCode(429);

            if (string.IsNullOrEmpty(req.Username) || string.IsNullOrEmpty(req.Password))
                return AuthFailure(limiter, ip, log, ctx);

            var user = db.GetUserByUsername(req.Username.Trim().ToLowerInvariant());
            if (user is null || !auth.VerifyPassword(req.Password, user.PasswordHash))
                return AuthFailure(limiter, ip, log, ctx);

            // The password was right; ask for the second step
            if (security.TwoFactorOn)
            {
                if (string.IsNullOrWhiteSpace(req.Code))
                    return Results.Json(new { needsCode = true }, statusCode: 401);
                if (!security.VerifyCode(req.Code))
                    return AuthFailure(limiter, ip, log, ctx);
            }

            var (accessToken, refreshToken, session) =
                auth.IssueTokens(user, device.Self.Id, ip);
            session.Method = security.TwoFactorOn ? "Password and code" : "Password";
            db.InsertSession(session);
            log.Add("Signed in", ClientInfo.From(ctx).Note($"Signed in with: {session.Method}"));

            return Results.Ok(new
            {
                accessToken,
                refreshToken,
                expiresIn = 900,       // 15 min in seconds
                sessionId = session.Id,
            });
        });

        // ── Login with access key ─────────────────────────────────────────
        group.MapPost("/login-key", async (AccessKeyLoginRequest req, DatabaseService db,
            AuthService auth, DeviceService device, RateLimiterService limiter, AccessLog log, HttpContext ctx) =>
        {
            var ip = GetClientIp(ctx);

            if (limiter.IsAuthLocked(ip) || limiter.IsSignInLocked)
                return Results.StatusCode(429);

            if (string.IsNullOrEmpty(req.Key))
                return AuthFailure(limiter, ip, log, ctx);

            var activeKeys = db.GetActiveAccessKeys(device.Self.Id);
            AccessKey? matchedKey = null;

            foreach (var k in activeKeys)
            {
                if (auth.VerifyAccessKey(req.Key, k))
                {
                    matchedKey = k;
                    break;
                }
            }

            if (matchedKey is null)
                return AuthFailure(limiter, ip, log, ctx);

            db.TouchAccessKey(matchedKey.Id);

            // Access keys authenticate as the device owner
            var owner = db.GetOwner();

            if (owner is null)
                return Results.StatusCode(500);

            var (accessToken, refreshToken, session) =
                auth.IssueTokens(owner, device.Self.Id, ip);
            session.KeyId = matchedKey.Id;
            session.Method = $"Access key “{matchedKey.Label}”";
            db.InsertSession(session);
            log.Add("Signed in", ClientInfo.From(ctx).Note($"Signed in with: {session.Method}"));

            return Results.Ok(new
            {
                accessToken,
                refreshToken,
                expiresIn = 900,
                sessionId = session.Id,
            });
        });

        // ── Refresh ───────────────────────────────────────────────────────
        group.MapPost("/refresh", async (RefreshRequest req, DatabaseService db,
            AuthService auth, DeviceService device, DhurtaHost.Handlers.WebSocketHandler sessions, HttpContext ctx) =>
        {
            var ip = GetClientIp(ctx);

            if (string.IsNullOrEmpty(req.RefreshToken))
                return Results.Unauthorized();

            // Validate current access token (even if expired, get session id)
            var principal = auth.ValidateAccessToken(req.AccessToken ?? "", allowExpired: true);
            var sessionId = principal is not null ? auth.GetSessionId(principal) : null;

            if (sessionId is null) return Results.Unauthorized();

            var session = db.GetSessionById(sessionId);
            if (session is null || session.ExpiresAt < DateTime.UtcNow
                || !auth.VerifyRefreshToken(req.RefreshToken, session.RefreshTokenHash))
                return Results.Unauthorized();

            // Revoke old session, issue new one
            // Only one of two renewals arriving together may carry on
            if (!db.RevokeSession(sessionId)) return Results.Unauthorized();

            var user = db.GetUser(session.UserId);
            if (user is null) return Results.Unauthorized();

            var (newAccessToken, newRefreshToken, newSession) =
                auth.IssueTokens(user, device.Self.Id, ip);
            // Renewing never extends the sign-in beyond its first expiry
            newSession.ExpiresAt = session.ExpiresAt;
            newSession.KeyId = session.KeyId;
            newSession.Approval = session.Approval;
            newSession.Method = session.Method;
            db.InsertSession(newSession);
            sessions.SessionRenewed(sessionId, newSession.Id);

            return Results.Ok(new
            {
                accessToken = newAccessToken,
                refreshToken = newRefreshToken,
                expiresIn = 900,
                sessionId = newSession.Id,
            });
        });

        // ── Logout ────────────────────────────────────────────────────────
        // Only the signed-in session can end itself; an expired token still proves which one that is
        group.MapPost("/logout", (DatabaseService db, AuthService auth, DhurtaHost.Handlers.WebSocketHandler sessions, HttpContext ctx) =>
        {
            var header = ctx.Request.Headers.Authorization.FirstOrDefault();
            if (header is null || !header.StartsWith("Bearer ")
                || auth.ValidateAccessToken(header["Bearer ".Length..], allowExpired: true) is not { } principal
                || auth.GetSessionId(principal) is not { } sessionId)
                return Results.Unauthorized();
            db.RevokeSession(sessionId);
            sessions.DisconnectSessions([sessionId]); // signing out also ends what is still open
            return Results.Ok(new { message = "Logged out." });
        });

        // ── Generate access key ───────────────────────────────────────────
        group.MapPost("/keys", (CreateKeyRequest req, DatabaseService db,
            AuthService auth, DeviceService device, AgentSettings settings, HttpContext ctx) =>
        {
            var principal = ValidateRequest(ctx, auth, db);
            if (principal is null) return Results.Unauthorized();
            if (!Accepted(principal, auth, db, settings)) return NotAccepted();

            var (plainKey, record) = auth.GenerateAccessKey(
                device.Self.Id,
                req.Label ?? "Unnamed key",
                req.ExpiresAt);
            db.InsertAccessKey(record);

            return Results.Ok(new
            {
                id = record.Id,
                key = plainKey,
                label = record.Label,
                expiresAt = record.ExpiresAt,
                message = "Save this key — it will not be shown again."
            });
        });

        // ── List access keys ──────────────────────────────────────────────
        group.MapGet("/keys", (DatabaseService db, AuthService auth,
            DeviceService device, AgentSettings settings, HttpContext ctx) =>
        {
            var principal = ValidateRequest(ctx, auth, db);
            if (principal is null) return Results.Unauthorized();
            if (!Accepted(principal, auth, db, settings)) return NotAccepted();

            var keys = db.GetActiveAccessKeys(device.Self.Id)
                .Select(k => new
                {
                    id = k.Id,
                    label = k.Label,
                    createdAt = k.CreatedAt,
                    expiresAt = k.ExpiresAt,
                    lastUsedAt = k.LastUsedAt,
                });
            return Results.Ok(keys);
        });

        // ── Revoke access key ─────────────────────────────────────────────
        group.MapDelete("/keys/{id}", (string id, DatabaseService db,
            AuthService auth, DhurtaHost.Handlers.WebSocketHandler sessions, AgentSettings settings, HttpContext ctx) =>
        {
            var principal = ValidateRequest(ctx, auth, db);
            if (principal is null) return Results.Unauthorized();
            if (!Accepted(principal, auth, db, settings)) return NotAccepted();

            db.RevokeAccessKey(id);
            sessions.DisconnectSessions(db.RevokeKeySessions(id));
            return Results.Ok(new { message = "Key revoked." });
        });
    }

    // ── Helpers ───────────────────────────────────────────────────────────

    // A stolen password alone must not be able to make or remove lasting keys
    private static bool Accepted(System.Security.Claims.ClaimsPrincipal principal, AuthService auth, DatabaseService db, AgentSettings settings) =>
        !settings.AskBeforeConnect || db.GetSessionById(auth.GetSessionId(principal)!)?.Approval == (int)ApprovalChoice.Full;

    private static IResult NotAccepted() => Results.Json(
        new { error = "First connect to the PC and have it accepted there with full control. Then manage access keys." }, statusCode: 403);

    private static IResult AuthFailure(RateLimiterService limiter, string ip, AccessLog log, HttpContext ctx)
    {
        log.Add("Sign-in failed", ClientInfo.From(ctx));
        limiter.RecordAuthFailure(ip);
        return Results.Unauthorized();
    }

    private static System.Security.Claims.ClaimsPrincipal? ValidateRequest(
        HttpContext ctx, AuthService auth, DatabaseService db)
    {
        var authHeader = ctx.Request.Headers.Authorization.FirstOrDefault();
        if (authHeader is null || !authHeader.StartsWith("Bearer ")) return null;
        var token = authHeader["Bearer ".Length..];
        var principal = auth.ValidateAccessToken(token);
        if (principal is null) return null;
        var sessionId = auth.GetSessionId(principal);
        if (sessionId is null) return null;
        var session = db.GetSessionById(sessionId);
        return session is null || session.ExpiresAt < DateTime.UtcNow ? null : principal;
    }

    private static string GetClientIp(HttpContext ctx) =>
        ctx.Request.Headers["CF-Connecting-IP"].FirstOrDefault()
        ?? ctx.Connection.RemoteIpAddress?.ToString()
        ?? "unknown";
}

// ── Request DTOs ──────────────────────────────────────────────────────────────

public record SetupRequest(string Username, string Password, string? Code = null);
public record LoginRequest(string Username, string Password, string? Code = null);
public record AccessKeyLoginRequest(string Key);
public record RefreshRequest(string? AccessToken, string RefreshToken);
public record CreateKeyRequest(string? Label, DateTime? ExpiresAt);
