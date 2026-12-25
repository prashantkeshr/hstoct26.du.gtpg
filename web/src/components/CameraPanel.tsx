import { useState, type RefObject } from 'react'

export type CameraState = { on: boolean; cameras: string[]; current: number; problem: string }

type Props = {
  state: CameraState
  canvas: RefObject<HTMLCanvasElement | null>
  listening: boolean
  onStart: (password: string) => void
  onSwitch: () => void
  onListen: () => void
  onStop: () => void
  onClose: () => void
}

/** The camera beside the PC, with its microphone. Asks for the separate camera password first. */
export default function CameraPanel({ state, canvas, listening, onStart, onSwitch, onListen, onStop, onClose }: Props) {
  const [password, setPassword] = useState('')
  const [large, setLarge] = useState(false)

  return (
    <div className={`absolute bottom-3 left-3 z-30 card !p-2 space-y-2 max-h-[calc(100%-1.5rem)] overflow-y-auto ${large ? 'w-[min(calc(100%-1.5rem),40rem)]' : 'w-[min(calc(100%-1.5rem),18rem)]'}`}
      role="dialog" aria-label="Camera and microphone">
      <div className="flex items-center justify-between text-xs">
        <span className="font-semibold text-white">{state.on ? (state.cameras[state.current] ?? 'Camera') : 'Camera and microphone'}</span>
        <button type="button" className="text-zinc-400 px-1" aria-label="Close" onClick={onClose}>✕</button>
      </div>

      <canvas ref={canvas} className={state.on ? 'w-full rounded-md bg-black' : 'hidden'} />

      {state.problem && <p className="text-xs text-red-400">{state.problem}</p>}

      {state.on ? (
        <div className="flex flex-wrap gap-1">
          {state.cameras.length > 1 && <button type="button" className="btn-secondary text-xs" onClick={onSwitch}>Switch camera</button>}
          <button type="button" className="btn-secondary text-xs" aria-pressed={listening} onClick={onListen}>{listening ? 'Mute' : 'Unmute'}</button>
          <button type="button" className="btn-secondary text-xs" onClick={() => setLarge((l) => !l)}>{large ? 'Smaller' : 'Larger'}</button>
          <button type="button" className="btn-secondary text-xs !text-red-400" onClick={onStop}>Stop</button>
        </div>
      ) : (
        <form className="space-y-2" onSubmit={(e) => { e.preventDefault(); if (password) { onStart(password); setPassword('') } }}>
          <input type="password" className="input" autoComplete="off" placeholder="Camera password" aria-label="Camera password"
            value={password} onChange={(e) => setPassword(e.target.value)} autoFocus />
          <button type="submit" className="btn-primary w-full text-xs" disabled={!password}>Start camera and microphone</button>
          <p className="text-[11px] text-zinc-500">The PC shows a notice while you watch.</p>
        </form>
      )}
    </div>
  )
}
