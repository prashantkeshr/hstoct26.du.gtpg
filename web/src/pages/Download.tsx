import { Link } from 'react-router-dom'
import { DOWNLOAD, REPO, SitePage } from '../components/Site'

export default function Download() {
  return (
    <SitePage>
      <div className="max-w-2xl py-12">
        <h1 className="text-3xl font-semibold text-white mb-3">Download Dhurta Host</h1>
        <p className="text-zinc-400 mb-6">Install this on the Windows PC you want to reach. The device you control it from needs only a browser.</p>
        <a href={DOWNLOAD} className="btn-primary px-6 py-2.5">Download the latest version</a>
        <p className="text-sm text-zinc-500 mt-3">
          The newest Windows installer from our GitHub releases, about 60 MB.{' '}
          <a href={`${REPO}/releases`} target="_blank" rel="noreferrer" className="underline hover:text-white">Older versions</a>
        </p>

        <h2 className="text-lg font-semibold text-white mt-10 mb-3">What you need</h2>
        <ul className="list-disc pl-5 text-sm text-zinc-400 space-y-2">
          <li>Windows 11, or Windows 10 version 2004 or newer, on a 64-bit Intel or AMD processor</li>
          <li>Permission to install programs on that PC</li>
          <li>Cloudflare’s free tunnel program, which the setup guide shows how to add</li>
        </ul>

        <h2 className="text-lg font-semibold text-white mt-8 mb-3">If Windows warns you</h2>
        <p className="text-sm text-zinc-400 leading-relaxed">
          The installer is not code-signed yet, so Windows may show “Windows protected your PC”. If you downloaded it from the link above,
          choose More info, then Run anyway.
        </p>

        <h2 className="text-lg font-semibold text-white mt-8 mb-3">Mac, Linux and Android</h2>
        <p className="text-sm text-zinc-400 leading-relaxed">
          You can control your PC from them in a browser. Making them the computer being controlled is not available yet.
        </p>
        <p className="text-sm text-zinc-400 mt-8"><Link to="/help" className="underline hover:text-white">Next: the setup guide</Link></p>
      </div>
    </SitePage>
  )
}
