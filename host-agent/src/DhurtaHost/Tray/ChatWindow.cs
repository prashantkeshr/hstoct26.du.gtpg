namespace DhurtaHost.Tray;

/// <summary>A small message window for one connected device. Nothing is saved.</summary>
internal sealed class ChatWindow : Form
{
    private readonly TextBox _log = new() { Multiline = true, ReadOnly = true, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.None };
    private readonly TextBox _input = new() { Dock = DockStyle.Fill, MaxLength = 2000, BorderStyle = BorderStyle.FixedSingle };

    public ChatWindow(string device, Action<string> send)
    {
        Text = "Dhurta Host: chat with " + device;
        Icon = MainForm.AppIcon(new Size(48, 48));
        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(360, 320);
        Font = new Font("Segoe UI", 9.5f);
        BackColor = Color.FromArgb(15, 15, 18);
        ForeColor = _log.ForeColor = _input.ForeColor = Color.FromArgb(244, 244, 245);
        _log.BackColor = _input.BackColor = Color.FromArgb(27, 27, 31);
        TopMost = true;

        var button = new Button { Text = "Send", Dock = DockStyle.Right, Width = 70, FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(219, 39, 119) };
        var row = new Panel { Dock = DockStyle.Bottom, Height = 30 };
        row.Controls.Add(_input);
        row.Controls.Add(button);
        Controls.Add(_log);
        Controls.Add(row);
        AcceptButton = button;
        button.Click += (_, _) =>
        {
            var text = _input.Text.Trim();
            if (text.Length == 0) return;
            send(text);
            Add("You", text);
            _input.Clear();
        };
    }

    public void Add(string from, string text) =>
        _log.AppendText($"{DateTime.Now:HH:mm}  {from}: {text.ReplaceLineEndings(" ")}{Environment.NewLine}");
}
