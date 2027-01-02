import { Link } from 'react-router-dom'
import Brand from './Brand'

export const REPO = 'https://github.com/prashantkeshr/hstoct26.du.gtpg'
// Always the newest installer: each release carries a copy under this fixed name
export const DOWNLOAD = `${REPO}/releases/latest/download/DhurtaHost-Setup.exe`
export const CONTACT = 'contact@dhurta.org'

const FOOTER = [
  ['Dhurta Host', [['Home', '/'], ['Download for Windows', '/download'], ['Setup guide', '/help'], ['Connect to my PC', '/auth'], ['Donate', '/donate']]],
  ['Project', [['Source code', REPO], ['All versions', `${REPO}/releases`], ['Report a problem', `${REPO}/issues/new`]]],
  ['Dhurta', [['dhurta.com', 'https://dhurta.com'], ['dhurta.org', 'https://dhurta.org'], ['dhurta.in', 'https://dhurta.in']]],
  ['Contact', [['contact@dhurta.org', 'mailto:contact@dhurta.org']]],
] as const

/** A link that stays in the app for our own pages and leaves it for everything else. */
export function Go({ to, className, children }: { to: string; className?: string; children: React.ReactNode }) {
  if (to.startsWith('/')) return <Link to={to} className={className}>{children}</Link>
  return <a href={to} className={className} {...(to.startsWith('http') && { target: '_blank', rel: 'noreferrer' })}>{children}</a>
}

export function SitePage({ children }: { children: React.ReactNode }) {
  const nav = 'text-sm text-zinc-400 hover:text-white transition-colors'
  return (
    <div className="min-h-screen flex flex-col">
      <header className="border-b border-border">
        <nav className="max-w-5xl mx-auto px-4 h-14 flex items-center gap-3 sm:gap-5">
          <Link to="/" className="mr-auto"><Brand /></Link>
          <Link to="/download" className={`${nav} hidden min-[420px]:block`}>Download</Link>
          <Link to="/help" className={nav}>Help</Link>
          <Link to="/donate" className={nav}>Donate</Link>
          <a href="https://dhurta.com" target="_blank" rel="noreferrer" className={`${nav} hidden sm:block`}>Dhurta</a>
          <Link to="/auth" className="btn-primary text-sm">Connect</Link>
        </nav>
      </header>
      <main className="flex-1 w-full max-w-5xl mx-auto px-4">{children}</main>
      <footer className="border-t border-border mt-20">
        <div className="max-w-5xl mx-auto px-4 py-10 grid grid-cols-2 md:grid-cols-4 gap-8">
          {FOOTER.map(([title, links]) => (
            <div key={title}>
              <h2 className="text-sm font-semibold text-white mb-3">{title}</h2>
              <ul className="space-y-2">
                {links.map(([label, to]) => <li key={label}><Go to={to} className="text-sm text-zinc-400 hover:text-white break-words">{label}</Go></li>)}
              </ul>
            </div>
          ))}
        </div>
        <p className="max-w-5xl mx-auto px-4 pb-8 text-xs text-zinc-500">Dhurta is a privacy-first technology group from India.</p>
      </footer>
    </div>
  )
}
