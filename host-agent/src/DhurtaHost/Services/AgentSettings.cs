using Microsoft.Win32;

namespace DhurtaHost.Services;

/// <summary>User preferences, cached in memory and persisted in the config table.</summary>
public sealed class AgentSettings
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue = "DhurtaHost";

    private readonly DatabaseService _db;
    private volatile bool _remoteAccess = true;
    private volatile bool _allowInput = true;
    private volatile bool _allowClipboard = true;
    private volatile bool _notifyOnConnect = true;
    private volatile bool _recordHistory = true;
    private volatile bool _keepAwake = true;
    private volatile bool _allowAudio;
    private volatile bool _allowFiles;
    private volatile bool _askBeforeConnect = true;
    private volatile bool _checkUpdates = true;
    private volatile bool _sendVideo = true;
    private volatile bool _requireEncryption = true;
    private volatile bool _secureControl;
    private volatile int _historyDays = 30;
    private volatile int _quality = 1;

    public AgentSettings(DatabaseService db) => _db = db;

    public void Load()
    {
        _remoteAccess = _db.GetConfig("remote_access") != "0";
        _allowInput = _db.GetConfig("allow_input") != "0";
        _allowClipboard = _db.GetConfig("allow_clipboard") != "0";
        _notifyOnConnect = _db.GetConfig("notify_on_connect") != "0";
        _recordHistory = _db.GetConfig("record_history") != "0";
        _keepAwake = _db.GetConfig("keep_awake") != "0";
        // Sound and files stay off until the owner turns them on
        _allowAudio = _db.GetConfig("allow_audio") == "1";
        _allowFiles = _db.GetConfig("allow_files") == "1";
        _askBeforeConnect = _db.GetConfig("ask_before_connect") != "0";
        _checkUpdates = _db.GetConfig("check_updates") != "0";
        _sendVideo = _db.GetConfig("send_video") != "0";
        _requireEncryption = _db.GetConfig("require_encryption") != "0";
        _secureControl = _db.GetConfig("secure_control") == "1";
        if (int.TryParse(_db.GetConfig("history_days"), out var days)) _historyDays = Math.Clamp(days, 1, 365);
        if (int.TryParse(_db.GetConfig("quality"), out var quality)) _quality = Math.Clamp(quality, 0, 2);
    }

    public bool RemoteAccess
    {
        get => _remoteAccess;
        set { _remoteAccess = value; Save("remote_access", value); }
    }

    public bool RequireEncryption
    {
        get => _requireEncryption;
        set { _requireEncryption = value; Save("require_encryption", value); }
    }

    public bool SecureControl
    {
        get => _secureControl;
        set { _secureControl = value; Save("secure_control", value); }
    }

    /// <summary>Off, automatic below 20% battery, or always. Automatic unless changed.</summary>
    public int PowerMode
    {
        get => int.TryParse(_db.GetConfig("power_mode"), out var mode) ? Math.Clamp(mode, 0, 2) : Saver.Automatic;
        set => _db.SetConfig("power_mode", value.ToString());
    }

    /// <summary>Lets a connected device or Telegram restart the PC. Off until turned on.</summary>
    public bool RemoteRestart
    {
        get => _db.GetConfig("remote_restart") == "1";
        set => Save("remote_restart", value);
    }

    public bool LowData
    {
        get => _db.GetConfig("low_data") == "1";
        set => Save("low_data", value);
    }

    /// <summary>Set while saving power or data: the lightest picture, whatever was chosen.</summary>
    public volatile bool Light;

    /// <summary>How much of the app log is kept, in MB.</summary>
    public int LogMegabytes
    {
        get => int.TryParse(_db.GetConfig("log_mb"), out var mb) ? Math.Clamp(mb, 1, 50) : 5;
        set => _db.SetConfig("log_mb", value.ToString());
    }

    /// <summary>Open again if killed or crashed. On unless turned off.</summary>
    public bool ReopenIfClosed
    {
        get => _db.GetConfig("reopen") != "0";
        set => Save("reopen", value);
    }

    /// <summary>Restart on its own after a failure. On unless turned off.</summary>
    public bool SelfRepair
    {
        get => _db.GetConfig("self_repair") != "0";
        set => Save("self_repair", value);
    }

    public bool AllowInput
    {
        get => _allowInput;
        set { _allowInput = value; Save("allow_input", value); }
    }

    public bool AllowClipboard
    {
        get => _allowClipboard;
        set { _allowClipboard = value; Save("allow_clipboard", value); }
    }

    public bool NotifyOnConnect
    {
        get => _notifyOnConnect;
        set { _notifyOnConnect = value; Save("notify_on_connect", value); }
    }

    public bool RecordHistory
    {
        get => _recordHistory;
        set { _recordHistory = value; Save("record_history", value); }
    }

    public bool KeepAwake
    {
        get => _keepAwake;
        set { _keepAwake = value; Save("keep_awake", value); }
    }

    public bool AllowAudio
    {
        get => _allowAudio;
        set { _allowAudio = value; Save("allow_audio", value); }
    }

    public bool AllowFiles
    {
        get => _allowFiles;
        set { _allowFiles = value; Save("allow_files", value); }
    }

    public bool AskBeforeConnect
    {
        get => _askBeforeConnect;
        set { _askBeforeConnect = value; Save("ask_before_connect", value); }
    }

    /// <summary>Video uses far less data than a stream of pictures. Applies to new connections.</summary>
    public bool SendVideo
    {
        get => _sendVideo;
        set { _sendVideo = value; Save("send_video", value); }
    }

    public int VideoBitrate => Light ? 700_000 : _quality switch { 0 => 2_500_000, 2 => 8_000_000, _ => 4_000_000 };

    /// <summary>A mode chosen on the viewing device; anything else means the quality set on the PC.</summary>
    public (int Fps, int Jpeg, int MaxWidth, int Bitrate) Profile(string? mode) => (Light ? "saver" : mode) switch
    {
        "sharp" => (15, 85, 2560, 9_000_000),
        "smooth" => (30, 55, 1280, 3_500_000),
        "saver" => (8, 40, 960, 700_000),
        _ => (CaptureProfile.Fps, CaptureProfile.Jpeg, CaptureProfile.MaxWidth, VideoBitrate),
    };

    public bool CheckUpdates
    {
        get => _checkUpdates;
        set { _checkUpdates = value; Save("check_updates", value); }
    }

    public int HistoryDays
    {
        get => _historyDays;
        set { _historyDays = value; _db.SetConfig("history_days", value.ToString()); }
    }

    /// <summary>0 smooth, 1 balanced, 2 sharp.</summary>
    public int Quality
    {
        get => _quality;
        set { _quality = value; _db.SetConfig("quality", value.ToString()); }
    }

    public (int Fps, int Jpeg, int MaxWidth) CaptureProfile =>
        Light ? (8, 40, 960) : _quality switch { 0 => (24, 55, 1280), 2 => (12, 82, 2560), _ => (20, 65, 1600) };

    public bool StartWithWindows
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(RunValue) is not null;
        }
        set
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value) key.SetValue(RunValue, $"\"{Environment.ProcessPath}\" --tray");
            else key.DeleteValue(RunValue, throwOnMissingValue: false);
        }
    }

    private void Save(string name, bool value) => _db.SetConfig(name, value ? "1" : "0");
}
