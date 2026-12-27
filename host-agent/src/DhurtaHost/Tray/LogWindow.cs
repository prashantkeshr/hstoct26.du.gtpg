using DhurtaHost.Services;

namespace DhurtaHost.Tray;

/// <summary>Shows the app's log as it grows.</summary>
internal sealed class LogWindow : Form
{
    private static readonly Color Back = Color.FromArgb(15, 15, 18);
    private static readonly Color Card = Color.FromArgb(27, 27, 31);
    private static readonly Color Ink = Color.FromArgb(244, 244, 245);
    private static readonly int[] Sizes = [1, 5, 20, 50];

    private readonly TextBox _text = new()
    {
        Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false, Dock = DockStyle.Fill,
        BorderStyle = BorderStyle.None, BackColor = Back, ForeColor = Ink, Font = new Font("Consolas", 9f), MaxLength = int.MaxValue,
    };
    private readonly CheckBox _problems = new() { Text = "Problems only", AutoSize = true, ForeColor = Ink, Margin = new Padding(3, 8, 12, 3) };
    private readonly System.Windows.Forms.Timer _refresh = new() { Interval = 2000 };

    public LogWindow(int megabytes, Action<int> keep)
    {
        Text = "Dhurta Host: app log";
        Icon = MainForm.AppIcon(new Size(48, 48));
        BackColor = Back;
        Font = new Font("Segoe UI", 9.5f);
        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;
        Size = new Size(820, 520);
        MinimumSize = new Size(560, 300);
        StartPosition = FormStartPosition.CenterScreen;

        var size = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 130, Margin = new Padding(3, 5, 12, 3) };
        foreach (var mb in Sizes) size.Items.Add($"Keep {mb} MB");
        size.SelectedIndex = Math.Max(0, Array.IndexOf(Sizes, megabytes));
        size.SelectedIndexChanged += (_, _) => { keep(Sizes[size.SelectedIndex]); Show(force: true); };
        _problems.CheckedChanged += (_, _) => Show(force: true);

        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, BackColor = Card, Padding = new Padding(6) };
        bar.Controls.AddRange([
            size, _problems,
            Action("Copy all", () => { if (_text.TextLength > 0) Clipboard.SetText(_text.Text); }),
            Action("Open folder", () =>
            {
                Directory.CreateDirectory(AppLog.Folder);
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(AppLog.Folder) { UseShellExecute = true });
            }),
            Action("Clear", () =>
            {
                if (!SecurityDialogs.Confirm(this, "Delete the app log?")) return;
                AppLog.Clear();
                Show(force: true);
            }),
        ]);
        Controls.Add(_text);
        Controls.Add(bar);

        _refresh.Tick += (_, _) => Show(force: false);
        _refresh.Start();
        Shown += (_, _) => Show(force: true);
    }

    private static Button Action(string text, Action click)
    {
        var button = new Button { Text = text, AutoSize = true, FlatStyle = FlatStyle.Flat, ForeColor = Ink, BackColor = Back, Padding = new Padding(8, 2, 8, 2) };
        button.FlatAppearance.BorderSize = 0;
        button.Click += (_, _) => click();
        return button;
    }

    private void Show(bool force)
    {
        // Left alone while the reader has something selected
        if (!force && _text.SelectionLength > 0) return;
        var all = AppLog.Read();
        if (_problems.Checked)
            all = string.Join(Environment.NewLine, all.Split('\n').Select(l => l.TrimEnd('\r'))
                .Where(l => l.Contains(" WARN ") || l.Contains(" ERR ")));
        if (!force && all == _text.Text) return;
        _text.Text = all;
        _text.SelectionStart = _text.TextLength;
        _text.ScrollToCaret();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _refresh.Dispose();
        base.Dispose(disposing);
    }
}
