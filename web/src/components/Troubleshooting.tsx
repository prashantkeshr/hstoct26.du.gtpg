const STEPS: [problem: string, fix: string][] = [
  ['Cannot reach the PC', 'Check that the PC is on and awake, and that Dhurta Host shows “Online”.'],
  ['The link stopped working', 'It changes when Dhurta Host restarts. Scan the new QR code or copy the new link.'],
  ['A new link fails at first', 'Wait a minute and retry. If it still fails, switch between Wi-Fi and mobile data, and turn off any VPN.'],
  ['Waiting for approval', 'Someone at the PC must click Accept. Tick “Don’t ask again for this device” there to skip it next time.'],
  ['Signed out or session ended', 'Connect again and sign in. On the PC, “Disconnect” and “Sign out all devices” end sessions on purpose.'],
  ['Too many attempts', 'Wrong passwords lock sign-in for 15 minutes.'],
  ['The page looks old or odd', 'Refresh it, or close the tab and open the site again.'],
]

export const FEEDBACK_URL = 'https://github.com/prashantkeshr/hstoct26.du.gtpg/issues/new'

export default function Troubleshooting() {
  return (
    <details className="text-left">
      <summary className="cursor-pointer text-sm text-blue-400">Troubleshooting tips</summary>
      <dl className="mt-3 space-y-2.5 text-xs">
        {STEPS.map(([problem, fix]) => (
          <div key={problem}>
            <dt className="font-medium text-zinc-200">{problem}</dt>
            <dd className="text-zinc-400">{fix}</dd>
          </div>
        ))}
      </dl>
      <p className="mt-3 text-xs text-zinc-500">
        Still stuck?{' '}
        <a href={FEEDBACK_URL} target="_blank" rel="noreferrer" className="text-blue-400 underline">Send feedback on GitHub</a>.
        Reports there are public, so leave out your link, password and keys.
      </p>
    </details>
  )
}
