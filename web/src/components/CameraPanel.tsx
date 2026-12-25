import { useRef, useState, type KeyboardEvent, type PointerEvent, type RefObject } from 'react'

export type CameraState = { on: boolean; cameras: string[]; current: number; problem: string }

// Where the panel sits, as a share of the free space, so it stays on screen when its size or the screen changes
type Place = { x: number; y: number }

const STORE = 'dh_camera_place'
const HOME: Place = { x: 0, y: 1 }
const WIDTH = 'dh_camera_width'
const SMALL = 288, LARGE = 640, NARROWEST = 200
const clamp = (n: number) => Math.min(1, Math.max(0, n))

const saved = (): Place => {
  try {
    const place = JSON.parse(localStorage.getItem(STORE) ?? '') as Place
    return Number.isFinite(place.x) && Number.isFinite(place.y) ? { x: clamp(place.x), y: clamp(place.y) } : HOME
  } catch { return HOME }
}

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
  const [width, setWidth] = useState(() => Math.max(NARROWEST, Number(localStorage.getItem(WIDTH)) || SMALL))
  const sizing = useRef<{ x: number; y: number; width: number } | null>(null)
  const canvasBox = () => canvas.current?.getBoundingClientRect()
  const [place, setPlace] = useState(saved)
  const area = useRef<HTMLDivElement>(null)
  const panel = useRef<HTMLDivElement>(null)
  const grab = useRef<{ x: number; y: number } | null>(null)

  const keep = (next: Place) => {
    setPlace(next)
    localStorage.setItem(STORE, JSON.stringify(next))
  }

  // The whole title bar is the handle, except its close button
  const down = (e: PointerEvent<HTMLDivElement>) => {
    if ((e.target as Element).closest('[data-close]')) return
    const box = panel.current!.getBoundingClientRect()
    grab.current = { x: e.clientX - box.left, y: e.clientY - box.top }
    e.currentTarget.setPointerCapture(e.pointerId)
    e.preventDefault()
  }

  const move = (e: PointerEvent) => {
    if (!grab.current) return
    const space = area.current!.getBoundingClientRect()
    const box = panel.current!.getBoundingClientRect()
    const share = (position: number, free: number, before: number) => (free > 1 ? clamp(position / free) : before)
    keep({
      x: share(e.clientX - grab.current.x - space.left, space.width - box.width, place.x),
      y: share(e.clientY - grab.current.y - space.top, space.height - box.height, place.y),
    })
  }

  const release = () => { grab.current = null }

  const keys = (e: KeyboardEvent) => {
    const step = ({ ArrowLeft: [-0.1, 0], ArrowRight: [0.1, 0], ArrowUp: [0, -0.1], ArrowDown: [0, 0.1] } as Record<string, number[]>)[e.key]
    if (!step) return
    e.preventDefault()
    keep({ x: clamp(place.x + step[0]), y: clamp(place.y + step[1]) })
  }

  // No wider than the screen, nor so wide that the picture pushes the buttons off it
  const resize = (wanted: number) => {
    const space = area.current!.getBoundingClientRect()
    const box = panel.current!.getBoundingClientRect()
    const picture = canvasBox()
    let widest = space.width
    if (picture?.height) widest = Math.min(widest, (space.height - (box.height - picture.height)) * (picture.width / picture.height))
    const next = Math.round(Math.max(NARROWEST, Math.min(wanted, widest)))
    setWidth(next)
    localStorage.setItem(WIDTH, String(next))
  }

  // The handle is on the side with the most room, and follows the finger as the panel grows that way
  const rightHandle = place.x < 0.5
  const startSize = (e: PointerEvent<HTMLButtonElement>) => {
    sizing.current = { x: e.clientX, y: e.clientY, width: panel.current!.getBoundingClientRect().width }
    e.currentTarget.setPointerCapture(e.pointerId)
    e.preventDefault()
  }
  const sizeMove = (e: PointerEvent) => {
    const from = sizing.current
    if (!from) return
    const across = (e.clientX - from.x) * (rightHandle ? 1 : -1) / (rightHandle ? 1 - place.x : place.x)
    const down = (e.clientY - from.y) * 16 / 9
    resize(from.width + (Math.abs(across) >= Math.abs(down) ? across : down))
  }
  const sizeEnd = () => { sizing.current = null }
  const sizeKeys = (e: KeyboardEvent) => {
    const step = ({ ArrowLeft: -40, ArrowRight: 40, ArrowUp: -40, ArrowDown: 40 } as Record<string, number>)[e.key]
    if (!step) return
    e.preventDefault()
    resize(panel.current!.getBoundingClientRect().width + step)
  }

  return (
    <div ref={area} className="absolute inset-3 z-30 pointer-events-none">
    <div ref={panel} className="absolute pointer-events-auto card !p-2 space-y-2 max-w-full max-h-full overflow-y-auto"
      style={{ width, left: `${place.x * 100}%`, top: `${place.y * 100}%`, transform: `translate(${-place.x * 100}%, ${-place.y * 100}%)` }}
      role="dialog" aria-label="Camera and microphone">
      <div className="flex items-center justify-between gap-2 text-xs cursor-move touch-none select-none" title="Drag to move. Double-click to put it back."
        onPointerDown={down} onPointerMove={move} onPointerUp={release} onPointerCancel={release} onDoubleClick={() => keep(HOME)}>
        <button type="button" className="text-zinc-400 text-base leading-none px-1 cursor-move" aria-label="Move the camera panel" onKeyDown={keys}>⠿</button>
        <span className="flex-1 min-w-0 truncate font-semibold text-white">{state.on ? (state.cameras[state.current] ?? 'Camera') : 'Camera and microphone'}</span>
        <button type="button" data-close className="text-zinc-400 px-1 cursor-pointer" aria-label="Close" onClick={onClose}>✕</button>
      </div>

      <canvas ref={canvas} className={state.on ? 'w-full rounded-md bg-black' : 'hidden'} />

      {state.problem && <p className="text-xs text-red-400">{state.problem}</p>}

      {state.on ? (
        <div className="flex flex-wrap gap-1">
          {state.cameras.length > 1 && <button type="button" className="btn-secondary text-xs" onClick={onSwitch}>Switch camera</button>}
          <button type="button" className="btn-secondary text-xs" aria-pressed={listening} onClick={onListen}>{listening ? 'Mute' : 'Unmute'}</button>
          <button type="button" className="btn-secondary text-xs" onClick={() => resize(width > 400 ? SMALL : LARGE)}>{width > 400 ? 'Smaller' : 'Larger'}</button>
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

      <div className={`flex !mt-0 ${rightHandle ? 'justify-end' : 'justify-start'}`}>
        <button type="button" className={`h-7 w-7 rounded text-zinc-400 hover:bg-surface-3 touch-none select-none cursor-ew-resize ${rightHandle ? '' : '-scale-x-100'}`}
          aria-label="Resize the camera panel" title="Drag to resize"
          onPointerDown={startSize} onPointerMove={sizeMove} onPointerUp={sizeEnd} onPointerCancel={sizeEnd} onKeyDown={sizeKeys}>
          ⤡
        </button>
      </div>
    </div>
    </div>
  )
}
