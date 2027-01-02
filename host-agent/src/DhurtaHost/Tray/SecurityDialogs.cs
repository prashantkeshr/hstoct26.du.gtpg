using System.Runtime.InteropServices;
using DhurtaHost.Services;
using QRCoder;

namespace DhurtaHost.Tray;

/// <summary>Drops clicks and keys sent by a connected device when they aim at Dhurta Host itself.</summary>
internal sealed class RemoteInputBlocker : IMessageFilter
{
    public bool PreFilterMessage(ref Message m) =>
        // Input from a device that gave the Dhurta Host password carries another mark and passes
        m.Msg is (>= 0x100 and <= 0x109) or (>= 0x200 and <= 0x20E) or (>= 0xA0 and <= 0xAD)
        && GetMessageExtraInfo() == InputService.RemoteTag;

    [DllImport("user32.dll")] private static extern IntPtr GetMessageExtraInfo();
}

internal static class SecurityDialogs
{
    private static readonly Color Back = Color.FromArgb(15, 15, 18);
    private static readonly Color Card = Color.FromArgb(27, 27, 31);
    private static readonly Color Ink = Color.FromArgb(244, 244, 245);
    private static readonly Color Muted = Color.FromArgb(161, 161, 170);
    private static readonly Color Accent = Color.FromArgb(219, 39, 119);

    // The lines worth reading before deciding
    private static readonly string[] Summary = ["First time", "Browser seen", "Signed in with", "Country", "Model", "Time zone"];

    /// <summary>Asks whether a waiting device may connect. Closes itself if the wait ends.</summary>
    public static Form Approval(ClientInfo client, Action<Approval> answer)
    {
        var (form, page) = Window("Allow this connection?");
        form.TopMost = true;
        var trust = new CheckBox { Text = "Don't ask again for this device", AutoSize = true, ForeColor = Ink };
        var answered = false;
        void Reply(ApprovalChoice choice)
        {
            answered = true;
            answer(new Approval(choice, trust.Checked && choice != ApprovalChoice.Reject));
            form.Close();
        }
        page.Controls.AddRange([
            Note($"{client.Device}\nIP address: {client.Ip}", Ink),
            Note(string.Join("\n", client.Details.Split('\n').Where(l => Summary.Any(l.StartsWith))), Ink),
            Note("It signed in with your password or an access key. Accept only if this is you or someone you asked to help.", Muted),
            trust,
            Button("Accept with control", Accent, () => Reply(ApprovalChoice.Full)),
            Button("Accept, view only", Card, () => Reply(ApprovalChoice.ViewOnly)),
            Button("Reject", Card, () => Reply(ApprovalChoice.Reject)),
        ]);
        // No default button: a stray Enter while typing must not accept anyone
        form.FormClosed += (_, _) => { if (!answered) answer(new Approval(ApprovalChoice.Reject)); };
        return form;
    }

    /// <summary>
    /// Yes or no. Not Windows' own message box: that one takes clicks from a connected device,
    /// because the app cannot filter them there.
    /// </summary>
    public static bool Confirm(IWin32Window owner, string question)
    {
        var (form, page) = Window("Please confirm");
        using var _ = form;
        page.Controls.AddRange([
            Note(question, Ink),
            Button("No", Card, () => form.DialogResult = DialogResult.No),
            Button("Yes", Accent, () => form.DialogResult = DialogResult.Yes),
        ]);
        return form.ShowDialog(owner) == DialogResult.Yes;
    }

    public static bool ChangePassword(IWin32Window owner, Action<string> save)
    {
        var (form, page) = Window("Change password");
        using var _ = form;
        var first = Field(password: true);
        var second = Field(password: true);
        var problem = Note("", Color.FromArgb(248, 113, 113));
        page.Controls.AddRange([
            Note("New password (at least 12 characters)", Ink), first,
            Note("Repeat it", Ink), second, problem,
            Button("Change password", Accent, () =>
            {
                if (first.Text.Length < 12) problem.Text = "Use at least 12 characters.";
                else if (first.Text != second.Text) problem.Text = "The two do not match.";
                else { save(first.Text); form.DialogResult = DialogResult.OK; }
            }),
            Note("Every device is signed out, trusted devices are forgotten and access keys are removed.", Muted),
        ]);
        return form.ShowDialog(owner) == DialogResult.OK;
    }

    public static bool CameraPassword(IWin32Window owner, Func<string, bool> isSignInPassword, Action<string> save) =>
        SeparatePassword(owner, "Camera password", "A separate password for camera and microphone (at least 8 characters)",
            "Whoever knows it, and can sign in, can see and hear around this PC.", isSignInPassword, save);

    /// <summary>Asked at the PC while Guard mode watches. <paramref name="check"/> says why a password is refused.</summary>
    public static bool GuardPassword(Func<string, string?> check)
    {
        var (form, page) = Window("Guard mode is on");
        using var _ = form;
        form.TopMost = true;
        var password = Field(password: true);
        var problem = Note("", Color.FromArgb(248, 113, 113));
        var go = Button("Continue", Accent, () =>
        {
            if (check(password.Text) is { } refusal) { problem.Text = refusal; password.Clear(); password.Focus(); }
            else form.DialogResult = DialogResult.OK;
        });
        page.Controls.AddRange([Note("Enter the camera password to stop or change it", Ink), password, problem, go]);
        form.AcceptButton = go as IButtonControl;
        form.Shown += (_, _) => { form.Activate(); password.Focus(); };
        return form.ShowDialog() == DialogResult.OK;
    }

    public static bool AppPassword(IWin32Window owner, Func<string, bool> isSignInPassword, Action<string> save) =>
        SeparatePassword(owner, "Dhurta Host password", "A password for using Dhurta Host itself from a connected device (at least 8 characters)",
            "Whoever knows it, and can sign in, can change every setting here, including passwords and protections.", isSignInPassword, save);

    public static bool AdminPassword(IWin32Window owner, Func<string, bool> isSignInPassword, Action<string> save) =>
        SeparatePassword(owner, "Admin password", "A password for admin programs, admin prompts and the lock screen (at least 8 characters)",
            "Whoever knows it, and can sign in, can approve anything on this PC. Without it you cannot type on the lock screen from another device.", isSignInPassword, save);

    private static bool SeparatePassword(IWin32Window owner, string title, string ask, string warning,
        Func<string, bool> isSignInPassword, Action<string> save)
    {
        var (form, page) = Window(title);
        using var _ = form;
        var first = Field(password: true);
        var second = Field(password: true);
        var problem = Note("", Color.FromArgb(248, 113, 113));
        page.Controls.AddRange([
            Note(ask, Ink), first,
            Note("Repeat it", Ink), second, problem,
            Button("Save", Accent, () =>
            {
                if (first.Text.Length < 8) problem.Text = "Use at least 8 characters.";
                else if (first.Text != second.Text) problem.Text = "The two do not match.";
                else if (isSignInPassword(first.Text)) problem.Text = "Use one that differs from your sign-in password.";
                else { save(first.Text); form.DialogResult = DialogResult.OK; }
            }),
            Note(warning, Muted),
        ]);
        return form.ShowDialog(owner) == DialogResult.OK;
    }

    public static bool Telegram(IWin32Window owner, Announcer announcer)
    {
        var (form, page) = Window("Telegram messages");
        using var _ = form;
        var token = Field(password: true);
        var chat = Field(password: false);
        chat.Text = announcer.TelegramChat;
        var note = Note("", Color.FromArgb(248, 113, 113));
        Button find = null!, save = null!;
        find = Button("Find my chat number", Card, async () =>
        {
            if (!Announcer.IsToken(token.Text.Trim())) { note.Text = "Paste the whole token BotFather gave you."; return; }
            find.Enabled = false;
            note.Text = "Asking Telegram…";
            var found = await announcer.FindChat(token.Text.Trim());
            if (form.IsDisposed) return;
            find.Enabled = true;
            if (found is null) { note.Text = "No message found. Open your bot, press Start, then try again."; return; }
            chat.Text = found.Value.Chat;
            note.Text = $"Found: {found.Value.Name}. Save only if that is you.";
        });
        save = Button("Send a test and save", Accent, async () =>
        {
            var (t, c) = (token.Text.Trim(), chat.Text.Trim());
            if (!Announcer.IsToken(t)) { note.Text = "Paste the whole token BotFather gave you."; return; }
            if (!Announcer.IsChat(c)) { note.Text = "The chat number is digits only."; return; }
            save.Enabled = false;
            note.Text = "Sending…";
            var problem = await announcer.Test(t, c);
            if (form.IsDisposed) return;
            save.Enabled = true;
            if (problem is not null) { note.Text = problem; return; }
            announcer.SetTelegram(t, c);
            form.DialogResult = DialogResult.OK;
        });
        page.Controls.AddRange([
            Note("1. In Telegram, open @BotFather, send /newbot and follow it.", Ink),
            Note("2. Paste the token it gives you:", Ink), token,
            Note("3. Open your new bot and press Start. Then:", Ink), find,
            Note("Chat number", Ink), chat, note, save,
            Note("The token is stored encrypted on this PC.", Muted),
        ]);
        return form.ShowDialog(owner) == DialogResult.OK;
    }

    /// <summary>Pairs an authenticator app, whose codes unlock commands sent to the bot.</summary>
    public static bool CommandCode(IWin32Window owner, Announcer announcer)
    {
        var (form, page) = Window("Commands from Telegram");
        using var _ = form;
        var secret = SecurityService.NewSecret();
        var uri = $"otpauth://totp/{Uri.EscapeDataString("Dhurta Telegram:" + Environment.MachineName)}?secret={secret}&issuer=Dhurta%20Telegram";
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(uri, QRCodeGenerator.ECCLevel.M);
        using var stream = new MemoryStream(new PngByteQRCode(data).GetGraphic(6));
        using var image = Image.FromStream(stream);
        var qr = new PictureBox { Size = new Size(200, 200), SizeMode = PictureBoxSizeMode.Zoom, Image = new Bitmap(image) };
        var minutes = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200 };
        minutes.Items.AddRange(["5 minutes", "10 minutes", "30 minutes"]);
        minutes.SelectedIndex = announcer.UnlockMinutes switch { 5 => 0, 30 => 2, _ => 1 };
        var code = Field(password: false);
        var problem = Note("", Color.FromArgb(248, 113, 113));
        page.Controls.AddRange([
            Note("1. In an authenticator app, scan this:", Ink), qr,
            Note($"Or type this key: {secret}", Muted),
            Note("2. After a code, the bot stays open for:", Ink), minutes,
            Note("3. Enter the 6-digit code the app shows now:", Ink), code, problem,
            Button("Turn commands on", Accent, () =>
            {
                if (announcer.EnableCommands(secret, code.Text.Trim(), minutes.SelectedIndex switch { 0 => 5, 2 => 30, _ => 10 }))
                    form.DialogResult = DialogResult.OK;
                else problem.Text = "That code is not right. Check the phone's clock and try again.";
            }),
        ]);
        return form.ShowDialog(owner) == DialogResult.OK;
    }

    public static void SetUpTwoFactor(IWin32Window owner, SecurityService security, string deviceName)
    {
        var (form, page) = Window("Turn on two-step sign-in");
        using var _ = form;
        var secret = SecurityService.NewSecret();
        var uri = $"otpauth://totp/{Uri.EscapeDataString("Dhurta Host:" + deviceName)}?secret={secret}&issuer=Dhurta%20Host";
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(uri, QRCodeGenerator.ECCLevel.M);
        using var stream = new MemoryStream(new PngByteQRCode(data).GetGraphic(6));
        using var image = Image.FromStream(stream);
        var qr = new PictureBox { Size = new Size(200, 200), SizeMode = PictureBoxSizeMode.Zoom, Image = new Bitmap(image) };
        var code = Field(password: false);
        var problem = Note("", Color.FromArgb(248, 113, 113));
        page.Controls.AddRange([
            Note("1. In an authenticator app (Google or Microsoft Authenticator, Aegis…), scan this:", Ink), qr,
            Note($"Or type this key: {secret}", Muted),
            Note("2. Enter the 6-digit code the app shows:", Ink), code, problem,
            Button("Turn on", Accent, () =>
            {
                if (security.Enable(secret, code.Text.Trim()) is not { } backups)
                {
                    problem.Text = "That code is not right. Check the phone's clock and try again.";
                    return;
                }
                page.Controls.Clear();
                var list = Field(password: false);
                (list.Multiline, list.ReadOnly, list.Height, list.Text) = (true, true, 170, string.Join(Environment.NewLine, backups));
                page.Controls.AddRange([
                    Note("Two-step sign-in is on.", Ink),
                    Note("Save these backup codes somewhere safe, not only on the phone. Each works once if the app is unavailable. They are not shown again.", Muted),
                    list,
                    Button("I have saved them", Accent, form.Close),
                ]);
            }),
        ]);
        form.ShowDialog(owner);
    }

    /// <summary>Returns the choices and whether to watch, or null when closed without choosing.</summary>
    public static GuardSettings? Guard(IWin32Window owner, GuardSettings now, IReadOnlyList<string> cameras, bool telegram)
    {
        var (form, page) = Window("Guard mode");
        using var _ = form;
        CheckBox Tick(string text, bool on) => new() { Text = text, AutoSize = true, Checked = on, ForeColor = Ink, MaximumSize = new Size(360, 0) };
        ComboBox Choice(string[] items, int selected)
        {
            var box = new ComboBox { Width = 360, DropDownStyle = ComboBoxStyle.DropDownList, BackColor = Card, ForeColor = Ink, FlatStyle = FlatStyle.Flat };
            box.Items.AddRange(items);
            box.SelectedIndex = Math.Max(0, selected);
            return box;
        }

        // A long list of choices scrolls on a small screen
        form.MaximumSize = new Size(form.LogicalToDeviceUnits(460), Screen.PrimaryScreen!.WorkingArea.Height - 40);
        form.AutoScroll = true;
        string[] watches = ["both", "video", "audio"];
        var watch = Choice(["Watch and listen", "Camera only (no sound)", "Microphone only (no camera)"],
            Array.IndexOf(watches, now.Watch.Length > 0 ? now.Watch : now.Noise ? "both" : "video"));
        page.Controls.Add(watch);
        page.Controls.Add(Note("Cameras", Ink));
        // With nothing chosen yet, the first camera is offered
        var boxes = cameras.Select((name, i) => Tick(name, now.Cameras.Contains(name) || (now.Cameras.Length == 0 && i == 0))).ToList();
        if (boxes.Count == 0) page.Controls.Add(Note("This PC has no camera.", Muted));
        else page.Controls.AddRange([.. boxes]);
        var movement = Tick("Report movement", now.Movement);
        var lights = Tick("Report a light switched on or off", now.Lights);
        string[] levels = ["low", "medium", "high"];
        var level = Choice(["Low: only big changes", "Medium", "High: small changes too"], Array.IndexOf(levels, now.Level));
        var soundLevel = Choice(["Low: only loud noises", "Medium", "High: quiet noises too"],
            Array.IndexOf(levels, now.SoundLevel.Length > 0 ? now.SoundLevel : now.Level));
        int[] minutes = [1, 5, 15, 30, 60];
        var quiet = Choice([.. minutes.Select(m => m == 1 ? "At most one alert a minute" : $"At most one alert in {m} minutes")], Array.IndexOf(minutes, now.QuietMinutes));
        int[] sizes = [50, 200, 500, 1000];
        var size = Choice([.. sizes.Select(m => $"Keep up to {m} MB of recordings")], Array.IndexOf(sizes, now.Megabytes));
        var photo = Tick("Send snapshots too", now.Photo);
        photo.Enabled = telegram;
        int[] lengths = [0, 5, 10, 20, 30];
        var clip = Choice([.. lengths.Select(l => l == 0 ? "No sound clips" : $"Record and send {l} second clips")],
            now.Clip ? Array.IndexOf(lengths, now.ClipSeconds) : 0);
        int[] films = [0, 5, 10, 20, 30];
        var film = Choice([.. films.Select(l => l == 0 ? "No videos" : $"Record and send {l} second videos")], Math.Max(0, Array.IndexOf(films, now.VideoSeconds)));
        string[] hours = [.. Enumerable.Range(0, 24).Select(h => $"{h:00}:00")];
        var from = Choice(hours, now.From);
        var until = Choice(hours, now.Until);
        from.Width = until.Width = 174;
        var between = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(3, 0, 0, 0) };
        from.Margin = new Padding(0, 0, 12, 0);
        until.Margin = new Padding(0);
        between.Controls.AddRange([from, until]);
        // What does not apply to the chosen way of watching is greyed out
        void Fit()
        {
            var sees = watch.SelectedIndex != 2;
            var hears = watch.SelectedIndex != 1;
            foreach (var box in boxes) box.Enabled = sees;
            movement.Enabled = lights.Enabled = level.Enabled = film.Enabled = sees;
            soundLevel.Enabled = clip.Enabled = hears;
        }
        watch.SelectedIndexChanged += (_, _) => Fit();
        Fit();
        var problem = Note("", Color.FromArgb(248, 113, 113));

        GuardSettings Chosen(bool on) => now with
        {
            On = on, Cameras = cameras.Where((_, i) => boxes[i].Checked).ToArray(), Noise = watch.SelectedIndex != 1,
            Watch = watches[watch.SelectedIndex], Movement = movement.Checked, Lights = lights.Checked,
            SoundLevel = levels[soundLevel.SelectedIndex], From = from.SelectedIndex, Until = until.SelectedIndex,
            VideoSeconds = films[film.SelectedIndex], ClipSeconds = clip.SelectedIndex > 0 ? lengths[clip.SelectedIndex] : now.ClipSeconds,
            Level = levels[level.SelectedIndex], QuietMinutes = minutes[quiet.SelectedIndex],
            Photo = photo.Checked, Clip = clip.SelectedIndex > 0, Megabytes = sizes[size.SelectedIndex],
        };
        GuardSettings? result = null;
        void Done(bool on) { result = Chosen(on); form.DialogResult = DialogResult.OK; }

        page.Controls.AddRange([
            movement, lights, film, Note("Movement sensitivity", Ink), level,
            Note("Noise sensitivity", Ink), soundLevel, clip,
            Note("Active from and until (the same time means all day)", Ink), between,
            Note("Alerts and saving", Ink), quiet, size, photo,
            Note(telegram ? "Alerts go to your Telegram, which keeps a copy of any snapshot, clip or video sent. Everything noticed is saved on this PC, alerted or not." : "Set up Telegram to get alerts on your phone. Without it, events are only listed.", Muted),
            problem,
            Button(now.On ? "Save and keep watching" : "Turn on (starts in 30 seconds)", Accent, () =>
            {
                var picks = boxes.Any(b => b.Checked);
                if (watch.SelectedIndex == 1 && !picks) problem.Text = "Choose a camera.";
                else if (watch.SelectedIndex == 1 && !movement.Checked && !lights.Checked) problem.Text = "Choose movement or lights to report.";
                else Done(true);
            }),
            Button(now.On ? "Turn Guard mode off" : "Save without turning on", Card, () => Done(false)),
            Note("A red notice stays on this screen while it watches. Recording other people may need their consent.", Muted),
        ]);
        form.ShowDialog(owner);
        return result;
    }

    private static (Form, FlowLayoutPanel) Window(string title)
    {
        var form = new Form
        {
            Text = "Dhurta Host: " + title, Icon = MainForm.AppIcon(new Size(48, 48)),
            AutoScaleDimensions = new SizeF(96f, 96f), AutoScaleMode = AutoScaleMode.Dpi,
            BackColor = Back, ForeColor = Ink, Font = new Font("Segoe UI", 9.5f),
            FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
            StartPosition = FormStartPosition.CenterScreen, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
        };
        var page = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Padding = new Padding(18),
        };
        form.Controls.Add(page);
        return (form, page);
    }

    private static Label Note(string text, Color color) => new()
    {
        Text = text, AutoSize = true, MaximumSize = new Size(360, 0), ForeColor = color, Margin = new Padding(0, 6, 0, 2),
    };

    private static TextBox Field(bool password) => new()
    {
        Width = 360, BackColor = Card, ForeColor = Ink, BorderStyle = BorderStyle.FixedSingle,
        UseSystemPasswordChar = password, Font = new Font("Consolas", 10f),
    };

    private static Button Button(string text, Color color, Action click)
    {
        var button = new Button
        {
            Text = text, Width = 360, Height = 34, FlatStyle = FlatStyle.Flat, BackColor = color,
            ForeColor = Color.White, Margin = new Padding(0, 10, 0, 0), Cursor = Cursors.Hand, TabStop = false,
        };
        button.FlatAppearance.BorderSize = 0;
        button.Click += (_, _) => click();
        return button;
    }
}
