import { Link } from 'react-router-dom'
import Brand from '../components/Brand'

export default function Help() {
  return (
    <div className="min-h-screen">
      {/* Nav */}
      <nav className="border-b border-border">
        <div className="max-w-5xl mx-auto px-4 h-14 flex items-center justify-between">
          <Link to="/"><Brand /></Link>
          <Link to="/auth" className="btn-primary text-sm">Connect</Link>
        </div>
      </nav>

      <div className="max-w-3xl mx-auto px-4 py-12">
        <h1 className="text-2xl font-semibold text-white mb-2">Setup guide</h1>
        <p className="text-zinc-400 mb-10">
          Get your Windows PC ready for remote access in about 10 minutes.
        </p>

        <div className="space-y-8">
          <Section step={1} title="Install .NET 8 Runtime">
            <p>Download and install the .NET 8 Desktop Runtime from Microsoft:</p>
            <Code>winget install Microsoft.DotNet.DesktopRuntime.8</Code>
            <p>Or download the installer from <em>dotnet.microsoft.com/download/dotnet/8.0</em>.</p>
          </Section>

          <Section step={2} title="Install the Host Agent">
            <p>Download the latest <strong>DhurtaHost.exe</strong> from the Releases page on GitHub.</p>
            <p>Run it — a tray icon appears in the system tray (bottom-right of the taskbar). On first launch, the agent starts Kestrel on <code className="text-xs font-mono bg-surface-2 px-1.5 py-0.5 rounded">127.0.0.1:8765</code>.</p>
          </Section>

          <Section step={3} title="Install cloudflared">
            <p>The host agent uses Cloudflare Tunnel to expose the signaling server without opening any ports on your router.</p>
            <Code>winget install Cloudflare.cloudflared</Code>
            <p>The Host Agent automatically starts a quick tunnel on launch. The tunnel URL and a QR code for it appear in the Dhurta Host window on your PC.</p>
            <div className="card border-amber-500/20 bg-amber-500/5 mt-3">
              <p className="text-xs text-amber-300">
                <strong>Named tunnel (optional, recommended)</strong> — a quick tunnel URL changes every restart.
                To get a stable URL, create a named Cloudflare Tunnel and place
                <code className="mx-1 font-mono bg-surface-2 px-1 py-0.5 rounded">config.yml</code>
                at <code className="font-mono bg-surface-2 px-1 py-0.5 rounded">%APPDATA%\DhurtaHost\tunnel\config.yml</code>.
                See the <em>cloudflare-setup.md</em> doc in the repository for full instructions.
              </p>
            </div>
          </Section>

          <Section step={4} title="First-time setup in the browser">
            <p>Open this web app and either tap <strong>Scan QR code</strong> or paste your tunnel URL, then click <strong>Connect</strong>.</p>
            <p>Because it's your first connection, you'll be prompted to create an owner account. Choose a strong password (12+ characters).</p>
          </Section>

          <Section step={5} title="Access keys (optional)">
            <p>For quick access from other devices without entering a password:</p>
            <ol className="list-decimal list-inside space-y-1 text-zinc-400">
              <li>Sign in with your password</li>
              <li>Go to <strong>Settings → Access Keys</strong></li>
              <li>Click <strong>Generate key</strong> — copy it immediately, it won't be shown again</li>
              <li>On the next device, paste the key on the auth screen</li>
            </ol>
          </Section>

          <Section step={6} title="Autostart on login (optional)">
            <p>To have the Host Agent start automatically with Windows:</p>
            <Code>
              {`# Run in PowerShell
$target = "$env:APPDATA\\Microsoft\\Windows\\Start Menu\\Programs\\Startup\\DhurtaHost.lnk"
$wsh = New-Object -ComObject WScript.Shell
$sc = $wsh.CreateShortcut($target)
$sc.TargetPath = "C:\\path\\to\\DhurtaHost.exe"
$sc.Save()`}
            </Code>
            <p>Replace the path with wherever you saved DhurtaHost.exe.</p>
          </Section>
        </div>

        {/* Security section */}
        <div className="mt-12">
          <h2 className="text-lg font-semibold text-white mb-4">Security model</h2>
          <div className="card space-y-3 text-sm text-zinc-400">
            <p>
              <strong className="text-zinc-200">What passes through Cloudflare.</strong>{' '}
              The whole session goes through your Cloudflare Tunnel. Screen, keyboard, mouse, clipboard, chat and files are
              encrypted end to end with a key from your QR code or copied link, which Cloudflare never receives.
              Your sign-in itself (password or access key) is not covered, and Cloudflare can technically read it.
            </p>
            <p>
              <strong className="text-zinc-200">Camera and microphone.</strong>{' '}
              Off until you set a separate camera password on the PC, under Security. While somebody watches, the PC shows a
              red notice with a Stop button. Only use it where the people around the PC know about it.
            </p>
            <p>
              <strong className="text-zinc-200">Finding your PC after a restart.</strong>{' '}
              Your link changes when the PC restarts. In Dhurta Host under Settings you can let paired devices look up the
              new one (an encrypted, signed note on ntfy.sh), or have your own Telegram bot message it to you. If you allow it, the bot also takes
              commands (restart, disconnect, lock and more) after a code from your authenticator app. Both are off
              until you turn them on. After turning on the lookup, sign in once from each device. The PC comes online only
              after someone has signed in to Windows.
            </p>
            <p>
              <strong className="text-zinc-200">Using Dhurta Host from your device.</strong>{' '}
              Off until you set a password for it at the PC, under Security. After entering it under "PC app" in a session,
              you can click in Dhurta Host's window and restart it. Whoever knows that password can change every setting.
            </p>
            <p>
              <strong className="text-zinc-200">Lock screen and admin prompts.</strong>{' '}
              Off unless you turn it on at the PC, under Security in Dhurta Host. It adds a helper with full system rights,
              so a connected device can unlock the PC and approve admin prompts. A harmful program already on the PC could
              use it too, so leave it off if you don't need it.
            </p>
            <p>
              <strong className="text-zinc-200">Auth-first WebSocket.</strong>{' '}
              Every WebSocket connection must present a valid JWT within 8 seconds or it is closed.
              The JWT is a 15-minute access token. Refresh tokens live 7 days and are stored as SHA-256 hashes.
            </p>
            <p>
              <strong className="text-zinc-200">PBKDF2-SHA256 password hashing.</strong>{' '}
              600,000 iterations, 16-byte random salt. Timing-safe comparison.
            </p>
            <p>
              <strong className="text-zinc-200">Rate limiting.</strong>{' '}
              5 failed authentication attempts → 15-minute IP lockout. Respects{' '}
              <code className="text-xs font-mono bg-surface-2 px-1 py-0.5 rounded">CF-Connecting-IP</code>{' '}
              so the real client IP is locked, not Cloudflare's.
            </p>
            <p>
              <strong className="text-zinc-200">No ports exposed.</strong>{' '}
              Kestrel listens on <code className="text-xs font-mono bg-surface-2 px-1 py-0.5 rounded">127.0.0.1:8765</code> only.
              All public access goes through Cloudflare Tunnel's outbound connection from your PC — your router firewall is never touched.
            </p>
            <p>
              <strong className="text-zinc-200">Typed message protocol.</strong>{' '}
              The WebSocket only accepts a fixed set of typed message enums (MouseMove, KeyDown, etc.).
              No shell execution or arbitrary command injection is possible.
            </p>
          </div>
        </div>

        {/* FAQ */}
        <div className="mt-12">
          <h2 className="text-lg font-semibold text-white mb-4">FAQ</h2>
          <div className="space-y-4">
            <Faq q="The tunnel URL changes every time I restart — how do I get a stable URL?">
              Create a named Cloudflare Tunnel. Follow the cloudflare-setup.md guide in the repository.
              A named tunnel gives you a permanent hostname under your Cloudflare account (free plan works).
            </Faq>
                        <Faq q="Can someone intercept my session via Cloudflare?">
              Cloudflare carries the connection, including keyboard, mouse and clipboard messages, and can technically read them.
              The screen, mouse, keyboard, clipboard, chat and files are encrypted end to end with a key from your QR code or copied link, which Cloudflare never receives. Your sign-in itself (password or access key) is not covered and passes through the tunnel.
            </Faq>
            <Faq q="What happens if the tunnel goes down mid-session?">
              The browser's signaling WebSocket will disconnect. The WebSocket client retries with exponential
              backoff (up to 8 attempts).
            </Faq>
          </div>
        </div>
      </div>
    </div>
  )
}

function Section({ step, title, children }: { step: number; title: string; children: React.ReactNode }) {
  return (
    <div>
      <div className="flex items-center gap-3 mb-3">
        <span className="flex-shrink-0 w-6 h-6 rounded-full bg-pink-600 flex items-center justify-center text-xs font-semibold text-white">
          {step}
        </span>
        <h2 className="text-base font-semibold text-white">{title}</h2>
      </div>
      <div className="ml-9 space-y-2 text-sm text-zinc-400 leading-relaxed">
        {children}
      </div>
    </div>
  )
}

function Code({ children }: { children: React.ReactNode }) {
  return (
    <pre className="bg-surface-1 border border-border rounded-lg px-4 py-3 text-xs font-mono text-zinc-200 overflow-x-auto whitespace-pre-wrap">
      {children}
    </pre>
  )
}

function Faq({ q, children }: { q: string; children: React.ReactNode }) {
  return (
    <div className="card">
      <h3 className="text-sm font-semibold text-white mb-1.5">{q}</h3>
      <p className="text-sm text-zinc-400 leading-relaxed">{children}</p>
    </div>
  )
}
