import { useState } from 'react'

type Props = {
  unlocked: boolean
  problem: string
  onUnlock: (password: string) => void
  onLock: () => void
  onRestart: () => void
  canReboot: boolean
  onReboot: () => void
  onClose: () => void
}

/** Dhurta Host's own window on the PC, behind its separate password. */
export default function AppPanel({ unlocked, problem, onUnlock, onLock, onRestart, canReboot, onReboot, onClose }: Props) {
  const [password, setPassword] = useState('')
  const [confirming, setConfirming] = useState(false)
  const [rebooting, setRebooting] = useState(false)

  return (
    <div className="absolute top-24 left-1/2 -translate-x-1/2 z-30 card !p-3 w-[min(calc(100%-1.5rem),20rem)] space-y-2" role="dialog" aria-label="Dhurta Host on the PC">
      <div className="flex items-center justify-between text-xs">
        <span className="font-semibold text-white">Dhurta Host on the PC</span>
        <button type="button" className="text-zinc-400 px-1" aria-label="Close" onClick={onClose}>✕</button>
      </div>
      {problem && <p className="text-xs text-red-400">{problem}</p>}
      {!unlocked ? (
        <form className="space-y-2" onSubmit={(e) => { e.preventDefault(); if (password) { onUnlock(password); setPassword('') } }}>
          <input type="password" className="input" autoComplete="off" placeholder="Dhurta Host password" aria-label="Dhurta Host password"
            value={password} onChange={(e) => setPassword(e.target.value)} autoFocus />
          <button type="submit" className="btn-primary w-full text-xs" disabled={!password}>Unlock</button>
          <p className="text-[11px] text-zinc-500">The PC shows a notice. Unlocking lasts until you disconnect.</p>
        </form>
      ) : rebooting ? (
        <div className="space-y-2">
          <p className="text-xs text-zinc-300">The whole PC restarts and unsaved work is lost. It comes back at the lock screen with a new link; without the lookup or Telegram you will need that from the PC.</p>
          <div className="flex gap-2">
            <button type="button" className="btn-secondary flex-1 text-xs" onClick={() => setRebooting(false)}>Cancel</button>
            <button type="button" className="btn-primary flex-1 text-xs" onClick={() => { setRebooting(false); onReboot() }}>Restart PC now</button>
          </div>
        </div>
      ) : confirming ? (
        <div className="space-y-2">
          <p className="text-xs text-zinc-300">The PC gets a new link. Without the lookup or Telegram turned on, you will need it from the PC.</p>
          <div className="flex gap-2">
            <button type="button" className="btn-secondary flex-1 text-xs" onClick={() => setConfirming(false)}>Cancel</button>
            <button type="button" className="btn-primary flex-1 text-xs" onClick={() => { setConfirming(false); onRestart() }}>Restart now</button>
          </div>
        </div>
      ) : (
        <div className="space-y-2">
          <p className="text-xs text-zinc-300">Unlocked. Its window is open on the PC and you can click in it.</p>
          <button type="button" className="btn-secondary w-full text-xs" onClick={() => setConfirming(true)}>Restart Dhurta Host</button>
          {canReboot && <button type="button" className="btn-secondary w-full text-xs" onClick={() => setRebooting(true)}>Restart this PC</button>}
          <button type="button" className="btn-secondary w-full text-xs" onClick={onLock}>Lock again</button>
        </div>
      )}
    </div>
  )
}
