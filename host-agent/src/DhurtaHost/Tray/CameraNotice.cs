namespace DhurtaHost.Tray;

/// <summary>Stays on top while the camera and microphone are being watched, so people nearby can tell.</summary>
public sealed class CameraNotice : Form
{
    private readonly Label _who = new() { AutoSize = false, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(12, 0, 0, 0) };

    public event Action? StopRequested;

    public CameraNotice()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.FromArgb(153, 27, 27);
        ForeColor = Color.White;
        Font = new Font("Segoe UI", 9.5f);
        ClientSize = LogicalToDeviceUnits(new Size(380, 56));
        var stop = new Button { Text = "Stop", Dock = DockStyle.Right, Width = LogicalToDeviceUnits(80), FlatStyle = FlatStyle.Flat, BackColor = Color.White, ForeColor = Color.Black };
        stop.Click += (_, _) => StopRequested?.Invoke();
        Controls.Add(_who);
        Controls.Add(stop);
    }

    // Appears without taking the keyboard from whatever the person is doing
    protected override bool ShowWithoutActivation => true;

    public void ShowFor(string who) => ShowText($"● Camera and microphone are on\nWatched by {who}", 0);

    /// <param name="above">How many notices are already below this one.</param>
    public void ShowText(string text, int above)
    {
        _who.Text = text;
        var area = Screen.PrimaryScreen!.WorkingArea;
        Location = new Point(area.Right - Width - 16, area.Bottom - (Height + 16) * (above + 1));
        if (!Visible) Show();
    }
}
