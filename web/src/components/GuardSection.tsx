import { useEffect, useState } from 'react'

export type GuardSettings = { on: boolean; cameras: string[]; noise: boolean; level: string; quietMinutes: number; photo: boolean }
export type GuardEvent = { at: string; what: string; photo: string }
export type GuardState = {
  settings: GuardSettings | null
  events: GuardEvent[]
  problem: string
  telegram: boolean
  photo: { name: string; data: string } | null
}

export const GUARD_EMPTY: GuardState = { settings: null, events: [], problem: '', telegram: false, photo: null }

type Props = {
  state: GuardState
  cameras: string[]
  onRefresh: () => void
  onSave: (settings: GuardSettings) => void
  onPhoto: (name: string) => void
  onHidePhoto: () => void
}

const field = 'input !py-1 text-xs'

/** Guard mode on the PC: movement and noise watching while the owner is away. */
export default function GuardSection({ state, cameras, onRefresh, onSave, onPhoto, onHidePhoto }: Props) {
  const [draft, setDraft] = useState<GuardSettings | null>(null)

  // New events show up while the section is open
  useEffect(() => {
    onRefresh()
    const timer = window.setInterval(onRefresh, 10_000)
    return () => window.clearInterval(timer)
  }, [])

  const saved = state.settings
  if (!saved) return <p className="text-xs text-zinc-500">{state.problem || 'Reading Guard mode…'}</p>

  const now = draft ?? { ...saved, cameras: saved.cameras.length ? saved.cameras : cameras.slice(0, 1) }
  const change = (part: Partial<GuardSettings>) => setDraft({ ...now, ...part })
  const save = (on: boolean) => { onSave({ ...now, on }); setDraft(null) }
  const nothing = !now.noise && now.cameras.length === 0
  const tick = (label: string, checked: boolean, set: (on: boolean) => void, disabled = false) => (
    <label key={label} className={`flex items-start gap-2 text-xs ${disabled ? 'text-zinc-600' : 'text-zinc-300'}`}>
      <input type="checkbox" className="mt-0.5" checked={checked} disabled={disabled} onChange={(e) => set(e.target.checked)} />{label}
    </label>
  )

  return (
    <div className="space-y-2 border-t border-zinc-700 pt-2">
      <p className={`text-xs font-semibold ${saved.on ? 'text-green-400' : 'text-zinc-300'}`}>
        Guard mode: {saved.on ? 'watching' : 'off'}</p>
      {state.problem && <p className="text-xs text-red-400">{state.problem}</p>}
      {cameras.map((name) => tick(name, now.cameras.includes(name),
        (on) => change({ cameras: on ? [...now.cameras, name] : now.cameras.filter((c) => c !== name) })))}
      {tick('Listen for noise', now.noise, (noise) => change({ noise }))}
      <div className="flex gap-2">
        <select className={field} aria-label="Sensitivity" value={now.level} onChange={(e) => change({ level: e.target.value })}>
          <option value="low">Low sensitivity</option><option value="medium">Medium</option><option value="high">High sensitivity</option>
        </select>
        <select className={field} aria-label="How often to alert" value={now.quietMinutes} onChange={(e) => change({ quietMinutes: Number(e.target.value) })}>
          {[1, 5, 15, 30, 60].map((m) => <option key={m} value={m}>Alert every {m} min at most</option>)}
        </select>
      </div>
      {tick('Send the snapshot on Telegram (Telegram keeps a copy)', now.photo, (photo) => change({ photo }), !state.telegram)}
      {!state.telegram && <p className="text-[11px] text-zinc-500">Set up Telegram on the PC to get alerts. Without it, events are only listed here.</p>}
      <div className="flex gap-2">
        <button type="button" className="btn-primary flex-1 text-xs" disabled={nothing} onClick={() => save(true)}>{saved.on ? 'Save' : 'Turn on'}</button>
        {saved.on && <button type="button" className="btn-secondary flex-1 text-xs" onClick={() => save(false)}>Turn off</button>}
      </div>

      {state.photo && (
        <button type="button" className="block w-full" aria-label="Hide the snapshot" onClick={onHidePhoto}>
          <img className="w-full rounded-lg" src={`data:image/jpeg;base64,${state.photo.data}`} alt="Snapshot" />
        </button>
      )}
      <ul className="max-h-32 overflow-y-auto text-[11px] text-zinc-400 space-y-1" aria-label="Recent events">
        {state.events.length === 0 && <li>Nothing noticed yet.</li>}
        {state.events.map((e) => (
          <li key={e.at + e.what} className="flex justify-between gap-2">
            <span>{new Date(e.at).toLocaleString([], { month: 'short', day: 'numeric', hour: '2-digit', minute: '2-digit', second: '2-digit' })} · {e.what}</span>
            {e.photo && <button type="button" className="underline shrink-0" onClick={() => onPhoto(e.photo)}>View</button>}
          </li>
        ))}
      </ul>
    </div>
  )
}
