import { useState } from 'react'

type Props = {
  unlocked: boolean
  problem: string
  onUnlock: (password: string) => void
  onLock: () => void
  onClose: () => void
}

/** Admin programs, admin prompts and the lock screen, behind the admin password set on the PC. */
export default function AdminPanel({ unlocked, problem, onUnlock, onLock, onClose }: Props) {
  const [password, setPassword] = useState('')

  return (
    <div className="absolute top-24 left-1/2 -translate-x-1/2 z-30 card !p-3 w-[min(calc(100%-1.5rem),20rem)] space-y-2" role="dialog" aria-label="Admin control">
      <div className="flex items-center justify-between text-xs">
        <span className="font-semibold text-white">Admin control</span>
        <button type="button" className="text-zinc-400 px-1" aria-label="Close" onClick={onClose}>✕</button>
      </div>
      {problem && <p className="text-xs text-red-400">{problem}</p>}
      {!unlocked ? (
        <form className="space-y-2" onSubmit={(e) => { e.preventDefault(); if (password) { onUnlock(password); setPassword('') } }}>
          <p className="text-xs text-zinc-300">Needed for admin programs, admin prompts and the lock screen.</p>
          <input type="password" className="input" autoComplete="off" placeholder="Admin password" aria-label="Admin password"
            value={password} onChange={(e) => setPassword(e.target.value)} autoFocus />
          <button type="submit" className="btn-primary w-full text-xs" disabled={!password}>Unlock</button>
          <p className="text-[11px] text-zinc-500">Unlocking lasts until you disconnect.</p>
        </form>
      ) : (
        <div className="space-y-2">
          <p className="text-xs text-zinc-300">Unlocked. You can now click and type in admin windows.</p>
          <button type="button" className="btn-secondary w-full text-xs" onClick={onLock}>Lock again</button>
        </div>
      )}
    </div>
  )
}
