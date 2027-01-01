using System.Net;
using DhurtaHost.Api;
using DhurtaHost.Handlers;
using DhurtaHost.Middleware;
using DhurtaHost.Secure;
using DhurtaHost.Services;
using DhurtaHost.Tray;

public partial class Program
{
    private const string ShowSignalName = "Local\\DhurtaHostShowWindow";

    [STAThread]
    static void Main(string[] args)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        // The parts with higher rights run before anything of the normal app is loaded
        switch (args.FirstOrDefault())
        {
            case "--keep-alive": KeepOpen.Check("Global\\DhurtaHostSingleInstance"); return;
            case "--service": SecureService.Run(); return;
            case "--helper":
                new SecureHelper(SecureHelper.PipeName, Environment.ProcessPath!, asSystem: true).Run(CancellationToken.None);
                return;
            case "--install-service": Environment.ExitCode = SecureService.Install(); return;
            case "--remove-service": Environment.ExitCode = SecureService.Remove(); return;
        }
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => Recover(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex) Recover(ex);
        };

        // A restart starts the new copy first; it waits here for the old one to be gone
        var after = Array.IndexOf(args, "--after");
        if (after >= 0 && after + 1 < args.Length && int.TryParse(args[after + 1], out var previous))
        {
            try { using var old = System.Diagnostics.Process.GetProcessById(previous); old.WaitForExit(20_000); }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { } // already gone
        }
        if (after >= 0) args = args.Where((_, i) => i != after && i != after + 1).ToArray();

        // Set on a copy that was started because the one before failed to start
        var retry = Array.IndexOf(args, "--retry");
        if (retry >= 0 && retry + 1 < args.Length && int.TryParse(args[retry + 1], out _attempt))
        {
            Thread.Sleep(TimeSpan.FromSeconds(10 * Math.Clamp(_attempt, 0, StartRetries))); // whatever was in the way may pass
            args = args.Where((_, i) => i != retry && i != retry + 1).ToArray();
        }

        // Enforce single instance — second launch shows tray hint and exits
        using var mutex = new Mutex(true, "Global\\DhurtaHostSingleInstance"
            // A copy under test, with its own data, may run beside the installed one
            + (Environment.GetEnvironmentVariable("DHURTA_DATA_DIR") is null ? "" : "-test"), out bool isNewInstance);
        if (!isNewInstance)
        {
            // A second start in the background (Windows and "Start with Windows" both doing it) stays quiet
            if (args.Contains("--tray")) return;
            if (EventWaitHandle.TryOpenExisting(ShowSignalName, out var running))
            {
                running.Set();
                running.Dispose();
                return;
            }
            MessageBox.Show(
                "Dhurta Host is already running." + Environment.NewLine +
                "Look for its icon in the system tray (notification area, bottom-right of your taskbar).",
                "Dhurta Host",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        try
        {
            // A copy that fails while starting must not be opened over and over
            KeepOpen.Closed();
            var cts = new CancellationTokenSource();

            var host = BuildWebHost(args.Where(a => a != "--tray").ToArray());

            host.Services.GetRequiredService<DatabaseService>().Initialize();
            var auth = host.Services.GetRequiredService<AuthService>();
            auth.Initialize();
            host.Services.GetRequiredService<DeviceService>().Initialize();
            var settings = host.Services.GetRequiredService<AgentSettings>();
            settings.Load();
            AppLog.SetLimit(settings.LogMegabytes * 1024L * 1024);
            AppLog.Write("INFO", "App", $"Dhurta Host {typeof(Program).Assembly.GetName().Version?.ToString(3)} starting on {Environment.OSVersion.VersionString}");

            var capture = host.Services.GetRequiredService<ScreenCaptureService>();
            var (fps, jpegQuality, maxWidth) = settings.CaptureProfile;
            capture.Configure(fps, jpegQuality, maxWidth);
            var secure = host.Services.GetRequiredService<SecureDesktop>();
            secure.Enabled = settings.SecureControl;
            capture.Start();
            host.Services.GetRequiredService<AccessLog>().Prune();

            host.StartAsync(cts.Token).GetAwaiter().GetResult();

            host.Services.GetRequiredService<Announcer>().Start();
            if (settings.RemoteAccess) host.Services.GetRequiredService<TunnelService>().Start();

            _running = host.Services.GetRequiredService<AgentSettings>();

            using var showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, ShowSignalName);
            var context = new TrayApplicationContext(
                host.Services, cts, showSignal, startHidden: args.Contains("--tray"));
            _started = true;
            Application.Run(context);

            cts.Cancel();
            host.Services.GetRequiredService<ScreenCaptureService>().Stop();
            host.Services.GetRequiredService<TunnelService>().Stop();
            host.StopAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            AppLog.Write("INFO", "App", "Dhurta Host stopped");
        }
        catch (Exception ex)
        {
            if (!_started && TryStartingAgain(ex)) Environment.Exit(1);
            ShowFatalError(ex);
        }
    }

    private const int StartRetries = 3;
    private static int _attempt, _showing;
    private static bool _started; // the window and tray icon are up

    // Retried before anything is shown: a pop-up nobody is there to close would leave the PC unreachable
    static bool TryStartingAgain(Exception ex)
    {
        if (_attempt >= StartRetries) return false;
        AppLog.Write("ERR", "App", $"Could not start (try {_attempt + 1} of {StartRetries + 1}): {ex}");
        try { StartAgain($" --retry {_attempt + 1}"); return true; }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }

    private static AgentSettings? _running; // set once everything is up
    private static int _startedAgain;

    /// <summary>Starts a fresh copy, which takes over when this one has gone.</summary>
    public static void StartAgain(string extra = "")
    {
        if (Interlocked.Exchange(ref _startedAgain, 1) != 0) return;
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!,
            $"--tray --after {Environment.ProcessId}{extra}") { UseShellExecute = false });
    }

    // A failure while running restarts the app, at most three times in ten minutes; otherwise it is shown
    static void Recover(Exception ex)
    {
        AppLog.Write("ERR", "App", ex.ToString());
        if (!_started && TryStartingAgain(ex)) Environment.Exit(1);
        try
        {
            if (_running is { SelfRepair: true })
            {
                var path = Path.Combine(DatabaseService.DataDirectory, "restarts.txt");
                var recent = File.Exists(path)
                    ? File.ReadAllLines(path).Where(l => DateTime.TryParse(l, null, System.Globalization.DateTimeStyles.RoundtripKind, out var at) && DateTime.UtcNow - at < TimeSpan.FromMinutes(10)).ToList()
                    : [];
                if (recent.Count < 3)
                {
                    File.WriteAllLines(path, recent.Append(DateTime.UtcNow.ToString("O")));
                    File.AppendAllText(Path.Combine(DatabaseService.DataDirectory, "startup-error.log"), $"[{DateTime.Now:O}] restarted after:{Environment.NewLine}{ex}{Environment.NewLine}");
                    StartAgain();
                    Environment.Exit(1);
                }
            }
        }
        // Whatever goes wrong while repairing, the first error must still be shown
        catch (Exception problem) { AppLog.Write("ERR", "App", "Could not restart: " + problem.Message); }
        ShowFatalError(ex);
    }

    static void ShowFatalError(Exception ex)
    {
        AppLog.Write("ERR", "App", ex.ToString());
        var logDir = DatabaseService.DataDirectory;
        Directory.CreateDirectory(logDir);
        var logPath = Path.Combine(logDir, "startup-error.log");
        try
        {
            File.AppendAllText(logPath,
                $"[{DateTime.Now:O}]{Environment.NewLine}{ex}{Environment.NewLine}{Environment.NewLine}");
        }
        catch { }

        // One at a time: a fault on a timer would otherwise stack a new box every second.
        // Nothing else is opened here, since whatever broke may break that too
        if (Interlocked.Exchange(ref _showing, 1) != 0) return;
        MessageBox.Show(
            $"Dhurta Host {(_running is null ? "failed to start" : "hit a problem")}:{Environment.NewLine}{Environment.NewLine}{ex.Message}" +
            $"{Environment.NewLine}{Environment.NewLine}Full error log:{Environment.NewLine}{logPath}",
            "Dhurta Host — Error",
            MessageBoxButtons.OK,
            MessageBoxIcon.Error);
        _showing = 0;
    }

    static IHost BuildWebHost(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);

        builder.Services.AddSingleton<DatabaseService>();
        builder.Services.AddSingleton<SecurityService>();
        builder.Services.AddSingleton<EncryptionKey>();
        builder.Services.AddSingleton<UpdateService>();
        builder.Services.AddSingleton<AuthService>();
        builder.Services.AddSingleton<DeviceService>();
        builder.Services.AddSingleton<ScreenCaptureService>();
        builder.Services.AddSingleton<InputService>();
        builder.Services.AddSingleton(_ => new SecureDesktop());
        builder.Services.AddSingleton<TunnelService>();
        builder.Services.AddSingleton<RateLimiterService>();
        builder.Services.AddSingleton<ClipboardService>();
        builder.Services.AddSingleton<AgentSettings>();
        builder.Services.AddSingleton<AccessLog>();
        builder.Services.AddSingleton<AudioService>();
        builder.Services.AddSingleton<MicrophoneService>();
        builder.Services.AddSingleton<GuardMicrophone>();
        builder.Services.AddSingleton<CameraService>();
        builder.Services.AddSingleton<CameraAccess>();
        builder.Services.AddSingleton<AppAccess>();
        builder.Services.AddSingleton<AdminAccess>();
        builder.Services.AddSingleton<GuardService>();
        builder.Services.AddSingleton<Announcer>();
        builder.Services.AddSingleton<ScreenRecorder>();
        builder.Services.AddSingleton<FileTransferService>();
        builder.Services.AddSingleton<DropTargetService>();
        builder.Services.AddSingleton<WebSocketHandler>();

        builder.Services.AddCors();
        builder.Services.AddLogging(l =>
        {
            l.AddConsole();
            l.AddProvider(new AppLogProvider());
            l.SetMinimumLevel(LogLevel.Information);
        });

        builder.WebHost.ConfigureKestrel(opts =>
        {
            opts.Listen(IPAddress.Loopback, builder.Configuration.GetValue("Port", 8765));
        });

        var app = builder.Build();

        app.Use(async (ctx, next) =>
        {
            ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
            ctx.Response.Headers["X-Frame-Options"] = "DENY";
            ctx.Response.Headers["Referrer-Policy"] = "no-referrer";
            ctx.Response.Headers["Cache-Control"] = "no-store";
            await next();
        });

        app.UseCors(policy =>
        {
            var frontendOrigin = app.Configuration["FrontendOrigin"]
                                 ?? "https://host.dhurta.com";
            policy.WithOrigins(frontendOrigin, "http://localhost:5173")
                  .AllowAnyHeader()
                  .WithMethods("GET", "POST", "PUT", "PATCH", "DELETE", "OPTIONS")
                  .AllowCredentials();
        });

        app.UseMiddleware<RateLimitMiddleware>();

        app.UseWebSockets(new WebSocketOptions
        {
            KeepAliveInterval = TimeSpan.FromSeconds(30),
        });

        app.Map("/ws", async ctx =>
        {
            if (!ctx.WebSockets.IsWebSocketRequest)
            {
                ctx.Response.StatusCode = 426;
                await ctx.Response.WriteAsJsonAsync(new { error = "WebSocket upgrade required" });
                return;
            }
            var ws = await ctx.WebSockets.AcceptWebSocketAsync();
            await ctx.RequestServices
                .GetRequiredService<WebSocketHandler>()
                .HandleAsync(ws, ClientInfo.From(ctx), ctx.RequestAborted);
        });

        app.MapGet("/api/health", () => Results.Ok(new
        {
            status = "ok",
            version = typeof(Program).Assembly.GetName().Version?.ToString(3) ?? "0.1.0",
            timestamp = DateTime.UtcNow,
        }));

        app.MapAuthEndpoints();
        app.MapDeviceEndpoints();
        app.MapFileEndpoints();

        return app;
    }
}
