<p align="center"><img src="web/public/brand/mark.png" width="96" alt="Dhurta Host"></p>

# Dhurta Host

[Website](https://host.dhurta.com/) · [Download](https://host.dhurta.com/download) · [Setup guide](https://host.dhurta.com/help) · [Dhurta](https://dhurta.com) · [Report a problem](https://github.com/prashantkeshr/hstoct26.du.gtpg/issues/new)

Browser-based Windows remote desktop. Self-hosted, zero infrastructure cost, no paid services.

## How it works

```
Browser  ──▶  Cloudflare Tunnel  ──▶  Windows PC
        (screen, input, clipboard, chat and files are encrypted end to end)
```

- **Host Agent** (C# .NET 8) runs on your Windows PC, captures the screen, injects input
- **Kestrel** listens on `127.0.0.1:8765` only — never exposed directly to the internet  
- **Cloudflare Tunnel** (`cloudflared`) creates an outbound tunnel that carries the whole session  
- **End-to-end encryption** (AES-256-GCM) uses a key from the QR code or copied link; the sign-in itself is not covered  
- **Web frontend** (React + Vite + TypeScript) is hosted on GitHub Pages

## Stack

| Layer | Technology |
|---|---|
| Host Agent | C# .NET 8, ASP.NET Core Kestrel, WinForms tray |
| Screen capture | Windows.Graphics.Capture API, DXGI fallback *(Phase 2)* |
| Input injection | Win32 `SendInput` *(Phase 2)* |
| Tunnel | Cloudflare Tunnel (free) |
| Frontend | React 19, Vite 6, TypeScript, Tailwind CSS, Zustand |
| Auth | PBKDF2-SHA256, JWT HS256, access keys (base32) |
| Storage | SQLite (WAL mode) |

## Security

- Auth required before WebSocket opens; JWT validated within 8 s or connection closed
- PBKDF2-SHA256 password hashing (600,000 iterations)
- Clipboard text moves only on an explicit paste or Copy click, and is not logged
- Rate-limited: 5 failed attempts → 15-min IP lockout
- Typed WebSocket message protocol — no shell execution possible
- CORS restricted to `host.dhurta.com` + `localhost:5173`
- Session tokens stored in `sessionStorage` (cleared on tab close)

See [`docs/security.md`](docs/security.md) for full details.

## Phase status

| Phase | Description | Status |
|---|---|---|
| 1 | Auth, signaling, access keys, tray | ✅ Complete |
| 2 | Screen streaming (JPEG frames) | Implemented |
| 3 | Direct peer-to-peer link | Removed: it never connected |
| 4 | Input forwarding | Implemented |
| 5 | Reconnect | Implemented |
| 6 | Installer (Inno Setup) | Implemented |
| 7 | Clipboard sync (text) | Implemented |

"Implemented" means the code is in place; a full remote session has not yet been verified.

## Quick start

### Host Agent

```powershell
cd host-agent/src/DhurtaHost
dotnet run
```

The agent starts Kestrel on port 8765, launches a Cloudflare Quick Tunnel, and shows the URL in a tray balloon tip.

### Web frontend (dev)

```bash
cd web
npm install
npm run dev        # http://localhost:5173
```

## Repository layout

```
dhurta-host/
├── host-agent/src/DhurtaHost/   # C# .NET 8 host agent
├── web/                         # React + Vite frontend
├── infrastructure/
│   ├── cloudflared/             # Named tunnel config template
│   └── coturn/                  # TURN relay config template
├── docs/
│   ├── security.md
│   ├── setup-windows.md
│   └── cloudflare-setup.md
└── .github/workflows/
    └── deploy-web.yml           # GitHub Pages deploy
```

## License

MIT
