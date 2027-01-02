import { useEffect, useState } from 'react'

export type GuardSettings = { on: boolean; cameras: string[]; noise: boolean; level: string; quietMinutes: number; photo: boolean; clip: boolean
  watch: string; movement: boolean; lights: boolean; soundLevel: string; clipSeconds: number; from: number; until: number; videoSeconds: number }
export type GuardEvent = { at: string; what: string; photo: string; clip: string }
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
  const sees = now.watch !== 'audio'
  const hears = now.watch !== 'video'
  const nothing = !hears && (now.cameras.length === 0 || (!now.movement && !now.lights))
  const hours = Array.from({ length: 24 }, (_, h) => <option key={h} value={h}>{String(h).padStart(2, '0')}:00</option>)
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
      <select className={`${field} w-full`} aria-label="What to watch with" value={now.watch} onChange={(e) => change({ watch: e.target.value, noise: e.target.value !== 'video' })}>
        <option value="both">Watch and listen</option><option value="video">Camera only (no sound)</option><option value="audio">Microphone only (no camera)</option>
      </select>
      {sees && <>
        {cameras.map((name) => tick(name, now.cameras.includes(name),
          (on) => change({ cameras: on ? [...now.cameras, name] : now.cameras.filter((c) => c !== name) })))}
        {tick('Report movement', now.movement, (movement) => change({ movement }))}
        {tick('Report a light switched on or off', now.lights, (lights) => change({ lights }))}
        <select className={`${field} w-full`} aria-label="Videos" value={now.videoSeconds} onChange={(e) => change({ videoSeconds: Number(e.target.value) })}>
          <option value={0}>No videos</option>
          {[5, 10, 20, 30].map((l) => <option key={l} value={l}>Record and send {l} s videos (Telegram keeps a copy)</option>)}
        </select>
        <select className={`${field} w-full`} aria-label="Movement sensitivity" value={now.level} onChange={(e) => change({ level: e.target.value })}>
          <option value="low">Movement: only big changes</option><option value="medium">Movement: medium</option><option value="high">Movement: small changes too</option>
        </select>
      </>}
      {hears && <>
        <select className={`${field} w-full`} aria-label="Noise sensitivity" value={now.soundLevel || now.level} onChange={(e) => change({ soundLevel: e.target.value })}>
          <option value="low">Noise: only loud ones</option><option value="medium">Noise: medium</option><option value="high">Noise: quiet ones too</option>
        </select>
        <select className={`${field} w-full`} aria-label="Sound clips" value={now.clip ? now.clipSeconds : 0}
          onChange={(e) => change(Number(e.target.value) ? { clip: true, clipSeconds: Number(e.target.value) } : { clip: false })}>
          <option value={0}>No sound clips</option>
          {[5, 10, 20, 30].map((l) => <option key={l} value={l}>Record and send {l} s clips (Telegram keeps a copy)</option>)}
        </select>
      </>}
      <div className="flex items-center gap-2 text-xs text-zinc-300">
        <span>Active</span>
        <select className={field} aria-label="Active from" value={now.from} onChange={(e) => change({ from: Number(e.target.value) })}>{hours}</select>
        <span>to</span>
        <select className={field} aria-label="Active until" value={now.until} onChange={(e) => change({ until: Number(e.target.value) })}>{hours}</select>
        {now.from === now.until && <span className="text-zinc-500">all day</span>}
      </div>
      <select className={`${field} w-full`} aria-label="How often to alert" value={now.quietMinutes} onChange={(e) => change({ quietMinutes: Number(e.target.value) })}>
        {[1, 5, 15, 30, 60].map((m) => <option key={m} value={m}>Alert every {m} min at most</option>)}
      </select>
      {tick('Send the snapshot on Telegram (Telegram keeps a copy)', now.photo, (photo) => change({ photo }), !state.telegram)}
      {!state.telegram && <p className="text-[11px] text-zinc-500">Set up Telegram on the PC to get alerts. Without it, events are only listed here.</p>}
      <div className="flex gap-2">
        <button type="button" className="btn-primary flex-1 text-xs" disabled={nothing} onClick={() => save(true)}>{saved.on ? 'Save' : 'Turn on'}</button>
        {saved.on && <button type="button" className="btn-secondary flex-1 text-xs" onClick={() => save(false)}>Turn off</button>}
      </div>

      {state.photo?.name.endsWith('.mp4') && (
        <video className="w-full rounded" controls autoPlay playsInline src={`data:video/mp4;base64,${state.photo.data}`} />
      )}
      {state.photo && !/\.(jpg|mp4)$/.test(state.photo.name) && (
        <audio className="w-full" controls autoPlay src={`data:${state.photo.name.endsWith('.mp3') ? 'audio/mpeg' : 'audio/wav'};base64,${state.photo.data}`} />
      )}
      {state.photo?.name.endsWith('.jpg') && (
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
            {e.clip && <button type="button" className="underline shrink-0" onClick={() => onPhoto(e.clip)}>Play</button>}
          </li>
        ))}
      </ul>
    </div>
  )
}
