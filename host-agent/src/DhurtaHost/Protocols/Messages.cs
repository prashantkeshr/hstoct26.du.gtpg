using System.Text.Json;
using System.Text.Json.Serialization;

namespace DhurtaHost.Protocols;

// ── Inbound (browser → agent) ──────────────────────────────────────────────

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ClientMessageType
{
    Auth,
    MouseMove, MouseButton, MouseScroll,
    KeyDown, KeyUp,
    ClipboardGet, ClipboardSet,
    Ping, Disconnect,
    TextInput, FrameAck, Audio,
    Chat, SelectScreen, Recording, Mode,
    Hello, Typing, Camera, CameraAck, App, Admin, Guard, Lock
}

public sealed class ClientMessage
{
    [JsonPropertyName("type")] public ClientMessageType Type { get; set; }

    // Auth
    [JsonPropertyName("token")] public string? Token { get; set; }
    [JsonPropertyName("device")] public Dictionary<string, string>? Device { get; set; }
    [JsonPropertyName("trust")] public string? Trust { get; set; }     // set once this device was trusted

    // Mouse
    [JsonPropertyName("x")] public double X { get; set; }
    [JsonPropertyName("y")] public double Y { get; set; }
    [JsonPropertyName("button")] public string? Button { get; set; }    // "left"|"right"|"middle"
    [JsonPropertyName("down")] public bool Down { get; set; }           // true = press, false = release
    [JsonPropertyName("deltaX")] public double DeltaX { get; set; }
    [JsonPropertyName("deltaY")] public double DeltaY { get; set; }

    // Keyboard
    [JsonPropertyName("key")] public string? Key { get; set; }         // browser e.key value
    [JsonPropertyName("code")] public string? Code { get; set; }       // browser e.code value (physical position)
    [JsonPropertyName("keyCode")] public int KeyCode { get; set; }
    [JsonPropertyName("modifiers")] public string[]? Modifiers { get; set; }

    // Sent with Hello: this side's random number for the encryption keys
    [JsonPropertyName("nonce")] public string? Nonce { get; set; }

    // Sent with Auth by viewers that take binary frames and acknowledge them
    [JsonPropertyName("binary")] public bool Binary { get; set; }
    // Sent with Camera: the picture mode, and whether this viewer acknowledges each picture
    [JsonPropertyName("quality")] public string? Quality { get; set; }
    [JsonPropertyName("paced")] public bool Paced { get; set; }
    // Sent with Auth by viewers that can play H.264
    [JsonPropertyName("video")] public bool Video { get; set; }

    // Clipboard and typed text
    [JsonPropertyName("text")] public string? Text { get; set; }

}

// ── Outbound (agent → browser) ─────────────────────────────────────────────

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ServerMessageType
{
    AuthOk, AuthFail,
    ScreenInfo,
    Frame,                  // JPEG fallback (base64)
    ClipboardText,
    Pong, Error,
    Waiting,                // the person at the PC has not answered yet
    Chat, Hello, Typing, Camera, App, Admin, Guard, GuardPhoto
}

public static class ServerMessage
{
    private static readonly JsonSerializerOptions Opts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    public static string AuthOk(string sessionId, int w, int h, string? fileKey, bool viewOnly, string? trust, bool camera = false, string? find = null, bool app = false, bool admin = false) =>
        Serialize(new { type = ServerMessageType.AuthOk, admin, app, find, camera, sessionId, screenWidth = w, screenHeight = h, textInput = true, drawsCursor = true, audio = true, chat = true, modes = true, fileKey, viewOnly, trust });

    public static string Waiting() =>
        Serialize(new { type = ServerMessageType.Waiting });

    public static string AuthFail(string reason) =>
        Serialize(new { type = ServerMessageType.AuthFail, reason });

    public static string ScreenInfo(int w, int h, int screens = 1, int screen = -1) =>
        Serialize(new { type = ServerMessageType.ScreenInfo, screenWidth = w, screenHeight = h, screens, screen });

    public static string Chat(string text) =>
        Serialize(new { type = ServerMessageType.Chat, text });

    public static string Hello(string nonce) =>
        Serialize(new { type = ServerMessageType.Hello, nonce });

    public static string Camera(bool on, IReadOnlyList<string>? cameras = null, int current = 0) =>
        Serialize(new { type = ServerMessageType.Camera, on, cameras, current, paced = true });

    public static string App(bool unlocked, bool reboot = false) =>
        Serialize(new { type = ServerMessageType.App, unlocked, reboot });

    public static string Admin(bool unlocked, bool needed = false) =>
        Serialize(new { type = ServerMessageType.Admin, unlocked, needed });

    public static string Guard(Services.GuardSettings settings, IReadOnlyList<string> cameras, IReadOnlyList<Services.GuardEvent> events, string problem, bool telegram) =>
        Serialize(new { type = ServerMessageType.Guard, settings, cameras, events, problem, telegram });

    public static string GuardPhoto(string name, string data) =>
        Serialize(new { type = ServerMessageType.GuardPhoto, name, data });

    public static string Typing() =>
        Serialize(new { type = ServerMessageType.Typing });

    public static string Frame(string base64Jpeg) =>
        Serialize(new { type = ServerMessageType.Frame, data = base64Jpeg });

    public static string Pong() =>
        Serialize(new { type = ServerMessageType.Pong });

    public static string Error(string code, string message) =>
        Serialize(new { type = ServerMessageType.Error, code, message });

    public static string ClipboardText(string text) =>
        Serialize(new { type = ServerMessageType.ClipboardText, text });

    private static string Serialize(object obj) =>
        JsonSerializer.Serialize(obj, Opts);
}
