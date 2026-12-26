import { useState, useEffect } from 'react'
import { useNavigate } from 'react-router-dom'
import Brand from '../components/Brand'
import { checkEndpoint, login, loginWithKey, setupOwner, getEndpoint, setEndpoint } from '../services/auth'
import { parseHostLink } from '../services/hostLink'
import { canFind, findPc } from '../services/finder'
import { isKnownPc, markKnownPc, rememberKey } from '../services/secure'
import { useAuthStore } from '../stores'
import PasswordInput from '../components/PasswordInput'
import { remember, rememberedUser } from '../services/remember'
import QrScanner from '../components/QrScanner'
import Troubleshooting from '../components/Troubleshooting'

type Step = 'endpoint' | 'setup' | 'login' | 'key'

export default function Auth() {
  const navigate = useNavigate()
  const setAuthenticated = useAuthStore((s) => s.setAuthenticated)
  const setEndpointStore = useAuthStore((s) => s.setEndpoint)

  const [step, setStep] = useState<Step>('endpoint')
  const [endpointInput, setEndpointInput] = useState('')
  const [scanning, setScanning] = useState(false)
  const [username, setUsername] = useState(rememberedUser)
  const [keep, setKeep] = useState(() => rememberedUser() !== '')
  const [password, setPassword] = useState('')
  const [setupCode, setSetupCode] = useState('')
  const [confirmPassword, setConfirmPassword] = useState('')
  const [accessKey, setAccessKey] = useState('')
  const [code, setCode] = useState('')
  const [needsCode, setNeedsCode] = useState(false)
  const [error, setError] = useState('')
  const [loading, setLoading] = useState(false)
  const [hasOwner, setHasOwner] = useState<boolean | null>(null)
  // An address this browser has not signed in to: nothing to type into until the person confirms it
  const [unknownPc, setUnknownPc] = useState('')

  const [finding, setFinding] = useState(false)
  const [found, setFound] = useState('')

  // Only for a browser whose PC has the lookup turned on; otherwise nothing is asked of anyone
  const lookUp = async () => {
    setFinding(true)
    setFound('')
    const pc = await findPc()
    setFinding(false)
    if (!pc) {
      setFound('No newer address yet. The PC posts one when it comes online.')
      return
    }
    setEndpointInput(pc.url)
    setError('')
    setFound(`Your PC's latest address is filled in (posted ${new Date(pc.time * 1000).toLocaleString()}). Press Connect.`)
  }

  useEffect(() => {
    const saved = getEndpoint()
    if (saved) setEndpointInput(saved)
    if (canFind()) lookUp()
  }, [])

  const handleEndpointCheck = async () => {
    // The whole copied link may be pasted here
    const pasted = endpointInput.trim()
    rememberKey(pasted)
    const url = parseHostLink(pasted) ?? pasted
    if (!url) return
    setEndpointInput(url)
    setLoading(true)
    setError('')
    try {
      const result = await checkEndpoint(url)
      if (!result.ok) {
        setError(result.error ?? 'Could not reach host agent.')
        return
      }
      setEndpoint(url)
      setEndpointStore(url)
      setHasOwner(result.hasOwner ?? false)
      setUnknownPc(isKnownPc(url) ? '' : url)
      setStep(result.hasOwner ? 'login' : 'setup')
    } catch {
      setError('Connection failed. Is the Host Agent running?')
    } finally {
      setLoading(false)
    }
  }

  const handleSetup = async () => {
    if (password !== confirmPassword) {
      setError('Passwords do not match.')
      return
    }
    if (password.length < 12) {
      setError('Password must be at least 12 characters.')
      return
    }
    setLoading(true)
    setError('')
    try {
      const result = await setupOwner(username, password, setupCode)
      if (!result.ok) {
        setError(result.error ?? 'Setup failed.')
        return
      }
      await remember(username, password, keep)
      markKnownPc(getEndpoint() ?? '')
      setAuthenticated(true)
      navigate('/dashboard')
    } catch {
      setError('Setup failed. Please try again.')
    } finally {
      setLoading(false)
    }
  }

  const handleLogin = async () => {
    setLoading(true)
    setError('')
    try {
      const result = await login(username, password, needsCode ? code : undefined)
      if (result.needsCode) {
        setNeedsCode(true)
        return
      }
      if (!result.ok) {
        setError(result.error ?? 'Invalid credentials.')
        return
      }
      await remember(username, password, keep)
      markKnownPc(getEndpoint() ?? '')
      setAuthenticated(true)
      navigate('/dashboard')
    } catch {
      setError('Login failed. Please try again.')
    } finally {
      setLoading(false)
    }
  }

  const handleKeyLogin = async () => {
    setLoading(true)
    setError('')
    try {
      const result = await loginWithKey(accessKey.trim())
      if (!result.ok) {
        setError(result.error ?? 'Invalid access key.')
        return
      }
      markKnownPc(getEndpoint() ?? '')
      setAuthenticated(true)
      navigate('/dashboard')
    } catch {
      setError('Login failed. Please try again.')
    } finally {
      setLoading(false)
    }
  }

  return (
    <div className="min-h-screen flex items-center justify-center px-4">
      <div className="w-full max-w-sm">
        {/* Logo */}
        <div className="text-center mb-8">
          <div className="mb-2 flex justify-center"><Brand size="lg" /></div>
          <p className="text-sm text-zinc-400">
            {step === 'endpoint' && 'Enter your Host Agent URL'}
            {step === 'setup' && 'Create your account'}
            {step === 'login' && 'Sign in to your session'}
            {step === 'key' && 'Sign in with access key'}
          </p>
        </div>

        <div className="card">
          {error && (
            <div className="mb-4 text-sm text-red-400 bg-red-500/10 border border-red-500/20 rounded-lg px-3 py-2.5">
              {error}
              <div className="mt-2"><Troubleshooting /></div>
            </div>
          )}

          {/* Endpoint step */}
          {step === 'endpoint' && scanning && (
            <QrScanner
              onLink={(link) => { setEndpointInput(link); setScanning(false); setError('') }}
              onClose={() => setScanning(false)}
            />
          )}

          {step === 'endpoint' && !scanning && (
            <div className="space-y-4">
              <div>
                <label className="label">Host Agent URL</label>
                <input
                  type="url"
                  className="input font-mono"
                  placeholder="https://abc123.trycloudflare.com"
                  value={endpointInput}
                  onChange={(e) => setEndpointInput(e.target.value)}
                  onKeyDown={(e) => e.key === 'Enter' && handleEndpointCheck()}
                  autoFocus
                />
                <p className="mt-1.5 text-xs text-zinc-500">
                  Paste the link from the Copy button in Dhurta Host, or scan its QR code. A typed address alone has no encryption key.
                </p>
              </div>
              <button
                onClick={handleEndpointCheck}
                disabled={loading || !endpointInput.trim()}
                className="btn-primary w-full"
              >
                {loading ? 'Connecting…' : 'Connect'}
              </button>
              {canFind() && (
                <div className="space-y-1">
                  <button type="button" className="btn-secondary w-full text-sm" disabled={finding} onClick={lookUp}>
                    {finding ? 'Looking…' : "Find my PC's new address"}
                  </button>
                  {found && <p className="text-xs text-zinc-400" role="status">{found}</p>}
                </div>
              )}
              <button type="button" onClick={() => setScanning(true)} className="btn-secondary w-full">
                Scan QR code
              </button>
            </div>
          )}

          {step !== 'endpoint' && unknownPc && (
            <div className="space-y-4">
              <div className="text-sm text-amber-300 bg-amber-500/10 border border-amber-500/30 rounded-lg px-3 py-2.5">
                <strong>This browser has not signed in to this PC before.</strong>
                <span className="block mt-1 font-mono text-xs break-all">{unknownPc}</span>
              </div>
              <p className="text-xs text-zinc-400">
                Continue only if this link or QR code came from your own PC. A link from someone else leads to their computer,
                and your password would go to them.
              </p>
              <button type="button" className="btn-primary w-full" onClick={() => setUnknownPc('')}>It is my PC, continue</button>
              <button type="button" className="btn-secondary w-full" onClick={() => { setUnknownPc(''); setStep('endpoint') }}>Go back</button>
            </div>
          )}

          {/* Setup step */}
          {step === 'setup' && !unknownPc && (
            <form className="space-y-4" onSubmit={(e) => { e.preventDefault(); handleSetup() }}>
              <div className="text-xs text-zinc-400 bg-surface-2 rounded-lg px-3 py-2.5 border border-border">
                First-run setup — creating owner account on the host.
              </div>
              <div>
                <label className="label">Setup code</label>
                <input
                  type="text"
                  inputMode="numeric"
                  className="input"
                  placeholder="6 digits, shown on your PC"
                  value={setupCode}
                  onChange={(e) => setSetupCode(e.target.value)}
                />
              </div>
              <div>
                <label className="label">Username</label>
                <input
                  type="text"
                  className="input"
                  placeholder="admin"
                  name="username"
                  autoComplete="username"
                  value={username}
                  onChange={(e) => setUsername(e.target.value)}
                  autoFocus
                />
              </div>
              <div>
                <label className="label">Password</label>
                <PasswordInput
                  name="password"
                  autoComplete="new-password"
                  placeholder="At least 12 characters"
                  value={password}
                  onChange={(e) => setPassword(e.target.value)}
                />
              </div>
              <div>
                <label className="label">Confirm Password</label>
                <PasswordInput
                  autoComplete="new-password"
                  placeholder="Repeat password"
                  value={confirmPassword}
                  onChange={(e) => setConfirmPassword(e.target.value)}
                />
              </div>
              <Remember checked={keep} onChange={setKeep} />
              <button
                type="submit"
                disabled={loading || !username || !password || !confirmPassword}
                className="btn-primary w-full"
              >
                {loading ? 'Creating account…' : 'Create account'}
              </button>
            </form>
          )}

          {/* Login step */}
          {step === 'login' && !unknownPc && (
            <form className="space-y-4" onSubmit={(e) => { e.preventDefault(); handleLogin() }}>
              <div>
                <label className="label">Username</label>
                <input
                  type="text"
                  className="input"
                  placeholder="admin"
                  name="username"
                  autoComplete="username"
                  value={username}
                  onChange={(e) => setUsername(e.target.value)}
                  autoFocus
                />
              </div>
              <div>
                <label className="label">Password</label>
                <PasswordInput
                  name="password"
                  autoComplete="current-password"
                  placeholder="Password"
                  value={password}
                  onChange={(e) => setPassword(e.target.value)}
                />
              </div>
              {needsCode && (
                <div>
                  <label className="label">Code from your authenticator app</label>
                  <input
                    type="text"
                    className="input font-mono"
                    inputMode="numeric"
                    autoComplete="one-time-code"
                    placeholder="6 digits, or a backup code"
                    value={code}
                    onChange={(e) => setCode(e.target.value)}
                    autoFocus
                  />
                </div>
              )}
              <Remember checked={keep} onChange={setKeep} />
              <button
                type="submit"
                disabled={loading || !username || !password || (needsCode && !code.trim())}
                className="btn-primary w-full"
              >
                {loading ? 'Signing in…' : 'Sign in'}
              </button>
              <button
                type="button"
                onClick={() => { setStep('key'); setError('') }}
                className="btn-secondary w-full text-xs"
              >
                Use access key instead
              </button>
            </form>
          )}

          {/* Key login step */}
          {step === 'key' && !unknownPc && (
            <div className="space-y-4">
              <div>
                <label className="label">Access Key</label>
                <PasswordInput
                  className="input font-mono"
                  autoComplete="off"
                  placeholder="dh_…"
                  value={accessKey}
                  onChange={(e) => setAccessKey(e.target.value)}
                  onKeyDown={(e) => e.key === 'Enter' && handleKeyLogin()}
                  autoFocus
                />
                <p className="mt-1.5 text-xs text-zinc-500">
                  Generated in Settings → Access Keys on the host machine.
                </p>
              </div>
              <button
                onClick={handleKeyLogin}
                disabled={loading || !accessKey.trim()}
                className="btn-primary w-full"
              >
                {loading ? 'Signing in…' : 'Sign in with key'}
              </button>
              {hasOwner && (
                <button
                  onClick={() => { setStep('login'); setError('') }}
                  className="btn-secondary w-full text-xs"
                >
                  Use password instead
                </button>
              )}
            </div>
          )}

          {(step === 'login' || step === 'key') && (
            <p className="mt-4 text-[11px] text-zinc-500">
              The PC you connect to records your IP address, browser and device details, when you connected and which files you moved.
            </p>
          )}

          {/* Change endpoint */}
          {step !== 'endpoint' && (
            <button
              onClick={() => { setStep('endpoint'); setError('') }}
              className="mt-4 w-full text-xs text-zinc-500 hover:text-zinc-300 transition-colors py-1"
            >
              ← Change host endpoint
            </button>
          )}
        </div>
      </div>
    </div>
  )
}

function Remember({ checked, onChange }: { checked: boolean; onChange: (on: boolean) => void }) {
  return (
    <label className="flex items-start gap-2 text-xs text-zinc-300">
      <input type="checkbox" className="mt-0.5" checked={checked} onChange={(e) => onChange(e.target.checked)} />
      <span>Remember me on this device<span className="block text-zinc-500">Your browser offers to save the password. Leave this off on a shared computer.</span></span>
    </label>
  )
}
