import { CONTACT, Go, REPO, SitePage } from '../components/Site'

// Where money can be sent: [name, link, note]. The page says donations are not open while this is empty.
const GIVE: [string, string, string][] = []

const HELP = [
  ['Tell people', 'Share host.dhurta.com with someone who needs to reach their own PC.', '/', 'Open the home page'],
  ['Report a problem', 'Say what went wrong and on which device. It helps more than you would think.', `${REPO}/issues/new`, 'Report it on GitHub'],
  ['Write to us', 'Ideas, questions and offers of help are all welcome.', `mailto:${CONTACT}`, CONTACT],
] as const

export default function Donate() {
  return (
    <SitePage>
      <div className="max-w-2xl py-12">
        <h1 className="text-3xl font-semibold text-white mb-3">Support Dhurta Host</h1>
        <p className="text-zinc-400 leading-relaxed mb-8">Dhurta Host is free to use, with no account and no adverts. A donation helps keep it that way.</p>
        {GIVE.length ? (
          <ul className="space-y-4">
            {GIVE.map(([name, link, note]) => (
              <li key={name}><a href={link} target="_blank" rel="noreferrer" className="btn-primary px-6 py-2.5">{name}</a><p className="text-sm text-zinc-500 mt-1.5">{note}</p></li>
            ))}
          </ul>
        ) : (
          <p className="card text-sm text-zinc-300">Online donations are not open yet. To support the project now, write to <a className="underline" href={`mailto:${CONTACT}`}>{CONTACT}</a>.</p>
        )}
        <h2 className="text-lg font-semibold text-white mt-10 mb-4">Other ways to help</h2>
        <dl className="space-y-5">
          {HELP.map(([title, text, to, action]) => (
            <div key={title}>
              <dt className="text-sm font-medium text-white">{title}</dt>
              <dd className="text-sm text-zinc-400 leading-relaxed">{text} <Go to={to} className="underline hover:text-white">{action}</Go></dd>
            </div>
          ))}
        </dl>
      </div>
    </SitePage>
  )
}
