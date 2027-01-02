import { Link } from 'react-router-dom'
import { SitePage } from '../components/Site'
import ToolButton from '../components/ToolButton'
import { Devices, GuardArt } from '../components/Art'

const MENU = [['keyboard', 'Keys'], ['full', 'Full'], ['chat', 'Chat'], ['sound', 'Sound'], ['camera', 'Camera'], ['record', 'Record'], ['files', 'Files'], ['lock', 'Lock'], ['power', 'End']] as const

const FEATURES = [
  ['Use your PC', [
    ['See and control', 'Your real Windows screen, with mouse, touch and an on-screen keyboard. Switch between monitors, or only watch.'],
    ['Admin prompts and lock screen', 'Answer them from your phone, after a separate password you set on the PC.'],
    ['Restart and lock', 'Restart the PC and have Dhurta Host come back, or lock it with one tap.'],
  ]],
  ['Move things across', [
    ['Files and clipboard', 'Send files both ways, and copy on one device to paste on the other.'],
    ['Chat, sound and recording', 'Message whoever is at the PC, hear its sound and record the session.'],
  ]],
  ['Watch over the room', [
    ['Camera and microphone', 'Look and listen through the PC, behind its own password.'],
    ['Guard mode', 'Notices movement, light or noise, saves photos, sound or video and alerts you on Telegram.'],
  ]],
  ['Stay in charge', [
    ['Who gets in', 'Authenticator codes, trusted devices, a record of every connection and a lockout for wrong passwords.'],
    ['Telegram', 'Get your PC’s new link, and lock or restart it with a message.'],
  ]],
] as const

const STEPS = [
  ['Install on your PC', 'Run the installer on the Windows PC you want to reach. Its window shows a link and a QR code.'],
  ['Open it from another device', 'Scan the QR code with your phone, or paste the link into the Connect page of any browser.'],
  ['Sign in and take over', 'The first time, create your account with the setup code shown on the PC.'],
] as const

export default function Landing() {
  return (
    <SitePage>
      <section className="py-16 text-center">
        <img src="/brand/mark.png" alt="Dhurta Host" width={128} height={128} className="mx-auto mb-4" />
        <p className="text-sm text-zinc-300 mb-4">Remote Access. Made <span className="brand-text font-semibold">Simple.</span></p>
        <div className="inline-flex items-center gap-2 text-xs font-medium text-pink-400 bg-pink-500/10 border border-pink-500/20 rounded-full px-3 py-1 mb-6">
          <span className="w-1.5 h-1.5 rounded-full bg-pink-400 animate-pulse" />
          Self-hosted — no paid services
        </div>
        <h1 className="text-4xl sm:text-5xl font-semibold text-white leading-tight mb-4">Your Windows PC,<br />from any browser</h1>
        <p className="text-lg text-zinc-400 max-w-xl mx-auto mb-10">
          Secure browser-based remote desktop. See your actual Windows screen, control the real mouse and keyboard, run your applications — from anywhere.
        </p>
        <div className="flex flex-wrap items-center justify-center gap-3">
          <Link to="/auth" className="btn-primary px-6 py-2.5 text-sm">Open session</Link>
          <Link to="/download" className="btn-secondary px-6 py-2.5 text-sm">Install Host Agent</Link>
        </div>
        <p className="text-sm text-zinc-500 mt-4">Runs on Windows 10 and 11, 64-bit. Control it from any modern browser.</p>
      </section>

      {/* A drawing of the live screen, with the real menu on it */}
      <div aria-hidden="true" inert className="max-w-2xl mx-auto mb-14 rounded-xl border border-border bg-surface-1 p-2 select-none">
        <div className="relative aspect-[4/3] sm:aspect-[16/10] rounded-lg overflow-hidden bg-gradient-to-br from-violet-950 via-surface-2 to-surface-0">
          <div className="absolute inset-x-0 top-2 flex justify-center">
            <div className="flex flex-wrap justify-center max-w-[92%] gap-0.5 rounded-lg bg-surface-1/90 border border-border p-1">
              {MENU.map(([icon, label]) => <ToolButton key={icon} icon={icon} label={label} tabIndex={-1} className={icon === 'power' ? '!text-red-400' : ''} />)}
            </div>
          </div>
          <div className="absolute left-[8%] right-[30%] bottom-[16%] h-[38%] rounded-md bg-surface-0/80 border border-border">
            <div className="h-5 border-b border-border" />
            <div className="p-3 space-y-2"><div className="h-2 w-3/4 rounded bg-surface-3" /><div className="h-2 w-1/2 rounded bg-surface-3" /><div className="h-2 w-2/3 rounded bg-surface-3" /></div>
          </div>
          <div className="absolute inset-x-0 bottom-0 h-7 bg-surface-1 flex items-center justify-center gap-2">
            <img src="/brand/mark.png" alt="" width={18} height={18} /><span className="w-4 h-4 rounded bg-surface-3" /><span className="w-4 h-4 rounded bg-surface-3" />
          </div>
        </div>
      </div>

      <section className="py-10 border-t border-border">
        <h2 className="text-2xl font-semibold text-white mb-2">One PC, on every screen you own</h2>
        <p className="text-sm text-zinc-400 mb-8">Open your PC in the browser on a laptop, tablet or phone. There is no app to install on them.</p>
        <Devices />
      </section>

      <section className="py-10 border-t border-border grid md:grid-cols-2 gap-8 items-center">
        <div>
          <h2 className="text-2xl font-semibold text-white mb-3">Know when something moves</h2>
          <p className="text-sm text-zinc-400 leading-relaxed max-w-md">Guard mode uses the PC’s camera and microphone to notice movement, light or noise, and sends what it saw to your Telegram.</p>
        </div>
        <GuardArt />
      </section>

      <section id="features" className="py-10 border-t border-border">
        <h2 className="text-2xl font-semibold text-white mb-8">What you can do</h2>
        <div className="space-y-10">
          {FEATURES.map(([group, items]) => (
            <div key={group} className="grid md:grid-cols-[1fr_2fr] gap-4">
              <h3 className="text-base font-semibold text-zinc-200">{group}</h3>
              <dl className="space-y-4">
                {items.map(([name, text]) => (
                  <div key={name}><dt className="text-sm font-medium text-white">{name}</dt><dd className="text-sm text-zinc-400 leading-relaxed max-w-xl">{text}</dd></div>
                ))}
              </dl>
            </div>
          ))}
        </div>
      </section>

      <section className="py-10 border-t border-border">
        <h2 className="text-2xl font-semibold text-white mb-8">Start in three steps</h2>
        <ol className="grid md:grid-cols-3 gap-8">
          {STEPS.map(([title, text], i) => (
            <li key={title} className="border-t-2 border-violet-500 pt-4">
              <h3 className="text-sm font-semibold text-white mb-1.5">{i + 1}. {title}</h3>
              <p className="text-sm text-zinc-400 leading-relaxed">{text}</p>
            </li>
          ))}
        </ol>
        <p className="text-sm text-zinc-400 mt-6"><Link to="/help" className="underline hover:text-white">Read the full setup guide</Link></p>
      </section>

      <section id="privacy" className="py-10 border-t border-border grid md:grid-cols-2 gap-8">
        <div>
          <h2 className="text-2xl font-semibold text-white mb-4">Where your data goes</h2>
          <ul className="text-sm text-zinc-400 space-y-3 leading-relaxed">
            <li>Your screen, typing, files, chat, camera and sound are encrypted between your PC and your device.</li>
            <li>The connection travels through a Cloudflare tunnel, so you open no ports on your router.</li>
            <li>Passwords and recordings are kept on your PC. Telegram alerts go out only if you switch them on.</li>
          </ul>
        </div>
        <div>
          <h2 className="text-2xl font-semibold text-white mb-4">What to know first</h2>
          <ul className="text-sm text-zinc-400 space-y-3 leading-relaxed">
            <li>Sign-in itself is not covered by that extra encryption; it relies on the tunnel’s HTTPS.</li>
            <li>The free link changes when the PC app restarts. Telegram can send you the new one.</li>
            <li>This website is served by GitHub Pages and loads its fonts from Google.</li>
          </ul>
        </div>
      </section>

      <section className="py-10 border-t border-border">
        <h2 className="text-2xl font-semibold text-white mb-4">Made by Dhurta</h2>
        <p className="text-sm text-zinc-400 leading-relaxed max-w-2xl">
          Dhurta is a privacy-first technology group from India. The name is Sanskrit for clever. It builds software that respects
          your privacy, including Dhurta Browser.{' '}
          <a href="https://dhurta.com" target="_blank" rel="noreferrer" className="underline hover:text-white">Visit dhurta.com</a>
        </p>
      </section>
    </SitePage>
  )
}
