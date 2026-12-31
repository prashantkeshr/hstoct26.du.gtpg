using DhurtaHost.Services;
using QRCoder;

namespace DhurtaHost.Tray;

public sealed record LiveConnection(string Id, string Device, string Ip, DateTime Since, string Details = "");

public sealed record AgentStatus(
    bool RemoteAccess, bool TunnelInstalled, bool TunnelRunning, string? PublicUrl,
    bool HasOwner, string DeviceName, string Version, string Screen,
    bool AllowInput, bool AllowClipboard, bool StartWithWindows,
    bool NotifyOnConnect, bool RecordHistory, bool KeepAwake, int HistoryDays, int Quality,
    bool AllowAudio, bool AllowFiles, IReadOnlyList<SharedFile> Shared,
    bool AskBeforeConnect, bool TwoFactor, int TrustedDevices,
    bool CheckUpdates, string UpdateStatus, string UpdateAction, bool UpdateBusy, string SetupCode, bool SendVideo,
    IReadOnlyList<LiveConnection> Connections, IReadOnlyList<AccessEntry> History, string LinkKey, bool RequireEncryption, bool SecureControl, bool CameraOn, bool SignInPaused, bool CameraPaused,
    bool FindLink = false, bool TelegramOn = false, bool TelegramAlerts = false, string SendProblem = "", bool AppAccessOn = false, bool SelfRepair = true, bool TelegramCommands = false, bool ReopenIfClosed = true, bool AdminOn = false, bool GuardOn = false, string GuardProblem = "",
    int PowerMode = 1, bool LowData = false, string Saving = "",
    bool RemoteRestart = false, string RestartNote = "");

public enum AgentOption { LowData, RemoteRestart, RemoteAccess, AllowInput, AllowClipboard, StartWithWindows, NotifyOnConnect, RecordHistory, KeepAwake, AllowAudio, AllowFiles, AskBeforeConnect, CheckUpdates, SendVideo, RequireEncryption, FindLink, TelegramAlerts, SelfRepair, ReopenIfClosed }

/// <summary>Main window. It only displays an AgentStatus and reports user choices.</summary>
public sealed class MainForm : Form
{
    public const string WebAppUrl = "https://host.dhurta.com/";
    public static readonly int[] RetentionChoices = [7, 30, 90];

    private static readonly Color Back = Color.FromArgb(15, 15, 18);
    private static readonly Color Card = Color.FromArgb(27, 27, 31);
    private static readonly Color Line = Color.FromArgb(46, 46, 51);
    private static readonly Color Ink = Color.FromArgb(244, 244, 245);
    private static readonly Color Muted = Color.FromArgb(161, 161, 170);
    private static readonly Color Accent = Color.FromArgb(219, 39, 119);
    private static readonly Color Good = Color.FromArgb(74, 222, 128);
    private static readonly Color Warn = Color.FromArgb(251, 191, 36);

    private const int ContentWidth = 490;

    private readonly Label _state = Text("", 14f, Ink, FontStyle.Bold);
    private readonly Label _hint = Text("", 9f, Muted);
    private readonly TextBox _link = new()
    {
        ReadOnly = true, Width = ContentWidth - 100, BorderStyle = BorderStyle.FixedSingle,
        BackColor = Card, ForeColor = Ink, Font = new Font("Consolas", 9.5f),
    };
    private readonly Button _copy = new() { Text = "Copy", Width = 90, Height = 28 };
    private readonly PictureBox _qr = new()
    {
        Size = new Size(220, 220), SizeMode = PictureBoxSizeMode.Zoom,
        Margin = new Padding((ContentWidth - 220) / 2, 10, 0, 4),
    };
    private readonly Label _qrHint = Text("Scan with your phone camera, then tap Connect.", 9f, Muted);
    private readonly Label _account = Text("", 9.5f, Ink);
    private readonly Label _summary = Text("", 9.5f, Ink);
    private readonly Label _device = Text("", 9f, Muted);
    private readonly DataGridView _live = Grid(120, ("Device", 185), ("IP address", 120), ("Since", 60));
    private readonly DataGridView _history = Grid(250, ("Time", 110), ("Event", 100), ("Device", 170), ("IP address", 110));
    private readonly DataGridView _shared = Grid(220, ("File", 330), ("Size", 90));
    private string? _sharedShown;
    private readonly ComboBox _quality = Choice("Smooth (faster, less detail)", "Balanced", "Sharp (more detail, slower)");
    private readonly ComboBox _retention = Choice("7 days", "30 days", "90 days");
    private readonly Dictionary<AgentOption, CheckBox> _options = new();
    private readonly List<(Button Tab, Control Page)> _pages = new();
    private string? _qrFor, _liveShown, _historyShown;
    private bool _applying;

    public event Action<AgentOption, bool>? OptionChanged;
    public event Action<int>? QualityChanged;
    public event Action<int>? RetentionChanged;
    public event Action<string>? DisconnectRequested;
    public event Action? SignOutAllRequested;
    public event Action? ClearHistoryRequested;
    public event Action<string[]>? ShareRequested;
    public event Action<string>? ShareFolderRequested;
    public event Action<string>? ChatRequested;
    public event Action? NewKeyRequested;
    public event Action<bool>? SecureControlRequested;
    public event Action? CameraPasswordRequested;
    public event Action? CameraOffRequested;
    public event Action? AppPasswordRequested;
    public event Action? AdminPasswordRequested;
    public event Action? AdminOffRequested;
    public event Action? GuardRequested;
    public event Action<int>? PowerModeChanged;
    public event Action? RebootRequested;
    public event Action? SignInOptionsRequested;
    public event Action? GuardFolderRequested;
    public event Action? AppAccessOffRequested;
    public event Action? RestartRequested;
    private readonly Label _adminState = Text("Off", 9.5f, Muted);
    private readonly Button _adminSet = ActionButton("Set an admin password…", Card);
    private readonly Button _adminOff = ActionButton("Remove the admin password", Card);
    private readonly Label _guardState = Text("Off", 9.5f, Muted);
    private readonly Button _guardSet = ActionButton("Set up Guard mode…", Card);
    private readonly Button _guardFolder = ActionButton("Open saved snapshots", Card);
    private readonly ComboBox _powerMode = Choice("Low power: off", "Low power: auto under 20%", "Low power: always on");
    private readonly Label _savingState = Text("", 9.5f, Good);
    private readonly Label _restartNote = Text("", 9.5f, Color.FromArgb(250, 204, 21));
    private readonly Button _signInOptions = ActionButton("Open Windows sign-in options", Card);
    private readonly Button _reboot = Careful(ActionButton("Restart this PC now", Card));
    private readonly Label _appState = Text("Off", 9.5f, Muted);
    private readonly Button _appSet = ActionButton("Set a Dhurta Host password…", Card);
    private readonly Button _appOff = ActionButton("Turn remote use off", Card);
    private readonly Button _restart = ActionButton("Restart Dhurta Host", Card);
    public event Action? ClearPausesRequested;
    public event Action? TelegramSetupRequested;
    public event Action? TelegramOffRequested;
    public event Action? CommandsSetupRequested;
    public event Action? CommandsOffRequested;
    public event Action? LogRequested;
    public event Action? ExitRequested;
    private readonly Label _nobody = Text("No one is connected.", 9.5f, Muted);
    private readonly Label _noHistory = Text("Nothing has happened yet.", 9.5f, Muted);
    private readonly Button _power = ActionButton("Stop remote access", Card);
    private bool _remoteOn = true;
    private readonly Button _viewLog = ActionButton("View app log", Card);
    private readonly Label _commandsState = Text("Commands: off", 9.5f, Muted);
    private readonly Button _commandsSet = ActionButton("Allow commands from my bot…", Card);
    private readonly Button _commandsOff = ActionButton("Stop taking commands", Card);
    private readonly Label _telegramState = Text("Off", 9.5f, Muted);
    private readonly Label _sendProblem = Text("", 8.5f, Warn);
    private readonly Button _telegramSet = ActionButton("Set up Telegram…", Card);
    private readonly Button _telegramOff = ActionButton("Turn Telegram off", Card);
    private readonly Label _pauseState = Text("Nothing is paused", 9.5f, Muted);
    private readonly Button _clearPauses = ActionButton("Unlock now", Card);
    private readonly Label _cameraState = Text("Off", 9.5f, Muted);
    private readonly Button _cameraSet = ActionButton("Set a camera password…", Card);
    private readonly Button _cameraOff = ActionButton("Turn camera sharing off", Card);
    private bool _secureOn;
    private readonly Button _secure = ActionButton("Turn on lock screen control…", Card);
    private readonly Label _secureState = Text("Off", 9.5f, Muted);
    private string _fullLink = "";
    public event Action? StopSharingRequested;
    public event Action? OpenReceivedRequested;
    public event Action? ChangePasswordRequested;
    public event Action? TwoFactorRequested;
    public event Action? ForgetDevicesRequested;
    public event Action? UpdateRequested;

    private readonly Label _updateState = Text("", 9.5f, Ink);
    private readonly Button _update = ActionButton("Check for updates", Card);

    private readonly Label _twoFactorState = Text("", 9.5f, Ink);
    private readonly Label _trustedState = Text("", 9.5f, Ink);
    private readonly Button _twoFactor = ActionButton("Turn on two-step sign-in", Accent);
    private readonly Button _forget = ActionButton("Forget trusted devices", Card);
    private readonly Button _password = ActionButton("Change password…", Card);

    public static Icon AppIcon(Size size)
    {
        using var stream = typeof(MainForm).Assembly.GetManifestResourceStream("DhurtaHost.icon.ico")!;
        return new Icon(stream, size);
    }

    public MainForm()
    {
        SuspendLayout();
        base.Text = "Dhurta Host";
        Icon = AppIcon(new Size(48, 48));
        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;
        BackColor = Back;
        ForeColor = Ink;
        Font = new Font("Segoe UI", 9.5f);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(ContentWidth + 60, 740);

        var tabs = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 46, Padding = new Padding(17, 10, 0, 0), WrapContents = false };
        var host = new Panel { Dock = DockStyle.Fill };
        foreach (var (name, page) in new[] { ("Connect", ConnectPage()), ("Devices", DevicesPage()), ("Files", FilesPage()), ("Security", SecurityPage()), ("Settings", SettingsPage()) })
        {
            var tab = new Button { Text = name, Width = 98, Height = 30, Margin = new Padding(3, 0, 3, 0) };
            Style(tab, Card);
            var scroller = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
            scroller.Controls.Add(page);
            DarkScrollbars(scroller);
            tab.Click += (_, _) => ShowPage(tab);
            tabs.Controls.Add(tab);
            host.Controls.Add(scroller);
            _pages.Add((tab, scroller));
        }

        Controls.Add(host);
        Controls.Add(tabs);
        Controls.Add(Banner());
        ShowPage(_pages[0].Tab);
        ResumeLayout(true);
    }

    // The mark and name above the tabs
    private static Control Banner()
    {
        using var stream = typeof(MainForm).Assembly.GetManifestResourceStream("DhurtaHost.mark.png")!;
        var banner = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 58, Padding = new Padding(17, 8, 0, 0), WrapContents = false };
        banner.Controls.Add(new PictureBox { Image = new Bitmap(stream), Size = new Size(44, 44), SizeMode = PictureBoxSizeMode.Zoom });
        banner.Controls.Add(new Label { Text = "Dhurta Host", AutoSize = true, Font = new Font("Segoe UI Semibold", 15f), ForeColor = Ink, Margin = new Padding(8, 8, 0, 0) });
        return banner;
    }

    public void SelectPage(int index) => ShowPage(_pages[index].Tab);

    private void ShowPage(Button selected)
    {
        foreach (var (tab, page) in _pages)
        {
            page.Visible = tab == selected;
            tab.BackColor = tab == selected ? Accent : Card;
        }
    }

    private Control ConnectPage()
    {
        var page = Page();
        Style(_copy, Accent);
        _copy.EnabledChanged += (_, _) => _copy.BackColor = _copy.Enabled ? Accent : Card;
        _copy.Click += (_, _) => CopyLink();
        // Windows draws switched-off text nearly black, which is unreadable here
        _copy.Paint += (_, e) =>
        {
            if (_copy.Enabled) return;
            e.Graphics.Clear(_copy.BackColor);
            TextRenderer.DrawText(e.Graphics, _copy.Text, _copy.Font, _copy.ClientRectangle, Muted);
        };
        var linkRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 6, 0, 0) };
        _link.Margin = new Padding(0, 3, 10, 0);
        _copy.Margin = Padding.Empty;
        linkRow.Controls.Add(_link);
        linkRow.Controls.Add(_copy);

        _power.Click += (_, _) => TogglePower();
        var exit = Careful(ActionButton("Exit Dhurta Host", Card));
        exit.Click += (_, _) =>
        {
            if (Confirm("Exit Dhurta Host? Nobody can connect until it is opened again.")) ExitRequested?.Invoke();
        };
        var open = ActionButton("Open web app", Accent);
        open.Click += (_, _) => Launch(WebAppUrl);

        page.Controls.AddRange([_state, _hint, linkRow, _qr, _qrHint, _power, Heading("Status"), _account, _summary, _device, open, exit,
            Text("Closing this window keeps Dhurta Host in the tray.", 8.5f, Muted)]);
        return page;
    }

    /// <summary>Stops or starts remote access, from the button here or the tray menu.</summary>
    public void TogglePower()
    {
        // Whoever is connected, the owner included, cannot turn it back on from over there
        if (_remoteOn && _live.Rows.Count > 0
            && !Confirm("Stop remote access? Connected devices are disconnected and cannot come back until it is started again."))
            return;
        OptionChanged?.Invoke(AgentOption.RemoteAccess, !_remoteOn);
    }

    private Control DevicesPage()
    {
        var page = Page();
        _live.Columns.Add(new DataGridViewButtonColumn
        {
            Text = "Disconnect", UseColumnTextForButtonValue = true, FillWeight = 105, FlatStyle = FlatStyle.Flat,
        });
        _live.CellContentClick += (_, e) =>
        {
            if (e.RowIndex >= 0 && _live.Columns[e.ColumnIndex] is DataGridViewButtonColumn
                && _live.Rows[e.RowIndex].Tag is string id)
                DisconnectRequested?.Invoke(id);
        };

        _history.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex >= 0 && _history.Rows[e.RowIndex].Tag is string text) ShowDetails(text);
        };
        _live.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex >= 0 && _live.Columns[e.ColumnIndex] is not DataGridViewButtonColumn
                && _live.Rows[e.RowIndex].Tag is string id && _details.TryGetValue(id, out var text))
                ShowDetails(text);
        };

        var chat = ActionButton("Send a message to the selected device", Card);
        chat.Click += (_, _) =>
        {
            var row = _live.SelectedRows.Count > 0 ? _live.SelectedRows[0] : _live.Rows.Count > 0 ? _live.Rows[0] : null;
            if (row?.Tag is string id) ChatRequested?.Invoke(id);
        };

        var signOut = Careful(ActionButton("Sign out all devices", Card));
        signOut.Click += (_, _) =>
        {
            if (Confirm("Sign out every device? Each one must sign in again. Access keys stay valid."))
                SignOutAllRequested?.Invoke();
        };
        var clear = Careful(ActionButton("Clear history", Card));
        clear.Click += (_, _) =>
        {
            if (Confirm("Delete the whole connection history?")) ClearHistoryRequested?.Invoke();
        };

        page.Controls.AddRange([Heading("Connected now"), _nobody, _live, chat, signOut, Heading("History"), Text("Double-click a line to see everything known about that device.", 8.5f, Muted), _noHistory, _history, clear,
            Text("The IP address is the one the internet sees, not the phone's address on your Wi-Fi. Hover a cell to see it in full. A device that holds an access key can sign in again until you revoke the key in the web app.", 8.5f, Muted)]);
        return page;
    }

    private Control FilesPage()
    {
        var page = Page();
        var share = ActionButton("Share files…", Accent);
        share.Click += (_, _) =>
        {
            using var dialog = new OpenFileDialog { Multiselect = true, Title = "Files the connected device may download" };
            if (dialog.ShowDialog(this) == DialogResult.OK) ShareRequested?.Invoke(dialog.FileNames);
        };
        var folder = ActionButton("Share a folder…", Card);
        folder.Click += (_, _) =>
        {
            using var dialog = new FolderBrowserDialog { Description = "The folder is copied into a zip the connected device may download" };
            if (dialog.ShowDialog(this) == DialogResult.OK) ShareFolderRequested?.Invoke(dialog.SelectedPath);
        };
        var stop = ActionButton("Stop sharing all", Card);
        stop.Click += (_, _) => StopSharingRequested?.Invoke();
        var open = ActionButton("Open received files", Card);
        open.Click += (_, _) => OpenReceivedRequested?.Invoke();

        page.Controls.AddRange([
            Heading("File transfer"),
            Option(AgentOption.AllowFiles, "Allow file transfer"),
            Text("A connected device can send files to Downloads\\Dhurta and download only the files listed here.", 8.5f, Muted),
            Heading("Shared with connected devices"), _shared, share, folder, stop, open,
        ]);
        return page;
    }

    private Control SecurityPage()
    {
        var page = Page();
        _twoFactor.Click += (_, _) => TwoFactorRequested?.Invoke();
        _forget.Click += (_, _) =>
        {
            if (Confirm("Forget every trusted device? Each will need your approval again.")) ForgetDevicesRequested?.Invoke();
        };
        _password.Click += (_, _) => ChangePasswordRequested?.Invoke();
        _appSet.Click += (_, _) => AppPasswordRequested?.Invoke();
        _guardSet.Click += (_, _) => GuardRequested?.Invoke();
        _guardFolder.Click += (_, _) => GuardFolderRequested?.Invoke();
        _adminSet.Click += (_, _) => AdminPasswordRequested?.Invoke();
        _adminOff.Click += (_, _) => AdminOffRequested?.Invoke();
        _appOff.Click += (_, _) => AppAccessOffRequested?.Invoke();
        _clearPauses.Click += (_, _) => ClearPausesRequested?.Invoke();
        _cameraSet.Click += (_, _) => CameraPasswordRequested?.Invoke();
        _cameraOff.Click += (_, _) => CameraOffRequested?.Invoke();
        _secure.Click += (_, _) =>
        {
            if (_secureOn || Confirm("Turn on lock screen and admin prompt control?\n\nIt installs a helper with full system rights. A harmful program already on this PC could use it to approve admin prompts by itself.\n\nWindows will ask you to allow the change."))
                SecureControlRequested?.Invoke(!_secureOn);
        };
        var newKey = ActionButton("Make a new encryption key", Card);
        newKey.Click += (_, _) =>
        {
            if (Confirm("Make a new key? Every device has to scan the QR code again.")) NewKeyRequested?.Invoke();
        };

        page.Controls.AddRange([
            Heading("Who gets in"),
            Option(AgentOption.AskBeforeConnect, "Ask me before a device connects"),
            Text("Turn this off only if you must connect while nobody is at the PC and you have not trusted your device.", 8.5f, Muted),
            Heading("Encryption"),
            Option(AgentOption.RequireEncryption, "Only accept encrypted connections"),
            Text("The QR code and Copy button carry a key that the tunnel never sees. Devices connect by scanning or by opening the copied link; keep both private.", 8.5f, Muted),
            newKey,
            Heading("Wrong passwords"), _pauseState, _clearPauses,
            Text("Too many wrong passwords pause sign-in, the camera or remote use for 15 minutes. This lifts the pause without restarting.", 8.5f, Muted),
            Heading("Use Dhurta Host from a connected device"), _appState, _appSet, _appOff,
            Text("With its own password, a connected device can click and type in this window: every setting, including passwords and protections. Off = this window ignores remote clicks.", 8.5f, Muted),
            Heading("Camera and microphone"), _cameraState, _cameraSet, _cameraOff,
            Text("With its own password, a connected device can see and hear around this PC. A red notice stays on screen while it does.", 8.5f, Muted),
            Heading("Guard mode"), _guardState, _guardSet, _guardFolder,
            Text("While you are away, watches the cameras and microphone you choose and tells you about movement or noise. With the camera password, a connected device can turn it on or off too.", 8.5f, Muted),
            Heading("Lock screen and admin prompts"), _secureState, _secure,
            Text("Lets a connected device see and type on the lock screen and admin prompts. It adds a helper with full system rights, so a harmful program already on this PC could use it to approve admin prompts.", 8.5f, Muted),
            Heading("Admin password"), _adminState, _adminSet, _adminOff,
            Text("Optional, with lock screen control on. A connected device must enter it to click or type in admin programs, admin prompts and the lock screen. It can still see them.", 8.5f, Muted),
            _trustedState, _forget,
            Heading("Two-step sign-in"), _twoFactorState, _twoFactor,
            Text("Adds a code from your phone to the password. Access keys are not asked for it, so guard them like passwords.", 8.5f, Muted),
            Heading("Password"), _password,
            Text("Clicks and typing from a connected device are ignored in this window. Someone you give control still controls the rest of the PC, so accept only people you trust.", 8.5f, Muted),
        ]);
        return page;
    }

    private Control SettingsPage()
    {
        var page = Page();
        _quality.SelectedIndexChanged += (_, _) => { if (!_applying) QualityChanged?.Invoke(_quality.SelectedIndex); };
        _powerMode.SelectedIndexChanged += (_, _) => { if (!_applying) PowerModeChanged?.Invoke(_powerMode.SelectedIndex); };
        _signInOptions.Click += (_, _) => SignInOptionsRequested?.Invoke();
        _reboot.Click += (_, _) =>
        {
            if (Confirm("Restart this PC now? Unsaved work will be lost.")) RebootRequested?.Invoke();
        };
        _retention.SelectedIndexChanged += (_, _) =>
        {
            if (!_applying) RetentionChanged?.Invoke(RetentionChoices[_retention.SelectedIndex]);
        };
        var data = ActionButton("Open data folder", Card);
        data.Click += (_, _) => Launch(DatabaseService.DataDirectory);

        _update.Click += (_, _) => UpdateRequested?.Invoke();
        _restart.Click += (_, _) => RestartRequested?.Invoke();
        _telegramSet.Click += (_, _) => TelegramSetupRequested?.Invoke();
        _telegramOff.Click += (_, _) => TelegramOffRequested?.Invoke();
        _commandsSet.Click += (_, _) => CommandsSetupRequested?.Invoke();
        _commandsOff.Click += (_, _) => CommandsOffRequested?.Invoke();
        _viewLog.Click += (_, _) => LogRequested?.Invoke();

        page.Controls.AddRange([
            Heading("Updates"), _updateState, _update,
            Option(AgentOption.CheckUpdates, "Check for new versions once a day"),
            Text("Asks GitHub for the latest release. Nothing is installed until you click.", 8.5f, Muted),
            Heading("Startup"),
            Option(AgentOption.StartWithWindows, "Start with Windows"),
            Option(AgentOption.SelfRepair, "Restart on its own if it stops working"),
            Option(AgentOption.ReopenIfClosed, "Open again if it is closed or killed"),
            Text("Checked every 2 minutes; choosing Exit still closes it. A restart makes a new link.", 8.5f, Muted),
            Heading("Restarting this PC"),
            Option(AgentOption.RemoteRestart, "Allow my devices and Telegram to restart this PC"),
            Text("Windows signs you back in and locks the screen at once, so Dhurta Host starts behind the lock and sends its new link. This does not work after a power cut or a full shut down.", 8.5f, Muted),
            _restartNote, _signInOptions, _reboot,
            Heading("Access"),
            Option(AgentOption.RemoteAccess, "Remote access over the internet"),
            Option(AgentOption.AllowInput, "Allow mouse and keyboard control (off = view only)"),
            Option(AgentOption.AllowClipboard, "Allow clipboard sharing"),
            Option(AgentOption.AllowAudio, "Share PC sound (what you hear, not the microphone)"),
            Heading("Picture quality"), _quality,
            Option(AgentOption.SendVideo, "Send the picture as video (uses much less data)"),
            Heading("Battery and data"), _savingState, _powerMode,
            Option(AgentOption.LowData, "Low data mode"),
            Text("Both send a smaller, slower picture and camera, and turn PC sound off. Low power mode also checks for movement less often.", 8.5f, Muted),
            Heading("Privacy"),
            Option(AgentOption.NotifyOnConnect, "Notify me when a device connects"),
            Option(AgentOption.RecordHistory, "Record connection history"),
            Text("Keep history for", 9.5f, Ink), _retention,
            Text("Stored only on this PC: your account (password as a hash), access keys (as hashes), sessions, history and a size-limited app log. Clipboard text and screen pictures are not saved.", 8.5f, Muted),
            data,
            _viewLog,
            Heading("Find this PC after a restart"),
            Option(AgentOption.FindLink, "Let my paired devices look up the new link (ntfy.sh)"),
            Text("The new address is encrypted and signed by this PC, then posted to the free ntfy.sh service. ntfy.sh cannot read it, but sees this PC's internet address. Sign in once from each device after turning this on.", 8.5f, Muted),
            Heading("Telegram messages"), _telegramState, _telegramSet, _telegramOff,
            Option(AgentOption.TelegramAlerts, "Also message me about sign-ins and connections"),
            _commandsState, _commandsSet, _commandsOff,
            Text("With a code from an authenticator app, you can send your bot commands: get a QR code, see devices and history, disconnect, lock, turn remote access off or on, and restart.", 8.5f, Muted),
            Text("Your own bot sends you the new address, and these alerts if ticked. Telegram can read them. Your password is never sent. Your encryption key goes only inside a QR code you ask for with /qr, removed from the chat after 2 minutes.", 8.5f, Muted),
            _sendProblem,
            Heading("General"),
            Option(AgentOption.KeepAwake, "Keep PC and screen awake while remote access is on"),
            Text("Uses more battery. Closing the lid or pressing the power button still sleeps the PC.", 8.5f, Muted),
            _restart,
        ]);
        return page;
    }

    private readonly Dictionary<string, string> _details = new();

    private void ShowDetails(string text)
    {
        using var window = new Form
        {
            Text = "Dhurta Host: device details", Icon = Icon, StartPosition = FormStartPosition.CenterParent,
            ClientSize = LogicalToDeviceUnits(new Size(520, 420)), BackColor = Back, MinimizeBox = false,
        };
        window.Controls.Add(new TextBox
        {
            Multiline = true, ReadOnly = true, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Vertical,
            BorderStyle = BorderStyle.None, BackColor = Card, ForeColor = Ink, Font = new Font("Consolas", 9.5f),
            Text = text.ReplaceLineEndings(), TabStop = false,
        });
        window.ShowDialog(this);
    }

    public void Apply(AgentStatus s)
    {
        _applying = true;
        var url = s.RemoteAccess ? s.PublicUrl : null;

        (_state.Text, _state.ForeColor, _hint.Text) =
            !s.RemoteAccess ? ("Remote access is off", Muted, "Nobody can connect over the internet.")
            : !s.TunnelInstalled ? ("Tunnel tool missing", Warn, "Install cloudflared, then restart Dhurta Host.")
            : url is not null ? ("Online", Good, "Keep this link private. It changes on every restart.")
            : s.TunnelRunning ? ("Connecting…", Warn, "Waiting for your link.")
            : ("Tunnel stopped", Warn, "Turn remote access off and on to retry.");

        _link.Text = url ?? "";
        _copy.Enabled = url is not null;
        _qr.Visible = _qrHint.Visible = url is not null;
        _fullLink = url is null ? "" : $"{WebAppUrl}#host={Uri.EscapeDataString(url)}&key={s.LinkKey}";
        if (url is not null && _fullLink != _qrFor) ShowQr(_fullLink);

        _account.Text = s.HasOwner ? "Account: created" : $"No account yet. Create it in the web app with setup code {s.SetupCode}";
        _account.ForeColor = s.HasOwner ? Ink : Warn;
        _summary.Text = $"Connected devices: {s.Connections.Count}";
        _summary.ForeColor = s.Connections.Count > 0 ? Good : Ink;
        _device.Text = $"{s.DeviceName}  ·  {s.Screen}  ·  version {s.Version}";
        _pages[1].Tab.Text = s.Connections.Count > 0 ? $"Devices ({s.Connections.Count})" : "Devices";

        _details.Clear();
        foreach (var c in s.Connections) _details[c.Id] = $"{c.Device}\nIP address: {c.Ip}\nConnected: {c.Since:dd MMM yyyy HH:mm:ss}\n\n{c.Details}";

        // Grids are rebuilt only on change so scrolling and clicks are not interrupted
        Fill(_live, ref _liveShown, s.Connections.Select(c =>
            (Tag: c.Id, Cells: new object[] { c.Device, c.Ip, c.Since.ToString("HH:mm") })));
        Fill(_history, ref _historyShown, s.History.Select(h =>
            (Tag: $"{h.Event}\n{h.At:dd MMM yyyy HH:mm:ss}\n{h.Device}\nIP address: {h.Ip}\n\n{h.Details}", Cells: new object[] { h.At.ToString("dd MMM HH:mm"), h.Event, h.Device, h.Ip })));
        _live.Visible = s.Connections.Count > 0;
        _nobody.Visible = !_live.Visible;
        _history.Visible = s.History.Count > 0;
        _noHistory.Visible = !_history.Visible;

        Set(AgentOption.RemoteAccess, s.RemoteAccess);
        _remoteOn = s.RemoteAccess;
        _power.Text = s.RemoteAccess ? "Stop remote access" : "Start remote access";
        _power.BackColor = s.RemoteAccess ? Card : Accent;
        Set(AgentOption.AllowInput, s.AllowInput);
        Set(AgentOption.AllowClipboard, s.AllowClipboard);
        Set(AgentOption.StartWithWindows, s.StartWithWindows);
        Set(AgentOption.NotifyOnConnect, s.NotifyOnConnect);
        Set(AgentOption.RecordHistory, s.RecordHistory);
        Set(AgentOption.KeepAwake, s.KeepAwake);
        Set(AgentOption.AllowAudio, s.AllowAudio);
        Set(AgentOption.AllowFiles, s.AllowFiles);
        Set(AgentOption.AskBeforeConnect, s.AskBeforeConnect);
        Set(AgentOption.CheckUpdates, s.CheckUpdates);
        Set(AgentOption.SendVideo, s.SendVideo);
        Set(AgentOption.RequireEncryption, s.RequireEncryption);
        Set(AgentOption.FindLink, s.FindLink);
        Set(AgentOption.TelegramAlerts, s.TelegramAlerts);
        _commandsState.Visible = _commandsSet.Visible = s.TelegramOn;
        _commandsState.Text = s.TelegramCommands ? "Commands: on, with a code" : "Commands: off";
        _commandsState.ForeColor = s.TelegramCommands ? Good : Muted;
        _commandsSet.Text = s.TelegramCommands ? "Set up the command code again…" : "Allow commands from my bot…";
        _commandsOff.Visible = s.TelegramOn && s.TelegramCommands;
        _telegramState.Text = s.TelegramOn ? "On" : "Off";
        _telegramState.ForeColor = s.TelegramOn ? Good : Muted;
        _telegramSet.Text = s.TelegramOn ? "Change Telegram details…" : "Set up Telegram…";
        _telegramOff.Visible = s.TelegramOn;
        _sendProblem.Text = s.SendProblem;
        Set(AgentOption.SelfRepair, s.SelfRepair);
        Set(AgentOption.ReopenIfClosed, s.ReopenIfClosed);
        _appState.Text = s.AppAccessOn ? "On, with its own password" : "Off";
        _appState.ForeColor = s.AppAccessOn ? Good : Muted;
        _appSet.Text = s.AppAccessOn ? "Change the Dhurta Host password…" : "Set a Dhurta Host password…";
        _appOff.Visible = s.AppAccessOn;
        _guardState.Text = !s.GuardOn ? "Off" : s.GuardProblem.Length > 0 ? $"On. {s.GuardProblem}" : "On: watching";
        _guardState.ForeColor = s.GuardOn ? Good : Muted;
        _adminState.Text = s.AdminOn ? "On: asked for on each connection" : "Off: any device with control can use admin windows";
        _adminState.ForeColor = s.AdminOn ? Good : Muted;
        _adminSet.Text = s.AdminOn ? "Change the admin password…" : "Set an admin password…";
        _adminOff.Visible = s.AdminOn;
        _cameraState.Text = s.CameraOn ? "On, with its own password" : "Off";
        _cameraState.ForeColor = s.CameraOn ? Good : Muted;
        _cameraSet.Text = s.CameraOn ? "Change the camera password…" : "Set a camera password…";
        _cameraOff.Visible = s.CameraOn;
        _pauseState.Text = (s.SignInPaused, s.CameraPaused) switch
        {
            (true, true) => "Sign-in and a second password are paused",
            (true, false) => "Sign-in is paused",
            (false, true) => "The camera or app password is paused",
            _ => "Nothing is paused",
        };
        _pauseState.ForeColor = s.SignInPaused || s.CameraPaused ? Color.FromArgb(251, 191, 36) : Muted;
        _clearPauses.Enabled = s.SignInPaused || s.CameraPaused;
        _secureOn = s.SecureControl;
        _secureState.Text = _secureOn ? "On" : "Off";
        _secureState.ForeColor = _secureOn ? Good : Muted;
        _secure.Text = _secureOn ? "Turn off and remove the helper" : "Turn on lock screen control…";
        (_updateState.Text, _update.Text, _update.Enabled) = (s.UpdateStatus, s.UpdateAction, !s.UpdateBusy);
        _twoFactorState.Text = s.TwoFactor ? "On" : "Off";
        _twoFactorState.ForeColor = s.TwoFactor ? Good : Warn;
        _twoFactor.Text = s.TwoFactor ? "Turn off two-step sign-in" : "Turn on two-step sign-in…";
        _twoFactor.Enabled = _password.Enabled = s.HasOwner;
        _trustedState.Text = $"Trusted devices: {s.TrustedDevices}";
        _forget.Enabled = s.TrustedDevices > 0;
        Fill(_shared, ref _sharedShown, s.Shared.Select(f =>
            (Tag: f.Id, Cells: new object[] { f.Name, f.Size < 1024 * 1024 ? $"{f.Size / 1024.0:0} KB" : $"{f.Size / 1048576.0:0.0} MB" })));
        if (!_quality.DroppedDown) _quality.SelectedIndex = s.Quality;
        Set(AgentOption.LowData, s.LowData);
        Set(AgentOption.RemoteRestart, s.RemoteRestart);
        _restartNote.Text = s.RestartNote;
        _restartNote.Visible = s.RestartNote.Length > 0;
        _signInOptions.Visible = _reboot.Visible = s.RemoteRestart;
        if (!_powerMode.DroppedDown) _powerMode.SelectedIndex = s.PowerMode;
        _savingState.Text = s.Saving;
        _savingState.Visible = s.Saving.Length > 0;
        if (!_retention.DroppedDown) _retention.SelectedIndex = Math.Max(0, Array.IndexOf(RetentionChoices, s.HistoryDays));
        _applying = false;
    }

    public void CopyLink()
    {
        if (_fullLink.Length == 0) return;
        try
        {
            // The whole link, so the device that opens it gets the encryption key too
            Clipboard.SetText(_fullLink);
            _copy.Text = "Copied";
            var timer = new System.Windows.Forms.Timer { Interval = 1500 };
            timer.Tick += (_, _) => { _copy.Text = "Copy"; timer.Dispose(); };
            timer.Start();
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            _copy.Text = "Try again";
        }
    }

    // The link travels in the #fragment, which browsers never send to the web server
    private void ShowQr(string link)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(link, QRCodeGenerator.ECCLevel.M);
        using var stream = new MemoryStream(new PngByteQRCode(data).GetGraphic(8));
        using var image = Image.FromStream(stream);
        _qr.Image?.Dispose();
        _qr.Image = new Bitmap(image);
        _qrFor = link;
    }

    private static void Fill(DataGridView grid, ref string? shown, IEnumerable<(string Tag, object[] Cells)> rows)
    {
        var list = rows.ToList();
        var signature = string.Join("\n", list.Select(r => r.Tag + "|" + string.Join("|", r.Cells)));
        if (signature == shown) return;
        shown = signature;
        grid.Rows.Clear();
        foreach (var (tag, cells) in list) grid.Rows[grid.Rows.Add(cells)].Tag = tag;
        grid.ClearSelection();
    }

    private void Set(AgentOption option, bool value) => _options[option].Checked = value;

    private CheckBox Option(AgentOption option, string label)
    {
        var box = new CheckBox { Text = label, AutoSize = true, ForeColor = Ink, Margin = new Padding(0, 3, 0, 3) };
        box.CheckedChanged += (_, _) => { if (!_applying) OptionChanged?.Invoke(option, box.Checked); };
        _options[option] = box;
        return box;
    }

    public bool Confirm(string question) => SecurityDialogs.Confirm(this, question);

    private static void Launch(string target) => System.Diagnostics.Process.Start(
        new System.Diagnostics.ProcessStartInfo(target) { UseShellExecute = true });

    private static FlowLayoutPanel Page() => new()
    {
        FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true,
        Padding = new Padding(20, 8, 0, 16),
    };

    private static void DarkScrollbars(Control control)
    {
        if (control is ScrollableControl or ScrollBar or DataGridView or TextBoxBase)
            control.HandleCreated += (_, _) => SetWindowTheme(control.Handle, "DarkMode_Explorer", null);
        foreach (Control child in control.Controls) DarkScrollbars(child);
    }

    [System.Runtime.InteropServices.DllImport("uxtheme.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int SetWindowTheme(IntPtr window, string? app, string? id);

    private static Button Careful(Button button)
    {
        button.FlatAppearance.BorderSize = 1;
        button.FlatAppearance.BorderColor = Color.FromArgb(185, 28, 28);
        return button;
    }

    private static DataGridView Grid(int height, params (string Title, int Width)[] columns)
    {
        var grid = new DataGridView
        {
            Width = ContentWidth, Height = height, ReadOnly = true, RowHeadersVisible = false,
            AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect, BorderStyle = BorderStyle.None,
            BackgroundColor = Card, GridColor = Line, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, EnableHeadersVisualStyles = false,
            ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None,
            CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
        };
        grid.DefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = Card, ForeColor = Ink, SelectionBackColor = Line, SelectionForeColor = Ink,
        };
        grid.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = Line, ForeColor = Muted, SelectionBackColor = Line,
        };
        foreach (var (title, width) in columns)
            grid.Columns.Add(new DataGridViewTextBoxColumn
            {
                HeaderText = title, FillWeight = width, SortMode = DataGridViewColumnSortMode.NotSortable,
            });
        return grid;
    }

    private static ComboBox Choice(params string[] items)
    {
        var box = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList, Width = 260, FlatStyle = FlatStyle.Flat,
            BackColor = Card, ForeColor = Ink,
        };
        box.Items.AddRange(items);
        return box;
    }

    private static Button ActionButton(string text, Color color)
    {
        var button = new Button { Text = text, Width = ContentWidth, Height = 32, Margin = new Padding(0, 10, 0, 0) };
        Style(button, color);
        return button;
    }

    private static Label Text(string text, float size, Color color, FontStyle style = FontStyle.Regular) => new()
    {
        Text = text, AutoSize = true, MaximumSize = new Size(ContentWidth, 0),
        ForeColor = color, Font = new Font("Segoe UI", size, style), Margin = new Padding(0, 2, 0, 2),
    };

    private static Label Heading(string text)
    {
        var label = Text(text.ToUpperInvariant(), 8.5f, Muted, FontStyle.Bold);
        label.Margin = new Padding(0, 14, 0, 4);
        return label;
    }

    private static void Style(Button b, Color color)
    {
        b.FlatStyle = FlatStyle.Flat;
        b.FlatAppearance.BorderSize = 0;
        b.BackColor = color;
        b.ForeColor = Color.White;
        b.Cursor = Cursors.Hand;
    }
}
