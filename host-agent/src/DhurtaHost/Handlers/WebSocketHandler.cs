using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using DhurtaHost.Protocols;
using DhurtaHost.Services;
using DhurtaHost.Tray;

namespace DhurtaHost.Handlers;

public sealed class WebSocketHandler
{
    private const int AuthTimeoutSeconds = 8;
    private const int MaxMessageBytes = 65_536;
    private const int MaxFramesInFlight = 2;

    // A WebSocket allows one send at a time; frames, pongs and clipboard replies share it
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<WebSocket, SemaphoreSlim> SendLocks = new();
    // Encrypted connections: everything sent or received on the socket goes through this
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<WebSocket, SecureChannel> Channels = new();

    private readonly AuthService _auth;
    private readonly DatabaseService _db;
    private readonly RateLimiterService _limiter;
    private readonly ScreenCaptureService _capture;
    private readonly InputService _input;
    private readonly ClipboardService _clipboard;
    private readonly AgentSettings _settings;
    private readonly ILogger<WebSocketHandler> _log;

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (WebSocket Socket, string SessionId, LiveConnection Info)>
        _connected = new();
    private readonly AccessLog _accessLog;
    private readonly AudioService _audio;
    private readonly FileTransferService _files;

    private readonly SecurityService _security;
    private readonly EncryptionKey _key;
    private readonly CameraService _camera;
    private readonly MicrophoneService _microphone;
    private readonly CameraAccess _cameraAccess;
    private readonly Announcer _announcer;
    private readonly AppAccess _appAccess;
    private readonly AdminAccess _adminAccess;
    private readonly GuardService _guard;
    // Connections that have entered the admin password, and when each was last asked for it
    private readonly ConcurrentDictionary<WebSocket, bool> _admins = new();
    private readonly ConcurrentDictionary<WebSocket, long> _asked = new();
    // Connections that gave the Dhurta Host password
    private readonly System.Collections.Concurrent.ConcurrentDictionary<WebSocket, bool> _owners = new();

    /// <summary>Raised when a device is let into Dhurta Host itself, and when it asks for a restart.</summary>
    public event Action<ClientInfo>? AppUnlocked;
    public event Action? RestartRequested;
    public event Action<ClientInfo>? RebootRequested;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<WebSocket, CameraFeed> _feeds = new();
    private readonly SemaphoreSlim _asking = new(1, 1);
    private int _waiting;

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Outbox> _outboxes = new();

    // Changes the video bitrate of one connection
    private readonly System.Collections.Concurrent.ConcurrentDictionary<WebSocket, Action<int>> _videos = new();
    private WebSocket? _modeOwner;

    // The screen is captured once for everyone, so the latest choice applies to all viewers
    private const string SaverNotice = "The PC is saving power or data: smaller picture, and PC sound is off.";

    /// <summary>Starts or ends saving for everyone connected, and tells them.</summary>
    public void SetSaving(bool power, bool data)
    {
        var light = power || data;
        _camera.SavePower = power;
        _camera.SaveData = data;
        if (_settings.Light == light) return;
        _settings.Light = light;
        _audio.Paused = light;
        ApplyMode(null, null);
        var notice = ServerMessage.Error("SAVER", light ? SaverNotice : "The PC is back to its usual picture quality.");
        foreach (var box in _outboxes.Values) box.Signal(notice);
    }

    private void ApplyMode(WebSocket? chooser, string? mode)
    {
        var profile = _settings.Profile(mode);
        _modeOwner = mode is "sharp" or "smooth" or "saver" ? chooser : null;
        _capture.Restart(profile.Fps, profile.Jpeg, profile.MaxWidth);
        foreach (var change in _videos.Values) change(profile.Bitrate);
        _capture.ForceNextFrame();
    }

    public event Action<LiveConnection>? DeviceConnected;
    public event Action<LiveConnection, string>? ChatReceived;
    /// <summary>Who is watching the camera now; empty when it is off.</summary>
    public event Action<IReadOnlyList<LiveConnection>>? CameraViewersChanged;
    public event Action<LiveConnection>? RecordingStarted;
    public event Action<LiveConnection>? TypingReceived;

    public void SendTyping(string connectionId)
    {
        if (_outboxes.TryGetValue(connectionId, out var outbox)) outbox.Signal(ServerMessage.Typing());
    }

    public void SendChat(string connectionId, string text)
    {
        if (_outboxes.TryGetValue(connectionId, out var outbox)) outbox.Signal(ServerMessage.Chat(text));
    }

    /// <summary>Shows the question on the PC. With nothing to show it, untrusted devices are refused.</summary>
    public Func<ClientInfo, CancellationToken, Task<Approval>>? Approver { get; set; }

    public WebSocketHandler(
        AuthService auth, DatabaseService db, RateLimiterService limiter,
        ScreenCaptureService capture, InputService input,
        ClipboardService clipboard, AgentSettings settings, AccessLog accessLog, AudioService audio,
        CameraService camera, MicrophoneService microphone, CameraAccess cameraAccess, Announcer announcer, AppAccess appAccess, AdminAccess adminAccess, GuardService guard,
        FileTransferService files, SecurityService security, EncryptionKey key, ILogger<WebSocketHandler> log)
    {
        capture.AreaChanged += TellScreenSize;
        _key = key;
        _security = security;
        _auth = auth;
        _db = db;
        _limiter = limiter;
        _capture = capture;
        _input = input;
        _clipboard = clipboard;
        _settings = settings;
        _accessLog = accessLog;
        _audio = audio;
        _camera = camera;
        _microphone = microphone;
        _cameraAccess = cameraAccess;
        _announcer = announcer;
        _appAccess = appAccess;
        appAccess.Changed += LockApp;
        _adminAccess = adminAccess;
        _guard = guard;
        adminAccess.Changed += LockAdmin;
        cameraAccess.Changed += StopCamera;
        _files = files;
        _log = log;
    }

    public IReadOnlyList<LiveConnection> Connections =>
        _connected.Values.Select(c => c.Info).OrderBy(c => c.Since).ToList();

    public void DisconnectAll()
    {
        foreach (var c in _connected.Values) c.Socket.Abort();
    }

    // Revoking the session stops the browser from reconnecting by itself
    public void Disconnect(string connectionId)
    {
        if (!_connected.TryGetValue(connectionId, out var c)) return;
        _db.RevokeSession(c.SessionId);
        c.Socket.Abort();
    }

    /// <summary>A live connection follows its sign-in when that is renewed, so it can still be ended.</summary>
    public void SessionRenewed(string before, string after)
    {
        foreach (var (id, c) in _connected)
            if (c.SessionId == before) _connected.TryUpdate(id, (c.Socket, after, c.Info), c);
    }

    private void TellScreenSize()
    {
        var shown = ServerMessage.ScreenInfo(_capture.ScreenWidth, _capture.ScreenHeight,
            ScreenCaptureService.ScreenCount, _capture.SelectedScreen);
        foreach (var viewer in _outboxes.Values) viewer.Signal(shown);
    }

    public void DisconnectSessions(ICollection<string> sessionIds)
    {
        foreach (var c in _connected.Values.Where(c => sessionIds.Contains(c.SessionId))) c.Socket.Abort();
    }

    // Trusted devices and sign-ins already accepted pass straight through; others wait for the PC
    private async Task<(ApprovalChoice Choice, string? NewTrust)> ApproveAsync(
        WebSocket ws, Models.Session signIn, string? trust, ClientInfo client, CancellationToken ct)
    {
        if (_security.Find(trust) is { } known)
        {
            var allowed = known.ViewOnly ? ApprovalChoice.ViewOnly : ApprovalChoice.Full;
            _db.SetApproval(signIn.Id, (int)allowed); // a trusted device counts as accepted
            return (allowed, null);
        }
        if (!_settings.AskBeforeConnect) return (ApprovalChoice.Full, null);
        if (signIn.Approval != 0) return ((ApprovalChoice)signIn.Approval, null);
        if (Approver is null) return (ApprovalChoice.Reject, null);

        await SendTextAsync(ws, ServerMessage.Waiting(), ct);
        if (Interlocked.Increment(ref _waiting) > 3)
        {
            Interlocked.Decrement(ref _waiting);
            return (ApprovalChoice.Reject, null);
        }
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(60));
        var held = false;
        try
        {
            await _asking.WaitAsync(limit.Token);
            held = true;
            var answer = await Approver(client, limit.Token);
            if (answer.Choice == ApprovalChoice.Reject) return (ApprovalChoice.Reject, null);
            _db.SetApproval(signIn.Id, (int)answer.Choice);
            return (answer.Choice, answer.Trust
                ? _security.Trust(client.Device, answer.Choice == ApprovalChoice.ViewOnly) : null);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return (ApprovalChoice.Reject, null);
        }
        finally
        {
            if (held) _asking.Release();
            Interlocked.Decrement(ref _waiting);
        }
    }

    public async Task HandleAsync(WebSocket ws, ClientInfo client, CancellationToken ct)
    {
        string? sessionId = null;
        var connectionId = Guid.NewGuid().ToString("N");
        string? fileKey = null;
        Action<byte[]>? listener = null;
        Action<System.Drawing.Bitmap>? onPicture = null;
        H264Encoder? encoder = null;

        try
        {
            // ── Step 1: wait for auth within timeout ──────────────────────
            using var authCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            authCts.CancelAfter(TimeSpan.FromSeconds(AuthTimeoutSeconds));

            var firstMsg = await ReceiveTextAsync(ws, authCts.Token);
            if (firstMsg is null)
            {
                await ws.CloseAsync(WebSocketCloseStatus.PolicyViolation, "No auth message", ct);
                return;
            }

            var msg = ParseMessage(firstMsg);
            SecureChannel? channel = null;
            if (msg?.Type == ClientMessageType.Hello)
            {
                if (Nonce(msg.Nonce) is not { } theirs) return;
                var mine = System.Security.Cryptography.RandomNumberGenerator.GetBytes(16);
                await SendTextAsync(ws, ServerMessage.Hello(Convert.ToBase64String(mine)), ct);
                channel = new SecureChannel(_key.Value, theirs, mine);
                Channels.Add(ws, channel);
                if (await ReceiveTextAsync(ws, authCts.Token) is not { } sealedAuth)
                {
                    // Not readable with our key. Say so in the clear, as the other side cannot read anything else
                    Channels.Remove(ws);
                    await SendTextAsync(ws, ServerMessage.AuthFail("This device has an old encryption key. Scan the QR code on your PC again."), ct);
                    await ws.CloseAsync(WebSocketCloseStatus.PolicyViolation, "Wrong key", ct);
                    return;
                }
                msg = ParseMessage(sealedAuth);
            }
            else if (_settings.RequireEncryption)
            {
                await SendTextAsync(ws, ServerMessage.AuthFail("This PC only accepts encrypted connections. Scan the QR code on the PC, or open the full link from its Copy button."), ct);
                await ws.CloseAsync(WebSocketCloseStatus.PolicyViolation, "Encryption required", ct);
                return;
            }
            if (msg is null || msg.Type != ClientMessageType.Auth || string.IsNullOrEmpty(msg.Token))
            {
                await SendTextAsync(ws, ServerMessage.AuthFail("Expected auth message"), ct);
                await ws.CloseAsync(WebSocketCloseStatus.PolicyViolation, "Auth required", ct);
                return;
            }

            // ── Step 2: validate JWT ──────────────────────────────────────
            var principal = _auth.ValidateAccessToken(msg.Token);
            if (principal is null)
            {
                await SendTextAsync(ws, ServerMessage.AuthFail("Invalid or expired token"), ct);
                await ws.CloseAsync(WebSocketCloseStatus.PolicyViolation, "Auth failed", ct);
                return;
            }

            sessionId = _auth.GetSessionId(principal);
            var userId = _auth.GetUserId(principal);

            if (sessionId is null || userId is null)
            {
                await SendTextAsync(ws, ServerMessage.AuthFail("Malformed token"), ct);
                await ws.CloseAsync(WebSocketCloseStatus.PolicyViolation, "Auth failed", ct);
                return;
            }

            var dbSession = _db.GetSessionById(sessionId);
            if (dbSession is null || dbSession.ExpiresAt < DateTime.UtcNow)
            {
                await SendTextAsync(ws, ServerMessage.AuthFail("Session expired"), ct);
                await ws.CloseAsync(WebSocketCloseStatus.PolicyViolation, "Session invalid", ct);
                return;
            }

            // Record who this is before anyone is asked about it
            client = client.With(msg.Device);
            if (dbSession.Method is { } method) client = client.Note($"Signed in with: {method}");
            if (msg.Device?.GetValueOrDefault("browserId") is { Length: > 0 } browserId)
                client = client.Note(_accessLog.Remember(browserId) ? "First time this browser is seen" : "Browser seen before");

            // ── Step 3: the person at the PC may have to accept ───────────
            var (choice, newTrust) = await ApproveAsync(ws, dbSession, msg.Trust, client, ct);
            // It may have been signed out while the question was open
            if (choice == ApprovalChoice.Reject || _db.GetSessionById(sessionId) is null)
            {
                _db.RevokeSession(sessionId);
                _accessLog.Add("Refused", client);
                await SendTextAsync(ws, ServerMessage.AuthFail("The PC did not accept the connection."), ct);
                await ws.CloseAsync(WebSocketCloseStatus.PolicyViolation, "Not accepted", ct);
                return;
            }
            var viewOnly = choice == ApprovalChoice.ViewOnly;
            var video = msg.Video && msg.Binary && _settings.SendVideo && H264Encoder.Available;

            // ── auth OK — send screen info ────────────────────────────────
            int w = _capture.ScreenWidth > 0 ? _capture.ScreenWidth : 1920;
            int h = _capture.ScreenHeight > 0 ? _capture.ScreenHeight : 1080;

            await SendTextAsync(ws, ServerMessage.AuthOk(sessionId, w, h,
                fileKey = viewOnly ? null : _files.Grant(client, channel?.FileKey), viewOnly, newTrust,
                camera: !viewOnly && channel is not null && _cameraAccess.IsOn,
                find: channel is not null ? _announcer.PublicKey : null,
                app: !viewOnly && channel is not null && _appAccess.IsOn && _settings.AllowInput,
                admin: !viewOnly && channel is not null && _adminAccess.IsOn && _settings.SecureControl && _settings.AllowInput), ct);
            await SendTextAsync(ws, ServerMessage.ScreenInfo(w, h, ScreenCaptureService.ScreenCount, _capture.SelectedScreen), ct);
            if (_settings.Light) await SendTextAsync(ws, ServerMessage.Error("SAVER", SaverNotice), ct);

            var info = new LiveConnection(connectionId, client.Device, client.Ip, DateTime.Now, client.Details);
            _connected[connectionId] = (ws, sessionId, info);
            _accessLog.Add("Connected", client);
            DeviceConnected?.Invoke(info);
            _capture.ForceNextFrame();
            _log.LogInformation("WebSocket session authenticated: {SessionId}", sessionId);

            // ── Step 4: frame routing ─────────────────────────────────────
            var outbox = new Outbox(msg.Binary ? MaxFramesInFlight : int.MaxValue);
            _outboxes[connectionId] = outbox;
            listener = packet => { if (_settings.AllowAudio) outbox.Audio(packet); };
            _feeds[ws] = new CameraFeed(outbox.Camera, outbox.Microphone, connectionId, outbox);


            // Only the newest unsent picture is kept, so a slow link shows fewer pictures instead of old ones
            void OnFrame(byte[] jpeg) => outbox.Frame(jpeg);
            if (video)
            {
                // Encoded only when the viewer is ready for it: a video picture cannot be thrown away later
                encoder = new H264Encoder(_settings.VideoBitrate);
                onPicture = picture =>
                {
                    if (!outbox.Ready) return;
                    try
                    {
                        if (encoder.Encode(picture) is { } packet) outbox.Video(packet);
                    }
                    catch (Exception ex)
                    {
                        _videos.TryRemove(ws, out _);
                        _log.LogWarning(ex, "Video encoding failed; sending pictures instead");
                        _capture.RawFrame -= onPicture;
                        _capture.FrameReady += OnFrame;
                        _capture.ForceNextFrame();
                    }
                };
                _capture.RawFrame += onPicture;
                _videos[ws] = bitrate =>
                {
                    var old = encoder;
                    encoder = new H264Encoder(bitrate);
                    old.Dispose();
                };
            }
            else _capture.FrameReady += OnFrame;

            // ── Step 5: run send + receive loops concurrently ─────────────
            using var loopCts = CancellationTokenSource.CreateLinkedTokenSource(ct);

            var sendLoop = SendLoopAsync(ws, outbox, msg.Binary, loopCts.Token);
            var recvLoop = ReceiveLoopAsync(ws, sessionId, outbox, listener, viewOnly, loopCts.Token);

            await Task.WhenAny(sendLoop, recvLoop);
            loopCts.Cancel();

            _capture.FrameReady -= OnFrame;
            _capture.RawFrame -= onPicture;

            await Task.WhenAll(
                sendLoop.ContinueWith(_ => { }, TaskContinuationOptions.None),
                recvLoop.ContinueWith(_ => { }, TaskContinuationOptions.None));
        }
        catch (OperationCanceledException) { }
        catch (WebSocketException ex) when (ex.WebSocketErrorCode == WebSocketError.ConnectionClosedPrematurely) { }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "WebSocket error for session {SessionId}", sessionId);
        }
        finally
        {
            if (onPicture is not null) _capture.RawFrame -= onPicture;
            encoder?.Dispose();
            ReleaseHeld(ws);
            _outboxes.TryRemove(connectionId, out _);
            _owners.TryRemove(ws, out _);
            _admins.TryRemove(ws, out _);
            _asked.TryRemove(ws, out _);
            _videos.TryRemove(ws, out _);
            // A mode belongs to the viewer who chose it
            if (_modeOwner == ws) ApplyMode(null, null);
            if (listener is not null) _audio.Unsubscribe(listener);
            if (_feeds.TryRemove(ws, out var feed)) EndFeed(feed);
            if (fileKey is not null) _files.Revoke(fileKey);
            if (_connected.TryRemove(connectionId, out var gone))
            {
                var lasted = DateTime.Now - gone.Info.Since;
                _accessLog.Add("Disconnected", client.Note($"Connected for {(int)lasted.TotalMinutes} min {lasted.Seconds} s"));
            }
            if (ws.State != WebSocketState.Closed && ws.State != WebSocketState.Aborted)
            {
                try { await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "Closed", CancellationToken.None); }
                catch { }
            }
            _log.LogInformation("WebSocket session closed: {SessionId}", sessionId ?? "unauthenticated");
        }
    }

    // ── Camera and microphone ────────────────────────────────────────────────────

    private sealed class CameraFeed(Action<byte[]> picture, Action<byte[]> sound, string connectionId, Outbox outbox)
    {
        public readonly Action<byte[]> Picture = picture, Sound = sound;
        public readonly string ConnectionId = connectionId;
        public readonly Outbox Outbox = outbox;
        public bool Unlocked, Watching; // unlocked once the password was right, for this connection only
    }

    private async Task HandleCameraAsync(WebSocket ws, ClientMessage msg, bool viewOnly, CancellationToken ct)
    {
        if (!_feeds.TryGetValue(ws, out var feed)) return;
        // Stopping locks it again
        if (!msg.Down) { feed.Unlocked = false; EndFeed(feed); await SendTextAsync(ws, ServerMessage.Camera(false), ct); return; }

        // Only over an encrypted link, so the password and pictures are never readable on the way
        var refusal = viewOnly ? "A view-only connection cannot use the camera."
            : !Channels.TryGetValue(ws, out _) ? "The camera needs an encrypted connection. Open the link from the QR code."
            : !_cameraAccess.IsOn ? "Camera sharing is off on the PC."
            // Switching cameras sends no password; one that is sent is always checked
            : feed.Unlocked && msg.Text is null ? null : _cameraAccess.Check(msg.Text);
        if (refusal is not null)
        {
            if (refusal.StartsWith("Wrong")) _accessLog.Add("Wrong camera password", Who(feed));
            await SendTextAsync(ws, ServerMessage.Error("CAMERA", refusal), ct);
            return;
        }
        feed.Unlocked = true;

        var cameras = CameraService.Cameras();
        var index = cameras.Count == 0 ? 0 : (int)Math.Clamp(msg.X, 0, cameras.Count - 1);
        var problem = cameras.Count == 0 ? "This PC has no camera." : _camera.Watch(feed.Picture, index, msg.Quality);
        if (problem is not null)
        {
            await SendTextAsync(ws, ServerMessage.Error("CAMERA", problem), ct);
            return;
        }
        feed.Outbox.PaceCamera(msg.Paced);
        _microphone.Unsubscribe(feed.Sound); // switching cameras must not add the sound twice
        _microphone.Subscribe(feed.Sound);   // a PC without a microphone still shows the picture
        var started = !feed.Watching;
        feed.Watching = true;
        if (started) _accessLog.Add("Camera and microphone watched", Who(feed));
        CameraViewersChanged?.Invoke(Watchers());
        await SendTextAsync(ws, ServerMessage.Camera(true, cameras, index), ct);
    }

    // Behind the camera password: only a connection that has just given it may look or change
    private async Task HandleGuardAsync(WebSocket ws, ClientMessage msg, CancellationToken ct)
    {
        if (!_feeds.TryGetValue(ws, out var feed) || !feed.Unlocked || !Channels.TryGetValue(ws, out _))
        {
            await SendTextAsync(ws, ServerMessage.Error("GUARD", "Turn the camera on with its password first."), ct);
            return;
        }
        if (msg.Button == "photo")
        {
            if (_guard.Saved(msg.Text ?? "") is { } picture)
                await SendTextAsync(ws, ServerMessage.GuardPhoto(msg.Text!, Convert.ToBase64String(picture)), ct);
            return;
        }
        if (msg.Button == "set")
        {
            GuardSettings? wanted = null;
            try { wanted = System.Text.Json.JsonSerializer.Deserialize<GuardSettings>(msg.Text ?? "", new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)); }
            catch (System.Text.Json.JsonException) { }
            if (wanted is null) return;
            var was = _guard.On;
            // The size limit is chosen at the PC only
            wanted = wanted with { Megabytes = _guard.Settings.Megabytes };
            await Task.Run(() => _guard.Apply(wanted, TimeSpan.FromSeconds(5)), ct);
            if (was != _guard.On) _accessLog.Add(_guard.On ? "Guard mode turned on from a connected device" : "Guard mode turned off from a connected device", Who(feed));
        }
        await SendTextAsync(ws, ServerMessage.Guard(_guard.Settings, CameraService.Cameras(), _guard.Events(), _guard.Problem, _announcer.TelegramOn), ct);
    }

    private ClientInfo Who(CameraFeed feed)
    {
        var info = _connected.TryGetValue(feed.ConnectionId, out var c) ? c.Info : null;
        return new ClientInfo(info?.Ip ?? "", info?.Device ?? "A device");
    }

    private IReadOnlyList<LiveConnection> Watchers() => _feeds.Values.Where(f => f.Watching)
        .Select(f => _connected.TryGetValue(f.ConnectionId, out var c) ? c.Info : null).OfType<LiveConnection>().ToList();

    private void EndFeed(CameraFeed feed)
    {
        _camera.Unwatch(feed.Picture);
        _microphone.Unsubscribe(feed.Sound);
        if (!feed.Watching) return;
        feed.Watching = false;
        _accessLog.Add("Camera and microphone stopped", Who(feed));
        CameraViewersChanged?.Invoke(Watchers());
    }

    /// <summary>Stopped from the PC: everyone needs the password again.</summary>
    public void StopCamera()
    {
        foreach (var feed in _feeds.Values)
        {
            var was = feed.Watching;
            feed.Unlocked = false;
            EndFeed(feed);
            if (was) feed.Outbox.Signal(ServerMessage.Camera(false));
        }
    }

    // ── Combined send loop: drains signaling first, then frames ──────────────────

    private sealed class Outbox(int credits)
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<string> _signals = new();
        private readonly SemaphoreSlim _wake = new(0);
        private byte[]? _frame;
        private readonly System.Collections.Concurrent.ConcurrentQueue<byte[]> _audio = new();
        private int _credits = credits;

        public void Signal(string message) { _signals.Enqueue(message); _wake.Release(); }
        public void Frame(byte[] jpeg) { Interlocked.Exchange(ref _frame, jpeg); _wake.Release(); }
        private readonly System.Collections.Concurrent.ConcurrentQueue<byte[]> _video = new();
        public bool Ready => Volatile.Read(ref _credits) > 0;
        public void Video(byte[] packet) { Interlocked.Decrement(ref _credits); _video.Enqueue(packet); _wake.Release(); }
        public bool TryTakeVideo(out byte[] packet) => _video.TryDequeue(out packet!);
        public void Audio(byte[] packet)
        {
            _audio.Enqueue(packet);
            while (_audio.Count > 12) _audio.TryDequeue(out _); // drop old sound on a slow link
            _wake.Release();
        }
        public bool TryTakeAudio(out byte[] packet) => _audio.TryDequeue(out packet!);
        public void Ack() { Interlocked.Increment(ref _credits); _wake.Release(); }

        // Camera: only the newest picture waits. Microphone: a short queue, like the PC's sound
        private byte[]? _camera;
        private readonly System.Collections.Concurrent.ConcurrentQueue<byte[]> _spoken = new();
        public void Camera(byte[] packet) { Interlocked.Exchange(ref _camera, packet); _wake.Release(); }
        // A viewer that acknowledges pictures has at most two on the way, so they cannot pile up and run late
        private const int CameraInFlight = 2;
        private int _cameraRoom = int.MaxValue;
        public void PaceCamera(bool paced) { Volatile.Write(ref _cameraRoom, paced ? CameraInFlight : int.MaxValue); _wake.Release(); }
        public void CameraAck()
        {
            if (Volatile.Read(ref _cameraRoom) < CameraInFlight) Interlocked.Increment(ref _cameraRoom);
            _wake.Release();
        }
        public byte[]? TakeCamera()
        {
            if (Volatile.Read(ref _cameraRoom) <= 0) return null;
            var picture = Interlocked.Exchange(ref _camera, null);
            if (picture is not null && Volatile.Read(ref _cameraRoom) <= CameraInFlight) Interlocked.Decrement(ref _cameraRoom);
            return picture;
        }
        public void Microphone(byte[] packet)
        {
            _spoken.Enqueue(packet);
            while (_spoken.Count > 12) _spoken.TryDequeue(out _);
            _wake.Release();
        }
        public bool TryTakeSpoken(out byte[] packet) => _spoken.TryDequeue(out packet!);

        public Task WaitAsync(CancellationToken ct) => _wake.WaitAsync(ct);
        public bool TryTakeSignal(out string message) => _signals.TryDequeue(out message!);

        public byte[]? TakeFrame()
        {
            if (Volatile.Read(ref _credits) <= 0) return null;
            var frame = Interlocked.Exchange(ref _frame, null);
            if (frame is not null) Interlocked.Decrement(ref _credits);
            return frame;
        }
    }

    private static async Task SendLoopAsync(WebSocket ws, Outbox outbox, bool binary, CancellationToken ct)
    {
        try
        {
            while (ws.State == WebSocketState.Open)
            {
                await outbox.WaitAsync(ct);

                while (outbox.TryTakeSignal(out var signal))
                    await SendTextAsync(ws, signal, ct);

                while (outbox.TryTakeAudio(out var sound))
                    await SendAsync(ws, sound, WebSocketMessageType.Binary, ct);

                while (outbox.TryTakeSpoken(out var spoken))
                    await SendAsync(ws, spoken, WebSocketMessageType.Binary, ct);

                if (outbox.TakeCamera() is { } seen)
                    await SendAsync(ws, seen, WebSocketMessageType.Binary, ct);

                while (outbox.TryTakeVideo(out var moving))
                    await SendAsync(ws, moving, WebSocketMessageType.Binary, ct);

                var jpeg = outbox.TakeFrame();
                if (jpeg is null) continue;

                if (binary) await SendAsync(ws, jpeg, WebSocketMessageType.Binary, ct);
                else await SendTextAsync(ws, ServerMessage.Frame(Convert.ToBase64String(jpeg)), ct);
            }
        }
        catch (OperationCanceledException) { }
        catch (WebSocketException) { }
        catch (ObjectDisposedException) { }
    }

    // ── Receive loop ──────────────────────────────────────────────────────────────

    private async Task ReceiveLoopAsync(
        WebSocket ws, string sessionId, Outbox outbox,
        Action<byte[]> listener, bool viewOnly, CancellationToken ct)
    {
        try
        {
            while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                var text = await ReceiveTextAsync(ws, ct);
                if (text is null) break;

                var clientMsg = ParseMessage(text);
                if (clientMsg is null) continue;

                if (clientMsg.Type == ClientMessageType.FrameAck) outbox.Ack();
                else if (clientMsg.Type == ClientMessageType.CameraAck) outbox.CameraAck();
                else if (clientMsg.Type == ClientMessageType.Audio)
                {
                    // Down = start listening. Removing first avoids subscribing twice
                    _audio.Unsubscribe(listener);
                    if (clientMsg.Down && _settings.Light)
                        await SendTextAsync(ws, ServerMessage.Error("AUDIO_OFF", "PC sound is off while the PC saves power or data."), ct);
                    else if (clientMsg.Down && !(_settings.AllowAudio && _audio.Subscribe(listener)))
                        await SendTextAsync(ws, ServerMessage.Error("AUDIO_OFF", _settings.AllowAudio
                            ? "The PC has no sound device to capture."
                            : "Turn on 'Share PC sound' in Dhurta Host on your PC."), ct);
                }
                else if (clientMsg.Type is ClientMessageType.Chat or ClientMessageType.Recording or ClientMessageType.Typing)
                {
                    if (_connected.Values.FirstOrDefault(c => c.Socket == ws).Info is not { } who) continue;
                    if (clientMsg.Type == ClientMessageType.Recording) RecordingStarted?.Invoke(who);
                    else if (clientMsg.Type == ClientMessageType.Typing) TypingReceived?.Invoke(who);
                    else if (clientMsg.Text?.Trim() is { Length: > 0 and <= 2000 } words) ChatReceived?.Invoke(who, words);
                }
                else if (clientMsg.Type == ClientMessageType.Mode) { if (!viewOnly) ApplyMode(ws, clientMsg.Text); }
                else if (clientMsg.Type == ClientMessageType.Camera) await HandleCameraAsync(ws, clientMsg, viewOnly, ct);
                else if (clientMsg.Type == ClientMessageType.App) await HandleAppAsync(ws, clientMsg, viewOnly, ct);
                else if (clientMsg.Type == ClientMessageType.SelectScreen)
                {
                    if (viewOnly) continue;
                    _capture.SelectScreen((int)clientMsg.X);
                    TellScreenSize();
                }
                else await RouteMessageAsync(ws, clientMsg, viewOnly, ct);
            }
        }
        catch (OperationCanceledException) { }
        catch (WebSocketException) { }
    }

    // ── Message routing ───────────────────────────────────────────────────────────

    private async Task RouteMessageAsync(
        WebSocket ws, ClientMessage msg, bool viewOnly, CancellationToken ct)
    {
        // Chosen on the PC for this connection: watch only
        if (viewOnly && msg.Type is ClientMessageType.MouseMove or ClientMessageType.MouseButton
                or ClientMessageType.MouseScroll or ClientMessageType.KeyDown or ClientMessageType.KeyUp
                or ClientMessageType.TextInput or ClientMessageType.ClipboardGet or ClientMessageType.ClipboardSet)
            return;

        // Preferences set in the desktop window
        if (!_settings.AllowInput && msg.Type is ClientMessageType.MouseMove or ClientMessageType.MouseButton
                or ClientMessageType.MouseScroll or ClientMessageType.KeyDown or ClientMessageType.KeyUp
                or ClientMessageType.TextInput)
            return;
        if (!_settings.AllowClipboard && msg.Type is ClientMessageType.ClipboardGet or ClientMessageType.ClipboardSet)
            return;

        switch (msg.Type)
        {
            case ClientMessageType.Ping:
                await SendTextAsync(ws, ServerMessage.Pong(), ct);
                break;

            case ClientMessageType.Disconnect:
                await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "Client disconnect", ct);
                break;

            // ── Input events ───────────────────────────────────────────────
            case ClientMessageType.MouseMove:
                As(ws, () => _input.MouseMove(msg.X, msg.Y));
                break;

            case ClientMessageType.MouseButton:
                Hold(ws, "mouse:" + (msg.Button ?? "left"), msg.Down);
                if (As(ws, () => _input.MouseButton(msg.Button ?? "left", msg.Down)) && msg.Down) await AskForAdmin(ws, ct);
                break;

            case ClientMessageType.MouseScroll:
                As(ws, () => _input.MouseScroll(msg.DeltaX, msg.DeltaY));
                break;

            case ClientMessageType.KeyDown:
                Hold(ws, "key:" + (msg.Code ?? msg.Key), true);
                if (As(ws, () => _input.KeyEvent(msg.Key, msg.Code, down: true))) await AskForAdmin(ws, ct);
                break;

            case ClientMessageType.KeyUp:
                Hold(ws, "key:" + (msg.Code ?? msg.Key), false);
                As(ws, () => _input.KeyEvent(msg.Key, msg.Code, down: false));
                break;

            case ClientMessageType.TextInput:
                if (!string.IsNullOrEmpty(msg.Text) && As(ws, () => _input.TypeText(msg.Text))) await AskForAdmin(ws, ct);
                break;

            // Clipboard can be locked by another app; that must not end the session
            case ClientMessageType.ClipboardGet:
            {
                if (_settings.AllowFiles && _settings.AllowInput)
                {
                    IReadOnlyList<string> copied = [];
                    try { copied = (await _clipboard.GetFilesAsync()).Where(File.Exists).ToList(); }
                    catch (Exception ex) { _log.LogWarning(ex, "Clipboard read failed"); }
                    if (copied.Count > 0)
                    {
                        _files.Share(copied);
                        await SendTextAsync(ws, ServerMessage.Error("FILES_COPIED", $"{copied.Count} file(s) ready to download."), ct);
                        break;
                    }
                }
                string? text = null;
                try { text = await _clipboard.GetTextAsync(); }
                catch (Exception ex) { _log.LogWarning(ex, "Clipboard read failed"); }
                if (text is not null)
                    await SendTextAsync(ws, ServerMessage.ClipboardText(text), ct);
                break;
            }

            case ClientMessageType.ClipboardSet:
                if (!string.IsNullOrEmpty(msg.Text))
                {
                    try { await _clipboard.SetTextAsync(msg.Text); }
                    catch (Exception ex) { _log.LogWarning(ex, "Clipboard write failed"); }
                }
                break;

            // Locking only protects the PC, so any signed-in device may, view-only ones included
            case ClientMessageType.Lock:
                var locked = PcLock.Run();
                if (locked && _connected.Values.FirstOrDefault(c => c.Socket == ws).Info is { } locker)
                    _accessLog.Add("PC locked from a connected device", new ClientInfo(locker.Ip, locker.Device));
                await SendTextAsync(ws, ServerMessage.Error("LOCK", locked ? "The PC is locked." : "The PC could not be locked."), ct);
                break;

            case ClientMessageType.Guard:
                await HandleGuardAsync(ws, msg, ct);
                break;

            case ClientMessageType.Admin:
                await HandleAdminAsync(ws, msg, viewOnly, ct);
                break;

            default:
                await SendTextAsync(ws, ServerMessage.Error("UNKNOWN_MESSAGE", $"Unknown: {msg.Type}"), ct);
                break;
        }
    }

    // ── Dhurta Host itself ───────────────────────────────────────────────────────

    // What each connection is holding down, so a dropped connection does not leave Ctrl or a button stuck
    private readonly ConcurrentDictionary<WebSocket, HashSet<string>> _held = new();

    private void Hold(WebSocket ws, string what, bool down)
    {
        var held = _held.GetOrAdd(ws, _ => []);
        lock (held)
        {
            if (down) held.Add(what);
            else held.Remove(what);
        }
    }

    private void ReleaseHeld(WebSocket ws)
    {
        if (!_held.TryRemove(ws, out var held)) return;
        lock (held)
            foreach (var what in held)
            {
                var name = what[(what.IndexOf(':') + 1)..];
                if (what.StartsWith("mouse:")) _input.MouseButton(name, down: false);
                else _input.KeyEvent(name, name, down: false);
            }
    }

    /// <returns>True when part of it was held back for want of the admin password.</returns>
    private bool As(WebSocket ws, Action input)
    {
        InputService.OwnerInput = _owners.ContainsKey(ws);
        InputService.NoHelper = _adminAccess.IsOn && !_admins.ContainsKey(ws);
        InputService.Refused = false;
        try
        {
            input();
            return InputService.Refused;
        }
        finally { InputService.OwnerInput = InputService.NoHelper = false; }
    }

    // Once every few seconds, not for every key
    private async Task AskForAdmin(WebSocket ws, CancellationToken ct)
    {
        var now = Environment.TickCount64;
        if (_asked.TryGetValue(ws, out var last) && now - last < 5000) return;
        _asked[ws] = now;
        await SendTextAsync(ws, ServerMessage.Admin(false, needed: true), ct);
    }

    private async Task HandleAdminAsync(WebSocket ws, ClientMessage msg, bool viewOnly, CancellationToken ct)
    {
        if (msg.Button == "lock") { _admins.TryRemove(ws, out _); await SendTextAsync(ws, ServerMessage.Admin(false), ct); return; }
        if (_connected.Values.FirstOrDefault(c => c.Socket == ws).Info is not { } connection) return;
        var who = new ClientInfo(connection.Ip, connection.Device);

        var refusal = viewOnly || !_settings.AllowInput ? "This connection can only watch."
            : !Channels.TryGetValue(ws, out _) ? "This needs an encrypted connection. Open the PC's copied link or scan its code."
            : _adminAccess.Check(msg.Text);
        if (refusal is not null)
        {
            if (refusal.StartsWith("Wrong")) _accessLog.Add("Wrong admin password", who);
            await SendTextAsync(ws, ServerMessage.Error("ADMIN", refusal), ct);
            return;
        }
        _admins[ws] = true;
        _accessLog.Add("Admin windows unlocked from a connected device", who);
        await SendTextAsync(ws, ServerMessage.Admin(true), ct);
    }

    private void LockAdmin()
    {
        _admins.Clear();
        foreach (var box in _outboxes.Values) box.Signal(ServerMessage.Admin(false));
    }

    private async Task HandleAppAsync(WebSocket ws, ClientMessage msg, bool viewOnly, CancellationToken ct)
    {
        if (msg.Button == "lock") { _owners.TryRemove(ws, out _); await SendTextAsync(ws, ServerMessage.App(false), ct); return; }
        if (_connected.Values.FirstOrDefault(c => c.Socket == ws).Info is not { } connection) return;
        var who = new ClientInfo(connection.Ip, connection.Device);

        var refusal = viewOnly || !_settings.AllowInput ? "This connection can only watch."
            : !Channels.TryGetValue(ws, out _) ? "This needs an encrypted connection. Open the PC's copied link or scan its code."
            : msg.Button == "reboot" && !_settings.RemoteRestart ? "Restarting the PC is turned off on it."
            : msg.Button is "restart" or "reboot" ? (_owners.ContainsKey(ws) ? null : "Enter the Dhurta Host password first.")
            : _appAccess.Check(msg.Text);
        if (refusal is not null)
        {
            if (refusal.StartsWith("Wrong")) _accessLog.Add("Wrong Dhurta Host password", who);
            await SendTextAsync(ws, ServerMessage.Error("APP", refusal), ct);
            return;
        }
        if (msg.Button == "restart")
        {
            _accessLog.Add("Restart asked from a connected device", who);
            RestartRequested?.Invoke();
            return;
        }
        if (msg.Button == "reboot")
        {
            _accessLog.Add("PC restart asked from a connected device", who);
            RebootRequested?.Invoke(who);
            return;
        }
        _owners[ws] = true;
        _accessLog.Add("Dhurta Host unlocked from a connected device", who);
        AppUnlocked?.Invoke(who);
        await SendTextAsync(ws, ServerMessage.App(true, _settings.RemoteRestart), ct);
    }

    private void LockApp()
    {
        foreach (var ws in _owners.Keys)
            _owners.TryRemove(ws, out _);
        foreach (var box in _outboxes.Values) box.Signal(ServerMessage.App(false));
    }

    // ── I/O helpers ───────────────────────────────────────────────────────────────

    private static async Task<string?> ReceiveTextAsync(WebSocket ws, CancellationToken ct)
    {
        var buffer = new byte[MaxMessageBytes];
        var ms = new MemoryStream();
        var encrypted = Channels.TryGetValue(ws, out var channel);

        while (true)
        {
            var result = await ws.ReceiveAsync(buffer, ct);
            if (result.MessageType == WebSocketMessageType.Close) return null;
            // Once encrypted, anything sent in the clear ends the connection
            if (result.MessageType != (encrypted ? WebSocketMessageType.Binary : WebSocketMessageType.Text)) return null;

            ms.Write(buffer, 0, result.Count);
            if (ms.Length > MaxMessageBytes) return null;
            if (result.EndOfMessage)
                return encrypted ? channel!.Open(ms.ToArray()) : Encoding.UTF8.GetString(ms.ToArray());
        }
    }

    private static Task SendTextAsync(WebSocket ws, string text, CancellationToken ct) =>
        SendAsync(ws, Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, ct);

    private static async Task SendAsync(WebSocket ws, byte[] bytes, WebSocketMessageType type, CancellationToken ct)
    {
        var gate = SendLocks.GetValue(ws, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            if (ws.State != WebSocketState.Open) return;
            // Sealed while holding the gate, so the counter matches the order on the wire
            if (Channels.TryGetValue(ws, out var channel))
                (bytes, type) = (channel.Seal(type == WebSocketMessageType.Binary, bytes), WebSocketMessageType.Binary);
            await ws.SendAsync(bytes, type, true, ct);
        }
        finally { gate.Release(); }
    }

    private static byte[]? Nonce(string? text)
    {
        var bytes = new byte[16];
        return text is not null && Convert.TryFromBase64String(text, bytes, out var n) && n == 16 ? bytes : null;
    }

    private static ClientMessage? ParseMessage(string text)
    {
        try
        {
            return JsonSerializer.Deserialize<ClientMessage>(text,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        }
        catch { return null; }
    }
}
