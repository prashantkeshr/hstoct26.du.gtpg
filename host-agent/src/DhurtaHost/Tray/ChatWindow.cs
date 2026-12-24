using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using DhurtaHost.Services;

namespace DhurtaHost.Tray;

/// <summary>What the chat window can ask the app to do.</summary>
internal sealed record ChatActions(Action<string> Send, Action Typing, Action<string[]> ShareFiles, ScreenRecorder Recorder, Action<bool> Record, Action StopRecording);

/// <summary>Messages with one connected device. Nothing is kept unless "Save chat" is used.</summary>
internal sealed class ChatWindow : Form
{
    private static readonly Color Back = Color.FromArgb(15, 15, 18);
    private static readonly Color Card = Color.FromArgb(27, 27, 31);
    private static readonly Color Line = Color.FromArgb(46, 46, 51);
    private static readonly Color Ink = Color.FromArgb(244, 244, 245);
    private static readonly Color Muted = Color.FromArgb(161, 161, 170);
    private static readonly Color Accent = Color.FromArgb(219, 39, 119);
    private static readonly Color Good = Color.FromArgb(74, 222, 128);
    private static readonly Color Bad = Color.FromArgb(248, 113, 113);

    private readonly ChatActions _actions;
    private readonly string _device;
    private readonly List<string> _history = [];
    private readonly Label _status = new() { AutoSize = true, ForeColor = Good, Text = "● Connected" };
    private readonly Label _typing = new() { Dock = DockStyle.Fill, ForeColor = Muted, Font = new Font("Segoe UI", 8.5f, FontStyle.Italic) };
    private readonly FlowLayoutPanel _messages = new() { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, BackColor = Back, Padding = new Padding(8) };
    private readonly TextBox _input = new() { Dock = DockStyle.Fill, Multiline = true, AcceptsReturn = false, MaxLength = 2000, BorderStyle = BorderStyle.None, BackColor = Card, ForeColor = Ink };
    private readonly Button _send, _file, _record;
    private readonly FlowLayoutPanel _quick = new() { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true };
    private readonly System.Windows.Forms.Timer _tick = new() { Interval = 500 };
    private DateTime _typingUntil, _toldTyping;
    private bool _connected = true;

    public ChatWindow(string device, ChatActions actions)
    {
        _actions = actions;
        _device = device;
        SuspendLayout();
        Text = "Dhurta Host: chat with " + device;
        Icon = MainForm.AppIcon(new Size(48, 48));
        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(420, 560);
        MinimumSize = new Size(360, 420);
        Font = new Font("Segoe UI", 9.5f);
        BackColor = Back;
        ForeColor = Ink;
        StartPosition = FormStartPosition.CenterScreen;

        var name = new Label { AutoSize = true, Text = device, Font = new Font("Segoe UI", 11f, FontStyle.Bold), MaximumSize = new Size(270, 0) };
        var onTop = new CheckBox { Text = "Stay on top", AutoSize = true, ForeColor = Muted, Anchor = AnchorStyles.Top | AnchorStyles.Right };
        onTop.CheckedChanged += (_, _) => TopMost = onTop.Checked;
        var who = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, Margin = Padding.Empty };
        who.Controls.AddRange([name, _status]);
        var header = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, BackColor = Card, Padding = new Padding(10, 8, 10, 8), Margin = Padding.Empty };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.Controls.Add(who, 0, 0);
        header.Controls.Add(onTop, 1, 0);

        foreach (var text in new[] { "Hello, I can see you're connected.", "One moment, please.", "Done. Please check.", "I need to use the PC now." })
        {
            var chip = Flat(text, Card);
            chip.Font = new Font("Segoe UI", 8.5f);
            chip.Click += (_, _) => Say(text);
            _quick.Controls.Add(chip);
        }

        _send = Flat("Send", Accent);
        _send.Dock = DockStyle.Right;
        _send.AutoSize = false;
        _send.Width = 72;
        _send.Click += (_, _) => SendTyped();
        var box = new Panel { Dock = DockStyle.Fill, BackColor = Card, Padding = new Padding(8, 6, 6, 6) };
        box.Controls.Add(_input);
        box.Controls.Add(_send);
        _input.KeyDown += (_, e) =>
        {
            // Enter sends; Shift+Enter starts a new line
            if (e.KeyCode != Keys.Enter || e.Shift) return;
            e.SuppressKeyPress = true;
            SendTyped();
        };
        _input.TextChanged += (_, _) =>
        {
            if (_input.TextLength == 0 || DateTime.UtcNow - _toldTyping < TimeSpan.FromSeconds(2)) return;
            _toldTyping = DateTime.UtcNow;
            _actions.Typing();
        };

        _file = Flat("Send file…", Card);
        _file.Click += (_, _) =>
        {
            using var dialog = new OpenFileDialog { Multiselect = true, Title = $"Files {_device} may download" };
            if (dialog.ShowDialog(this) == DialogResult.OK) _actions.ShareFiles(dialog.FileNames);
        };
        _record = Flat("Record ▾", Card);
        var recordMenu = new ContextMenuStrip();
        recordMenu.Items.Add("Record the screen with PC sound", null, (_, _) => _actions.Record(true));
        recordMenu.Items.Add("Record the screen without sound", null, (_, _) => _actions.Record(false));
        recordMenu.Items.Add(new ToolStripSeparator());
        recordMenu.Items.Add("Open recordings folder", null, (_, _) => OpenRecordings());
        _record.Click += (_, _) =>
        {
            if (_actions.Recorder.Recording) _actions.StopRecording();
            else recordMenu.Show(_record, new Point(0, -recordMenu.Height));
        };
        var save = Flat("Save chat…", Card);
        save.Click += (_, _) => SaveChat();
        var clear = Flat("Clear", Card);
        clear.Click += (_, _) =>
        {
            _history.Clear();
            while (_messages.Controls.Count > 0) _messages.Controls[0].Dispose();
        };
        var tools = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true };
        tools.Controls.AddRange([_file, _record, save, clear]);

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (var (control, style) in new (Control, RowStyle)[]
        {
            (header, new RowStyle(SizeType.AutoSize)), (_messages, new RowStyle(SizeType.Percent, 100)),
            (_typing, new RowStyle(SizeType.Absolute, 20)), (_quick, new RowStyle(SizeType.AutoSize)),
            (box, new RowStyle(SizeType.Absolute, 64)), (tools, new RowStyle(SizeType.AutoSize)),
        })
        {
            layout.RowStyles.Add(style);
            layout.Controls.Add(control, 0, layout.RowStyles.Count - 1);
        }
        Controls.Add(layout);
        ResumeLayout(false);
        PerformLayout();

        _messages.ClientSizeChanged += (_, _) => { foreach (Bubble b in _messages.Controls) b.Fit(_messages.ClientSize.Width); };
        _tick.Tick += (_, _) => ShowState();
        _tick.Start();
        Disposed += (_, _) => _tick.Dispose();
    }

    /// <summary>A message from the device.</summary>
    public void Received(string text)
    {
        _typingUntil = default;
        Add(_device, text, mine: false);
        if (ContainsFocus) return;
        System.Media.SystemSounds.Asterisk.Play();
        var flash = new FlashInfo { Size = (uint)Marshal.SizeOf<FlashInfo>(), Window = Handle, Flags = 3 | 12, Count = 3 };
        FlashWindowEx(ref flash);
    }

    public void ShowTyping() { _typingUntil = DateTime.UtcNow.AddSeconds(3); ShowState(); }

    /// <summary>A line about something that happened, such as a shared file.</summary>
    public void Note(string text) => Add("", text, mine: false);

    public bool Connected
    {
        set
        {
            if (_connected == value) return;
            _connected = value;
            _status.Text = value ? "● Connected" : "● Disconnected";
            _status.ForeColor = value ? Good : Bad;
            _input.Enabled = _send.Enabled = _file.Enabled = _quick.Enabled = value;
            Note(value ? "Connected again" : "The device disconnected");
        }
    }

    private void ShowState()
    {
        _typing.Text = DateTime.UtcNow < _typingUntil ? $"{_device} is typing…" : "";
        var recorder = _actions.Recorder;
        _record.Text = recorder.Recording ? $"■ Stop {recorder.Elapsed:mm\\:ss}" : "Record ▾";
        _record.BackColor = recorder.Recording ? Color.FromArgb(185, 28, 28) : Card;
    }

    private void SendTyped()
    {
        var text = _input.Text.Trim();
        if (text.Length == 0 || !_connected) return;
        _input.Clear();
        Say(text);
    }

    private void Say(string text)
    {
        if (!_connected) return;
        _actions.Send(text);
        Add("You", text, mine: true);
    }

    private void Add(string from, string text, bool mine)
    {
        _history.Add(from.Length == 0 ? $"{DateTime.Now:HH:mm}  -- {text}" : $"{DateTime.Now:HH:mm}  {from}: {text}");
        var bubble = new Bubble(text, from.Length == 0 ? "" : $"{(mine ? "You" : from)} · {DateTime.Now:HH:mm}", mine,
            from.Length == 0 ? Back : mine ? Color.FromArgb(157, 23, 77) : Line, from.Length == 0 ? Muted : Ink);
        bubble.Fit(_messages.ClientSize.Width);
        _messages.Controls.Add(bubble);
        while (_messages.Controls.Count > 300) _messages.Controls[0].Dispose();
        _messages.ScrollControlIntoView(bubble);
    }

    private void SaveChat()
    {
        if (_history.Count == 0) return;
        using var dialog = new SaveFileDialog { Filter = "Text file|*.txt", FileName = $"chat-{DateTime.Now:yyyy-MM-dd-HH-mm}.txt" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try { File.WriteAllLines(dialog.FileName, _history); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Note("Could not save: " + ex.Message); }
    }

    private static void OpenRecordings()
    {
        Directory.CreateDirectory(ScreenRecorder.Folder);
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(ScreenRecorder.Folder) { UseShellExecute = true });
    }

    private static Button Flat(string text, Color color)
    {
        var button = new Button { Text = text, AutoSize = true, FlatStyle = FlatStyle.Flat, BackColor = color, ForeColor = Color.White, Cursor = Cursors.Hand };
        button.FlatAppearance.BorderSize = 0;
        return button;
    }

    /// <summary>One message: rounded, wrapped, right-aligned when it is ours. Right-click copies it.</summary>
    private sealed class Bubble : Control
    {
        private const TextFormatFlags Wrap = TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPrefix;
        private readonly string _text, _caption;
        private readonly bool _mine;
        private readonly Color _fill, _ink;
        private readonly Font _small = new("Segoe UI", 7.5f);
        private Rectangle _shape;

        public Bubble(string text, string caption, bool mine, Color fill, Color ink)
        {
            (_text, _caption, _mine, _fill, _ink) = (text, caption, mine, fill, ink);
            DoubleBuffered = true;
            Font = new Font("Segoe UI", 9.5f);
            Margin = new Padding(0, 2, 0, 2);
            var menu = new ContextMenuStrip();
            menu.Items.Add("Copy", null, (_, _) =>
            {
                try { Clipboard.SetText(_text); }
                catch (ExternalException) { /* another program holds the clipboard */ }
            });
            ContextMenuStrip = menu;
        }

        public void Fit(int available)
        {
            var pad = LogicalToDeviceUnits(9);
            var row = Math.Max(120, available - LogicalToDeviceUnits(22));
            var most = (int)(row * 0.82) - pad * 2;
            var body = TextRenderer.MeasureText(_text, Font, new Size(most, int.MaxValue), Wrap);
            var caption = _caption.Length == 0 ? Size.Empty : TextRenderer.MeasureText(_caption, _small);
            var width = Math.Min(most, Math.Max(body.Width, caption.Width)) + pad * 2;
            var height = body.Height + caption.Height + pad * 2 - LogicalToDeviceUnits(4);
            var left = _caption.Length == 0 ? (row - width) / 2 : _mine ? row - width : 0;
            _shape = new Rectangle(left, 0, width, height);
            Size = new Size(row, height);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var pad = LogicalToDeviceUnits(9);
            var round = LogicalToDeviceUnits(14);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var path = new GraphicsPath();
            var r = new Rectangle(_shape.X, _shape.Y, _shape.Width - 1, _shape.Height - 1);
            path.AddArc(r.X, r.Y, round, round, 180, 90);
            path.AddArc(r.Right - round, r.Y, round, round, 270, 90);
            path.AddArc(r.Right - round, r.Bottom - round, round, round, 0, 90);
            path.AddArc(r.X, r.Bottom - round, round, round, 90, 90);
            path.CloseFigure();
            using (var brush = new SolidBrush(_fill)) e.Graphics.FillPath(brush, path);

            var top = pad - LogicalToDeviceUnits(3);
            if (_caption.Length > 0)
            {
                TextRenderer.DrawText(e.Graphics, _caption, _small, new Point(_shape.X + pad, top), Muted);
                top += TextRenderer.MeasureText(_caption, _small).Height;
            }
            TextRenderer.DrawText(e.Graphics, _text, Font, new Rectangle(_shape.X + pad, top, _shape.Width - pad * 2, _shape.Height - top), _ink, Wrap);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { _small.Dispose(); Font.Dispose(); ContextMenuStrip?.Dispose(); }
            base.Dispose(disposing);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FlashInfo { public uint Size; public IntPtr Window; public uint Flags, Count, Timeout; }

    [DllImport("user32.dll")] private static extern bool FlashWindowEx(ref FlashInfo info);
}
