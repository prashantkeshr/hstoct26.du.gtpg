using DhurtaHost.Handlers;
using DhurtaHost.Secure;
using DhurtaHost.Services;

namespace DhurtaHost.Tray;

public sealed class TrayApplicationContext : ApplicationContext
{
    private readonly NotifyIcon _tray;
    private readonly TunnelService _tunnel;
    private readonly AgentSettings _settings;
    private readonly DatabaseService _db;
    private readonly DeviceService _device;
    private readonly ScreenCaptureService _capture;
    private readonly WebSocketHandler _sessions;
    private readonly AccessLog _accessLog;
    private readonly FileTransferService _files;
    private readonly SecurityService _security;
    private readonly AuthService _auth;
    private readonly UpdateService _updates;
    private readonly ScreenRecorder _recorder;
    private readonly EncryptionKey _key;
    private readonly SecureDesktop _secureDesktop;
    private readonly CameraAccess _cameraAccess;
    private readonly Announcer _announcer;
    private readonly AppAccess _appAccess;
    private readonly AdminAccess _adminAccess;
    private readonly GuardService _guard;
    private CameraNotice? _guardNotice;
    private readonly PasswordGate _guardPassword; // the camera password, counting wrong tries apart from remote ones
    private bool _savingPower;
    private string _saving = "";
    private Watchdog? _watchdog;
    private LogWindow? _logWindow;
    private readonly RateLimiterService _limiter;
    private CameraNotice? _cameraNotice;
    private Release? _newer;
    private readonly Dictionary<string, ChatWindow> _chats = new();
    private string _updateStatus = $"You have version {UpdateService.Current}.";
    private bool _updateBusy;
    private DateTime _nextCheck = DateTime.UtcNow.AddSeconds(20);
    private readonly CancellationTokenSource _cts;
    private readonly MainForm _form = new();
    private readonly System.Windows.Forms.Timer _refresh = new() { Interval = 1000 };
    private readonly bool _tunnelInstalled = TunnelService.IsInstalled;
    private readonly RegisteredWaitHandle _showWait;
    private string? _announcedUrl;
    private bool _hasOwner;
    private bool _exiting;

    public TrayApplicationContext(
        IServiceProvider services, CancellationTokenSource cts, EventWaitHandle showSignal, bool startHidden)
    {
        _cts = cts;
        _tunnel = services.GetRequiredService<TunnelService>();
        _settings = services.GetRequiredService<AgentSettings>();
        _db = services.GetRequiredService<DatabaseService>();
        _device = services.GetRequiredService<DeviceService>();
        _capture = services.GetRequiredService<ScreenCaptureService>();
        _sessions = services.GetRequiredService<WebSocketHandler>();
        _accessLog = services.GetRequiredService<AccessLog>();
        _files = services.GetRequiredService<FileTransferService>();
        _security = services.GetRequiredService<SecurityService>();
        _auth = services.GetRequiredService<AuthService>();
        _updates = services.GetRequiredService<UpdateService>();
        _recorder = services.GetRequiredService<ScreenRecorder>();
        _key = services.GetRequiredService<EncryptionKey>();
        _secureDesktop = services.GetRequiredService<SecureDesktop>();
        _cameraAccess = services.GetRequiredService<CameraAccess>();
        _announcer = services.GetRequiredService<Announcer>();
        _appAccess = services.GetRequiredService<AppAccess>();
        _adminAccess = services.GetRequiredService<AdminAccess>();
        _guard = services.GetRequiredService<GuardService>();
        _guardPassword = new CameraAccess(services.GetRequiredService<DatabaseService>(), services.GetRequiredService<AuthService>());
        var port = services.GetRequiredService<IConfiguration>().GetValue("Port", 8765);
        _limiter = services.GetRequiredService<RateLimiterService>();
        Application.AddMessageFilter(new RemoteInputBlocker());

        NameForNotifications();
        _tray = new NotifyIcon
        {
            Icon = Tray.MainForm.AppIcon(SystemInformation.SmallIconSize),
            Text = "Dhurta Host",
            Visible = true,
            ContextMenuStrip = BuildMenu(),
        };
        _tray.DoubleClick += (_, _) => ShowWindow();
        _tray.BalloonTipClicked += (_, _) => ShowWindow();

        _form.OptionChanged += OnOptionChanged;
        _form.ExitRequested += ExitAsked;
        _form.FormClosing += (_, e) =>
        {
            if (_exiting || e.CloseReason != CloseReason.UserClosing) return;
            e.Cancel = true;
            _form.Hide();
        };
        _ = _form.Handle; // needed so other threads can BeginInvoke while hidden

        _form.QualityChanged += quality =>
        {
            _settings.Quality = quality;
            var (fps, jpeg, maxWidth) = _settings.CaptureProfile;
            _capture.Restart(fps, jpeg, maxWidth);
        };
        _form.RetentionChanged += days => { _settings.HistoryDays = days; _accessLog.Prune(); Refresh(); };
        _form.DisconnectRequested += id => { _sessions.Disconnect(id); Refresh(); };
        _form.ShareRequested += paths => { _files.Share(paths); Refresh(); };
        _form.ShareFolderRequested += async folder =>
        {
            try { await _files.ShareFolderAsync(folder); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _tray.ShowBalloonTip(4000, "Could not share that folder", ex.Message, ToolTipIcon.None);
            }
            Refresh();
        };
        _form.ChatRequested += id =>
        {
            if (_sessions.Connections.FirstOrDefault(c => c.Id == id) is { } who) OpenChat(who);
        };
        _sessions.ChatReceived += (who, text) => _form.BeginInvoke(() => OpenChat(who).Received(text));
        _sessions.TypingReceived += who => _form.BeginInvoke(() =>
        {
            if (_chats.TryGetValue(who.Id, out var open) && !open.IsDisposed) open.ShowTyping();
        });
        _sessions.RecordingStarted += who => _form.BeginInvoke(() =>
        {
            _accessLog.Add("Recording started", new ClientInfo(who.Ip, who.Device));
            _tray.ShowBalloonTip(5000, "The screen is being recorded", $"{who.Device} started recording.", ToolTipIcon.None);
        });
        _form.StopSharingRequested += () => { _files.StopSharing(); Refresh(); };
        _form.OpenReceivedRequested += () =>
        {
            Directory.CreateDirectory(_files.ReceiveFolder);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(_files.ReceiveFolder) { UseShellExecute = true });
        };
        // The app log names devices too, so it goes with the history
        _form.ClearHistoryRequested += () => { _accessLog.Clear(); AppLog.Clear(); Refresh(); };
        _form.LogRequested += () =>
        {
            if (_logWindow is null || _logWindow.IsDisposed)
                _logWindow = new LogWindow(_settings.LogMegabytes, mb =>
                {
                    _settings.LogMegabytes = mb;
                    AppLog.SetLimit(mb * 1024L * 1024);
                });
            _logWindow.Show();
            _logWindow.Activate();
        };
        _form.SignOutAllRequested += () =>
        {
            var owner = _db.GetOwner();
            if (owner is not null) _db.RevokeAllUserSessions(owner.Id);
            _sessions.DisconnectAll();
            Refresh();
        };
        _form.NewKeyRequested += () => { _key.Renew(); _sessions.DisconnectAll(); Record("New encryption key"); Refresh(); };
        _form.SecureControlRequested += async on => await SetSecureControl(on);
        _form.CameraPasswordRequested += () =>
        {
            if (!MayChangeGuard()) return;
            var owner = _db.GetOwner();
            if (SecurityDialogs.CameraPassword(_form, password => owner is not null && _auth.VerifyPassword(password, owner.PasswordHash), _cameraAccess.Set))
                Record("Camera password set");
            Refresh();
        };
        _form.AdminPasswordRequested += () =>
        {
            var owner = _db.GetOwner();
            if (SecurityDialogs.AdminPassword(_form, password => owner is not null && _auth.VerifyPassword(password, owner.PasswordHash), _adminAccess.Set))
                Record("Admin password set");
            Refresh();
        };
        _form.AdminOffRequested += () => { _adminAccess.TurnOff(); Record("Admin password removed"); Refresh(); };
        // Its own count of wrong tries, so guesses in the chat do not pause the camera for the owner
        var chatPassword = new CameraAccess(_db, _auth);
        _announcer.CameraPassword = chatPassword.Check;
        _form.ClearPausesRequested += () => { _limiter.Clear(); _cameraAccess.Unlock(); _guardPassword.Unlock(); chatPassword.Unlock(); _appAccess.Unlock(); _adminAccess.Unlock(); Record("Wrong-password pauses cleared"); Refresh(); };
        _form.TelegramSetupRequested += () =>
        {
            if (!MayChangeGuard()) return;
            _announcer.Paused = true;
            if (SecurityDialogs.Telegram(_form, _announcer)) Record("Telegram messages set up");
            _announcer.Paused = false;
            Refresh();
        };
        _form.TelegramOffRequested += () => { if (!MayChangeGuard()) return; Record("Telegram messages turned off"); _announcer.TelegramOff(); Refresh(); };
        _form.CommandsSetupRequested += () =>
        {
            if (SecurityDialogs.CommandCode(_form, _announcer)) Record("Telegram commands allowed");
            Refresh();
        };
        _form.CommandsOffRequested += () => { _announcer.CommandsOff(); Record("Telegram commands turned off"); Refresh(); };
        _announcer.Perform = command =>
        {
            var done = new TaskCompletionSource<string>();
            _form.BeginInvoke(() => done.SetResult(Perform(command)));
            return done.Task.Wait(TimeSpan.FromSeconds(10)) ? done.Task.Result : "Dhurta Host is not responding. Send /restart.";
        };
        _announcer.RestartAsked += () =>
        {
            var taken = new ManualResetEventSlim();
            _form.BeginInvoke(() => { taken.Set(); Restart("Restarted from Telegram"); });
            // A window that no longer responds cannot restart itself politely
            if (!taken.Wait(TimeSpan.FromSeconds(15))) { Program.StartAgain(); Environment.Exit(1); }
        };
        _form.AppPasswordRequested += () =>
        {
            var owner = _db.GetOwner();
            if (SecurityDialogs.AppPassword(_form, password => owner is not null && _auth.VerifyPassword(password, owner.PasswordHash), _appAccess.Set))
                Record("Dhurta Host password set");
            Refresh();
        };
        _form.AppAccessOffRequested += () => { _appAccess.TurnOff(); Record("Remote use of Dhurta Host turned off"); Refresh(); };
        _form.RestartRequested += () => Restart("Restarted at the PC");
        _sessions.RestartRequested += () => _form.BeginInvoke(() => Restart("Restarted from a connected device"));
        // Bring the window up, so it is there in the picture the device is watching
        _sessions.AppUnlocked += who => _form.BeginInvoke(() =>
        {
            ShowWindow();
            _tray.ShowBalloonTip(6000, "Dhurta Host is being used remotely", $"{who.Device} entered its password.", ToolTipIcon.Warning);
        });
        _watchdog = StartWatchdog(port);
        _form.CameraOffRequested += () => { if (!MayChangeGuard()) return; _cameraAccess.TurnOff(); Record("Camera sharing turned off"); Refresh(); };
        _sessions.CameraViewersChanged += watchers => _form.BeginInvoke(() => ShowCameraNotice(watchers));
        _guard.Noticed += (what, photo, clip) => _ = _announcer.Guard(what, photo, clip);
        _form.GuardRequested += () =>
        {
            if (!MayChangeGuard()) return;
            if (SecurityDialogs.Guard(_form, _guard.Settings, CameraService.Cameras(), _announcer.TelegramOn) is not { } chosen) return;
            var was = _guard.On;
            // Opening cameras takes a few seconds; the window stays responsive meanwhile
            _ = Task.Run(() => _guard.Apply(chosen, TimeSpan.FromSeconds(30))).ContinueWith(_ => _form.BeginInvoke(() =>
            {
                if (was != chosen.On) Record(chosen.On ? "Guard mode turned on" : "Guard mode turned off");
                Refresh();
            }));
        };
        _form.GuardFolderRequested += () =>
        {
            Directory.CreateDirectory(GuardService.Folder);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(GuardService.Folder) { UseShellExecute = true });
        };
        _form.RebootRequested += () => Reboot(new ClientInfo("", "This PC"));
        _form.SignInOptionsRequested += () => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:signinoptions") { UseShellExecute = true });
        _sessions.RebootRequested += who => _form.BeginInvoke(() => Reboot(who));
        PcRestart.StartAfterRestart();
        _form.PowerModeChanged += mode => { _settings.PowerMode = mode; Refresh(); };
        // Carries on after a restart
        if (_guard.On) _ = Task.Run(() => _guard.Start(TimeSpan.FromSeconds(30)));
        _form.ForgetDevicesRequested += () => { _security.ForgetAll(); Record("Trusted devices forgotten"); Refresh(); };
        _form.TwoFactorRequested += () =>
        {
            var was = _security.TwoFactorOn;
            if (!was) SecurityDialogs.SetUpTwoFactor(_form, _security, _device.Self.Name);
            else if (_form.Confirm("Turn off two-step sign-in? Your password alone will be enough again.")) _security.Disable();
            if (was != _security.TwoFactorOn) Record(was ? "Two-step turned off" : "Two-step turned on");
            Refresh();
        };
        _form.ChangePasswordRequested += () =>
        {
            var owner = _db.GetOwner();
            if (owner is null) return;
            SecurityDialogs.ChangePassword(_form, password =>
            {
                _db.SetPassword(owner.Id, _auth.HashPassword(password));
                _db.RevokeAllUserSessions(owner.Id);
                _db.RevokeAllAccessKeys();
                _security.ForgetAll();
                _sessions.DisconnectAll();
                Record("Password changed");
            });
            Refresh();
        };
        _sessions.Approver = AskApproval;
        _form.UpdateRequested += async () =>
        {
            if (_newer is null) await CheckForUpdate(asked: true);
            else await InstallUpdate(_newer);
        };
        _sessions.DeviceConnected += info => _form.BeginInvoke(() =>
        {
            if (_settings.NotifyOnConnect)
                _tray.ShowBalloonTip(4000, "Device connected", $"{info.Device} ({info.Ip})", ToolTipIcon.None);
        });

        // A second launch asks this instance to show its window
        _showWait = ThreadPool.RegisterWaitForSingleObject(
            showSignal, (_, _) => _form.BeginInvoke(ShowWindow), null, Timeout.Infinite, executeOnlyOnce: false);

        _refresh.Tick += (_, _) => Refresh();
        _refresh.Start();
        Refresh();

        if (!startHidden) ShowWindow();

        KeepOpen.Running();
        Microsoft.Win32.SystemEvents.SessionEnding += (_, _) => KeepOpen.Closed();
        var reopen = _settings.ReopenIfClosed;
        _ = Task.Run(() => KeepOpen.Apply(reopen));
    }

    // Installing or removing the helper needs administrator rights, so Windows asks first
    private async Task SetSecureControl(bool on)
    {
        try
        {
            using var elevated = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!,
                on ? "--install-service" : "--remove-service") { UseShellExecute = true, Verb = "runas" })!;
            await elevated.WaitForExitAsync();
            if (on && elevated.ExitCode != 0)
            {
                _tray.ShowBalloonTip(6000, "Lock screen control was not turned on", elevated.ExitCode == 2
                    ? "It works only when Dhurta Host is installed in Program Files." : "Windows did not allow the change.", ToolTipIcon.None);
                return;
            }
            _settings.SecureControl = _secureDesktop.Enabled = on;
            Record(on ? "Lock screen control turned on" : "Lock screen control turned off");
        }
        catch (System.ComponentModel.Win32Exception) { /* the Windows question was declined */ }
        Refresh();
    }

    private void ShowCameraNotice(IReadOnlyList<LiveConnection> watchers)
    {
        if (watchers.Count == 0) { _cameraNotice?.Hide(); return; }
        if (_cameraNotice is null)
        {
            _cameraNotice = new CameraNotice();
            _cameraNotice.StopRequested += () => _sessions.StopCamera();
        }
        var who = string.Join(", ", watchers.Select(w => w.Device));
        if (!_cameraNotice.Visible) _tray.ShowBalloonTip(5000, "Camera and microphone are on", $"Watched by {who}", ToolTipIcon.None);
        _cameraNotice.ShowFor(who);
    }

    private void Reboot(ClientInfo who)
    {
        _accessLog.Add("Restarting the PC", who);
        if (!PcRestart.Run()) _tray.ShowBalloonTip(6000, "Dhurta Host", "Windows did not accept the restart.", ToolTipIcon.Error);
    }

    // What would stop a restarted PC from being reachable
    private string RestartNote()
    {
        if (!_settings.RemoteRestart) return "";
        var missing = new List<string>();
        if (!_settings.StartWithWindows) missing.Add("Turn on \"Start with Windows\".");
        if (!(_settings.SecureControl && SecureService.Installed)) missing.Add("Turn on lock screen control under Security, to unlock from another device.");
        if (PcRestart.SignBackInBlocked()) missing.Add("In Windows sign-in options, turn on \"Use my sign-in info to automatically finish setting up\".");
        return string.Join("\n", missing);
    }

    // Low battery, or the owner's choice: spend less power and data
    private void Conserve()
    {
        var status = SystemInformation.PowerStatus;
        int? battery = status.BatteryChargeStatus.HasFlag(BatteryChargeStatus.NoSystemBattery) || status.BatteryLifePercent > 1
            ? null : (int)Math.Round(status.BatteryLifePercent * 100);
        var power = Saver.Power(_settings.PowerMode, status.PowerLineStatus != PowerLineStatus.Offline, battery, _savingPower);
        var data = _settings.LowData;
        if (power != _savingPower)
        {
            _savingPower = power;
            Record(power ? $"Low power mode on{(battery is { } left ? $" (battery {left}%)" : "")}" : "Low power mode off");
        }
        _sessions.SetSaving(power, data);
        _saving = power && data ? "Saving power and data now." : power ? "Saving power now." : data ? "Saving data now." : "";
    }

    private void ShowGuardNotice(bool on)
    {
        if (!on) { _guardNotice?.Hide(); return; }
        if (_guardNotice is null)
        {
            _guardNotice = new CameraNotice();
            _guardNotice.StopRequested += () =>
            {
                if (!MayChangeGuard()) return;
                _ = Task.Run(_guard.TurnOff).ContinueWith(_ => _form.BeginInvoke(() => { Record("Guard mode turned off"); Refresh(); }));
            };
        }
        var above = _cameraNotice is { Visible: true } ? 1 : 0;
        _guardNotice.ShowText("● Guard mode is on\nWatching for movement and noise", above);
    }

    private void Record(string what) => _accessLog.Add(what, new ClientInfo("", "This PC"));

    // While Guard mode watches, whoever is at the PC needs the camera password to stop it or to
    // take away what it relies on
    private bool MayChangeGuard()
    {
        if (!_guard.On || !_cameraAccess.IsOn) return true;
        return SecurityDialogs.GuardPassword(password =>
        {
            var refusal = _guardPassword.Check(password);
            if (refusal?.StartsWith("Wrong") == true) Record("Wrong password tried on Guard mode");
            return refusal;
        });
    }

    private void ExitAsked()
    {
        if (MayChangeGuard()) ExitGracefully();
    }

    private ChatWindow OpenChat(LiveConnection who)
    {
        if (!_chats.TryGetValue(who.Id, out var window) || window.IsDisposed)
        {
            ChatWindow? made = null;
            made = new ChatWindow(who.Device, new ChatActions(
                text => _sessions.SendChat(who.Id, text),
                () => _sessions.SendTyping(who.Id),
                paths => ShareFromChat(who.Id, made!, paths),
                _recorder,
                sound => StartRecording(sound, who.Id, made!),
                () => StopRecording(who.Id, made!)));
            window = _chats[who.Id] = made;
        }
        window.Show();
        return window;
    }

    private void ShareFromChat(string connectionId, ChatWindow window, string[] paths)
    {
        if (!_settings.AllowFiles)
        {
            window.Note("Turn on 'Allow file transfer' on the Files page first.");
            return;
        }
        _files.Share(paths);
        var names = string.Join(", ", paths.Select(Path.GetFileName));
        _sessions.SendChat(connectionId, $"I shared {names}. Open Files to download it.");
        window.Note($"Shared {names}");
        Refresh();
    }

    // The device is told, since its owner may be shown in the recording
    private void StartRecording(bool sound, string connectionId, ChatWindow window)
    {
        if (_recorder.Start(sound) is { } problem) { window.Note(problem); return; }
        var how = sound ? "with PC sound" : "without sound";
        window.Note($"Recording started {how}");
        _sessions.SendChat(connectionId, $"The PC started recording its screen {how}.");
        Record("PC recording started");
    }

    private void StopRecording(string connectionId, ChatWindow window)
    {
        var file = _recorder.Stop();
        window.Note(file is null ? "Nothing was recorded" : $"Saved {Path.GetFileName(file)} in Videos\\Dhurta");
        _sessions.SendChat(connectionId, "The PC stopped recording.");
    }

    // Called from a connection's thread; the question itself belongs on the window thread
    private async Task<Approval> AskApproval(ClientInfo client, CancellationToken ct)
    {
        var answer = new TaskCompletionSource<Approval>(TaskCreationOptions.RunContinuationsAsynchronously);
        Form? dialog = null;
        _form.BeginInvoke(() =>
        {
            if (ct.IsCancellationRequested) { answer.TrySetResult(new Approval(ApprovalChoice.Reject)); return; }
            dialog = SecurityDialogs.Approval(client, a => answer.TrySetResult(a));
            dialog.Show();
            dialog.Activate();
            _tray.ShowBalloonTip(5000, "A device wants to connect", client.Device, ToolTipIcon.None);
        });
        await using var closeOnTimeout = ct.Register(() =>
        {
            answer.TrySetResult(new Approval(ApprovalChoice.Reject));
            _form.BeginInvoke(() => dialog?.Close());
        });
        return await answer.Task;
    }

    // Windows keeps the first picture it ever saw for an unnamed app, so give this one a
    // name of its own and say which picture to use
    private static void NameForNotifications()
    {
        const string id = "Dhurta.Host";
        try
        {
            // Named after the artwork, so changed artwork is a new file that Windows has not saved
            using var source = typeof(Tray.MainForm).Assembly.GetManifestResourceStream("DhurtaHost.icon.ico")!;
            var tag = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(source))[..8];
            var picture = Path.Combine(DatabaseService.DataDirectory, $"notification-{tag}.png");
            Directory.CreateDirectory(DatabaseService.DataDirectory);
            using (var icon = Tray.MainForm.AppIcon(new Size(256, 256)))
            using (var bitmap = icon.ToBitmap())
                bitmap.Save(picture, System.Drawing.Imaging.ImageFormat.Png);
            using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\Classes\AppUserModelId\" + id);
            key.SetValue("DisplayName", "Dhurta Host");
            key.SetValue("IconUri", picture);
            SetCurrentProcessExplicitAppUserModelID(id);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.ExternalException)
        {
            // Notifications still work, with whatever picture Windows already has
        }
    }

    [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int SetCurrentProcessExplicitAppUserModelID(string id);

    private void ShowWindow()
    {
        _form.Show();
        _form.WindowState = FormWindowState.Normal;
        _form.Activate();
    }

    private async Task CheckForUpdate(bool asked)
    {
        if (_updateBusy) return;
        _nextCheck = DateTime.UtcNow.AddDays(1);
        _updateBusy = true;
        if (asked) _updateStatus = "Checking…";
        try
        {
            var found = await _updates.FindNewerAsync(UpdateService.Current);
            if (found is not null && found.Version != _newer?.Version)
                _tray.ShowBalloonTip(5000, "Update available", $"Version {found.Version} is ready. Open Settings to install it.", ToolTipIcon.None);
            _newer = found;
            _updateStatus = found is null
                ? $"You have the latest version ({UpdateService.Current})."
                : $"Version {found.Version} is available. You have {UpdateService.Current}.";
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            if (asked) _updateStatus = "Could not check. Is the internet connection working?";
        }
        _updateBusy = false;
    }

    private async Task InstallUpdate(Release release)
    {
        if (!_form.Confirm($"Install version {release.Version} now? Connected devices are disconnected and you get a new link. Windows will ask for permission.")) return;
        _updateBusy = true;
        try
        {
            var (path, held) = await _updates.DownloadAsync(release,
                Path.Combine(DatabaseService.DataDirectory, "updates"),
                new Progress<int>(percent => _updateStatus = $"Downloading… {percent}%"));
            using (held)
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path,
                    "/SILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /MERGETASKS=!startup,!desktopicon /RELAUNCH=1")
                { UseShellExecute = true, Verb = "runas" });
            }
            ExitGracefully();
            return;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            _updateStatus = "Not installed: Windows permission was not given.";
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException
            or InvalidDataException or UnauthorizedAccessException)
        {
            _updateStatus = "Not installed: " + ex.Message;
        }
        _updateBusy = false;
    }

    private void Refresh()
    {
        if (_settings.CheckUpdates && DateTime.UtcNow >= _nextCheck) _ = CheckForUpdate(asked: false);
        Conserve();
        var guarding = _guard.On;
        // A sleeping PC cannot watch anything
        PowerKeeper.Set(guarding || (_settings.RemoteAccess && _settings.KeepAwake));
        ShowGuardNotice(guarding);

        // Once an owner exists it stays, so stop querying the database
        if (!_hasOwner) _hasOwner = _db.HasOwner();

        var url = _settings.RemoteAccess ? _tunnel.PublicUrl : null;
        if (url is not null && url != _announcedUrl)
        {
            _announcedUrl = url;
            _tray.ShowBalloonTip(3000, "Dhurta Host", "Online. Click to see your link and QR code.", ToolTipIcon.None);
        }
        _tray.Text = !_settings.RemoteAccess ? "Dhurta Host: remote access off"
            : url is null ? "Dhurta Host: not online yet"
            : "Dhurta Host: online";

        _form.Apply(new AgentStatus(
            _settings.RemoteAccess, _tunnelInstalled, _tunnel.IsRunning, _tunnel.PublicUrl,
            _hasOwner, _device.Self.Name, _device.Self.AgentVersion,
            _capture.ScreenWidth > 0 ? $"{_capture.ScreenWidth}×{_capture.ScreenHeight}" : "screen starting",
            _settings.AllowInput, _settings.AllowClipboard, _settings.StartWithWindows,
            _settings.NotifyOnConnect, _settings.RecordHistory, _settings.KeepAwake, _settings.HistoryDays, _settings.Quality,
            _settings.AllowAudio, _settings.AllowFiles, _files.Shared,
            _settings.AskBeforeConnect, _security.TwoFactorOn, _security.Trusted.Count,
            _settings.CheckUpdates, _updateStatus,
            _newer is null ? "Check for updates" : $"Download and install {_newer.Version}", _updateBusy, _security.SetupCode, _settings.SendVideo,
            _sessions.Connections, _accessLog.Recent(), _key.Text, _settings.RequireEncryption, _settings.SecureControl && SecureService.Installed, _cameraAccess.IsOn, _limiter.Blocking, _cameraAccess.Locked || _appAccess.Locked || _adminAccess.Locked,
            _announcer.FindLink, _announcer.TelegramOn, _announcer.TelegramAlerts, _announcer.Problem, _appAccess.IsOn, _settings.SelfRepair, _announcer.TelegramCommands, _settings.ReopenIfClosed, _adminAccess.IsOn, guarding, _guard.Problem, _settings.PowerMode, _settings.LowData, _saving,
            _settings.RemoteRestart, RestartNote()));

        var live = _sessions.Connections.Select(c => c.Id).ToHashSet();
        foreach (var (id, chat) in _chats)
            if (!chat.IsDisposed) chat.Connected = live.Contains(id);
    }

    private void OnOptionChanged(AgentOption option, bool value)
    {
        switch (option)
        {
            case AgentOption.RemoteAccess:
                _settings.RemoteAccess = value;
                if (value) _tunnel.Start();
                else
                {
                    _tunnel.Stop();
                    _sessions.DisconnectAll();
                }
                break;
            case AgentOption.AllowInput: _settings.AllowInput = value; break;
            case AgentOption.AllowClipboard: _settings.AllowClipboard = value; break;
            case AgentOption.StartWithWindows: _settings.StartWithWindows = value; break;
            case AgentOption.NotifyOnConnect: _settings.NotifyOnConnect = value; break;
            case AgentOption.RecordHistory: _settings.RecordHistory = value; break;
            case AgentOption.KeepAwake: _settings.KeepAwake = value; break;
            case AgentOption.LowData: _settings.LowData = value; break;
            case AgentOption.RemoteRestart:
                if (value && !_form.Confirm("Allow restarting this PC from your devices and Telegram?\n\n"
                    + "A restart closes everything, and unsaved work is lost. Afterwards nobody is there to accept a connection, so connect once from your device and choose to trust it first.\n\n"
                    + "\"Start with Windows\" will be turned on.")) break;
                _settings.RemoteRestart = value;
                if (value) _settings.StartWithWindows = true;
                Record(value ? "Restarting the PC remotely allowed" : "Restarting the PC remotely turned off");
                break;
            case AgentOption.AllowAudio: _settings.AllowAudio = value; break;
            case AgentOption.AllowFiles: _settings.AllowFiles = value; break;
            case AgentOption.SendVideo: _settings.SendVideo = value; break;
            case AgentOption.RequireEncryption:
                _settings.RequireEncryption = value;
                Record(value ? "Encrypted connections required" : "Unencrypted connections allowed");
                if (value) _sessions.DisconnectAll();
                break;
            case AgentOption.CheckUpdates: _settings.CheckUpdates = value; break;
            case AgentOption.FindLink:
                _announcer.FindLink = value;
                Record(value ? "Link lookup turned on" : "Link lookup turned off");
                break;
            case AgentOption.TelegramAlerts: _announcer.TelegramAlerts = value; break;
            case AgentOption.SelfRepair: _settings.SelfRepair = value; break;
            case AgentOption.ReopenIfClosed:
                _settings.ReopenIfClosed = value;
                _ = Task.Run(() => KeepOpen.Apply(value));
                break;
            case AgentOption.AskBeforeConnect:
                _settings.AskBeforeConnect = value;
                Record(value ? "Approval turned on" : "Approval turned off");
                break;
        }
        Refresh();
    }

    // A command from the owner's Telegram chat, already checked against their code
    private string Perform(string command)
    {
        var live = _sessions.Connections;
        switch (command)
        {
            case "/devices":
                return live.Count == 0 ? "Nobody is connected."
                    : string.Join("\n", live.Select(c => $"{c.Device} ({c.Ip}), since {c.Since:HH:mm}"));
            case "/history":
                var recent = _accessLog.Recent(12);
                return recent.Count == 0 ? "No history." : string.Join("\n", recent.Select(e => $"{e.At:dd MMM HH:mm}  {e.Event}  {e.Device}"));
            case "/disconnect":
                foreach (var c in live) _sessions.Disconnect(c.Id);
                Refresh();
                return $"Ended {live.Count} connection(s). Those devices must sign in again.";
            case "/reboot":
                if (!_settings.RemoteRestart) return "Restarting the PC is turned off. Allow it in Dhurta Host on the PC, under Settings.";
                Reboot(new ClientInfo("", "Telegram"));
                return $"Restarting the PC in {PcRestart.Delay} seconds. The new link follows when it is back, at the lock screen.";
            case "/lock":
                return PcLock.Run() ? "Windows is locked." : "Windows could not be locked.";
            case "/off":
            case "/on":
                OnOptionChanged(AgentOption.RemoteAccess, command == "/on");
                Refresh();
                return command == "/on" ? "Remote access is on. The link follows." : "Remote access is off. Send /on to turn it back on.";
            default:
                return "Unknown command.";
        }
    }

    private void Restart(string why)
    {
        Record(why);
        Program.StartAgain();
        ExitGracefully();
    }

    private Watchdog StartWatchdog(int port)
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        var watchdog = new Watchdog(
            () => Watchdog.Answers(http, $"http://127.0.0.1:{port}/api/health", mustSucceed: true),
            () => Watchdog.Answers(http, "https://api.trycloudflare.com", mustSucceed: false),
            url => Watchdog.Answers(http, url + "/api/health", mustSucceed: true),
            () => _settings.SelfRepair && _settings.RemoteAccess ? _tunnel.PublicUrl : null,
            () => _form.BeginInvoke(() =>
            {
                Record("The link had stopped working; made a new one");
                _tunnel.Stop();
                _tunnel.Start();
            }),
            () => _form.BeginInvoke(() => { if (_settings.SelfRepair) Restart("Stopped answering; restarted"); }));
        watchdog.Start(TimeSpan.FromSeconds(60));
        return watchdog;
    }

    private ContextMenuStrip BuildMenu()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("Open Dhurta Host", null, (_, _) => ShowWindow());
        menu.Items.Add("Copy link", null, (_, _) => _form.CopyLink());
        var power = menu.Items.Add("Stop remote access", null, (_, _) => _form.TogglePower());
        menu.Opening += (_, _) => power.Text = _settings.RemoteAccess ? "Stop remote access" : "Start remote access";
        menu.Items.Add("Restart Dhurta Host", null, (_, _) => Restart("Restarted at the PC"));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit Dhurta Host", null, (_, _) => ExitAsked());
        return menu;
    }

    private void ExitGracefully()
    {
        _exiting = true;
        KeepOpen.Closed();
        _watchdog?.Dispose();
        // An unfinished video file cannot be played
        _recorder.Stop();
        _refresh.Stop();
        PowerKeeper.Set(false);
        _tray.Visible = false;
        _cts.Cancel();
        Application.Exit();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _showWait.Unregister(null);
            _refresh.Dispose();
            _form.Dispose();
            _tray.Dispose();
        }
        base.Dispose(disposing);
    }
}
