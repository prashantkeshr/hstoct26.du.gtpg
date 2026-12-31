import { useEffect, useRef, useState, type KeyboardEvent, type PointerEvent, type ReactNode, type RefObject } from 'react'

export type CameraState = { on: boolean; cameras: string[]; current: number; problem: string; paced?: boolean }

export const CAMERA_MODES = [
  { id: 'fast', label: 'Fast', short: 'Fast', about: 'least delay, softer picture' },
  { id: 'balanced', label: 'Balanced', short: 'Mid', about: 'good for most links' },
  { id: 'sharp', label: 'Sharp', short: 'HD', about: 'clearest, needs a fast link' },
] as const

// Where the panel sits, as a share of the free space, so it stays on screen when its size or the screen changes
type Place = { x: number; y: number }

const STORE = 'dh_camera_place'
const HOME: Place = { x: 0, y: 1 }
const WIDTH = 'dh_camera_width'
const SMALL = 300, LARGE = 640, NARROWEST = 280
const clamp = (n: number) => Math.min(1, Math.max(0, n))

const saved = (): Place => {
  try {
    const place = JSON.parse(localStorage.getItem(STORE) ?? '') as Place
    return Number.isFinite(place.x) && Number.isFinite(place.y) ? { x: clamp(place.x), y: clamp(place.y) } : HOME
  } catch { return HOME }
}

// Line drawings for the call buttons
const ICONS = {
  sound: 'M11 5 6 9H3v6h3l5 4V5ZM15.5 8.5a5 5 0 0 1 0 7M18.5 5.5a9 9 0 0 1 0 13',
  muted: 'M11 5 6 9H3v6h3l5 4V5ZM16 9l6 6M22 9l-6 6',
  swap: 'M4 8h3l2-3h6l2 3h3v11H4V8ZM9 13a3 3 0 0 1 5-2m1 2a3 3 0 0 1-5 2M14 9v2h-2M10 17v-2h2',
  larger: 'M3 5h18v14H3V5ZM9 9h8v6H9V9Z',
  smaller: 'M3 5h18v14H3V5ZM13 13h6v4h-6v-4Z',
  full: 'M8 3H3v5M16 3h5v5M3 16v5h5M21 16v5h-5',
  unfull: 'M3 8h5V3M21 8h-5V3M8 21v-5H3M16 21v-5h5',
  end: 'M3 15.5v-2.3c0-1 .6-1.8 1.5-2.2a18 18 0 0 1 15 0c.9.4 1.5 1.2 1.5 2.2v2.3l-4.5 1v-3.2a14 14 0 0 0-9 0v3.2L3 15.5Z',
  video: 'M3 6h12v12H3V6ZM15 10l6-3v10l-6-3',
  close: 'M6 6l12 12M18 6 6 18',
  guard: 'M12 3 4 6v6c0 5 4 8 8 9 4-1 8-4 8-9V6l-8-3Z',
}

const Icon = ({ name }: { name: keyof typeof ICONS }) => (
  <svg viewBox="0 0 24 24" className="h-[18px] w-[18px]" fill="none" stroke="currentColor" strokeWidth="1.8"
    strokeLinecap="round" strokeLinejoin="round" aria-hidden="true"><path d={ICONS[name]} /></svg>
)

function CallButton({ label, tone = 'plain', onClick, children }: { label: string; tone?: 'plain' | 'active' | 'end'; onClick: () => void; children: ReactNode }) {
  const look = { plain: 'bg-zinc-700 hover:bg-zinc-600 text-white', active: 'bg-white hover:bg-zinc-200 text-zinc-900', end: 'bg-red-600 hover:bg-red-500 text-white' }[tone]
  return (
    <button type="button" className={`h-9 w-9 shrink-0 rounded-full grid place-items-center transition-colors ${look}`}
      aria-label={label} title={label} onClick={onClick}>{children}</button>
  )
}

type Props = {
  state: CameraState
  canvas: RefObject<HTMLCanvasElement | null>
  listening: boolean
  mode: string
  onMode: (mode: string) => void
  onStart: (password: string) => void
  onSwitch: () => void
  onListen: () => void
  onStop: () => void
  onClose: () => void
  guard: ReactNode
}

/** The camera beside the PC, with its microphone. Asks for the separate camera password first. */
export default function CameraPanel({ state, canvas, listening, mode, onMode, onStart, onSwitch, onListen, onStop, onClose, guard }: Props) {
  const [guarding, setGuarding] = useState(false)
  const [password, setPassword] = useState('')
  const [width, setWidth] = useState(() => Math.max(NARROWEST, Number(localStorage.getItem(WIDTH)) || SMALL))
  const sizing = useRef<{ x: number; y: number; width: number } | null>(null)
  const canvasBox = () => canvas.current?.getBoundingClientRect()
  const [place, setPlace] = useState(saved)
  const area = useRef<HTMLDivElement>(null)
  const panel = useRef<HTMLDivElement>(null)
  const grab = useRef<{ x: number; y: number } | null>(null)
  const [full, setFull] = useState(false)
  // Only a running picture can fill the screen
  const big = full && state.on

  // Phones without a full screen of their own still get the panel stretched over the page
  const toggleFull = () => {
    if (!big) {
      setFull(true)
      if (!document.fullscreenElement) panel.current?.requestFullscreen?.().catch(() => {})
      return
    }
    setFull(false)
    if (document.fullscreenElement === panel.current) document.exitFullscreen().catch(() => {})
  }

  useEffect(() => {
    let own = false
    const changed = () => {
      if (document.fullscreenElement === panel.current) own = true
      else if (own) { own = false; setFull(false) } // left with Esc or the back gesture
    }
    document.addEventListener('fullscreenchange', changed)
    return () => document.removeEventListener('fullscreenchange', changed)
  }, [])

  useEffect(() => {
    if (state.on) return
    setFull(false)
    if (document.fullscreenElement === panel.current) document.exitFullscreen().catch(() => {})
  }, [state.on])

  const keep = (next: Place) => {
    setPlace(next)
    localStorage.setItem(STORE, JSON.stringify(next))
  }

  // The whole title bar is the handle, except its close button
  const down = (e: PointerEvent<HTMLDivElement>) => {
    if (big || (e.target as Element).closest('[data-close]')) return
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

  // One button steps through the picture modes
  const at = Math.max(0, CAMERA_MODES.findIndex((m) => m.id === mode))
  const now = CAMERA_MODES[at], next = CAMERA_MODES[(at + 1) % CAMERA_MODES.length]

  return (
    <div ref={area} className="absolute inset-3 z-30 pointer-events-none">
    <div ref={panel} className={big ? 'fixed inset-0 z-50 pointer-events-auto bg-black p-3 flex flex-col gap-2' : 'absolute pointer-events-auto card !p-2 space-y-2 max-w-full max-h-full overflow-y-auto'}
      style={big ? undefined : { width, left: `${place.x * 100}%`, top: `${place.y * 100}%`, transform: `translate(${-place.x * 100}%, ${-place.y * 100}%)` }}
      role="dialog" aria-label="Camera and microphone">
      <div className={`flex items-center justify-between gap-2 text-xs touch-none select-none ${big ? '' : 'cursor-move'}`} title={big ? undefined : 'Drag to move. Double-click to put it back.'}
        onPointerDown={down} onPointerMove={move} onPointerUp={release} onPointerCancel={release} onDoubleClick={() => keep(HOME)}>
        {!big && <button type="button" className="text-zinc-400 text-base leading-none px-1 cursor-move" aria-label="Move the camera panel" onKeyDown={keys}>⠿</button>}
        <span className="flex-1 min-w-0 truncate font-semibold text-white">{state.on ? (state.cameras[state.current] ?? 'Camera') : 'Camera and microphone'}</span>
        <button type="button" data-close className="text-zinc-400 px-1 cursor-pointer" aria-label="Close" onClick={onClose}><Icon name="close" /></button>
      </div>

      <div className={state.on ? `relative ${big ? 'flex-1 min-h-0' : ''}` : 'hidden'}>
        <canvas ref={canvas} className={`w-full rounded-xl bg-black ${big ? 'h-full object-contain' : ''}`} onDoubleClick={toggleFull} />
      </div>

      {state.problem && <p className="text-xs text-red-400">{state.problem}</p>}

      {state.on ? (
        <div className="flex flex-wrap justify-center gap-1.5" role="toolbar" aria-label="Call controls">
          <CallButton label={listening ? 'Mute sound' : 'Unmute sound'} tone={listening ? 'plain' : 'active'} onClick={onListen}><Icon name={listening ? 'sound' : 'muted'} /></CallButton>
          {state.cameras.length > 1 && <CallButton label="Switch camera" onClick={onSwitch}><Icon name="swap" /></CallButton>}
          {state.paced && <CallButton label={`Picture mode: ${now.label}, ${now.about}. Tap for ${next.label}`} onClick={() => onMode(next.id)}>
            <span className="text-[10px] font-bold leading-none">{now.short}</span></CallButton>}
          {!big && <CallButton label={width > 400 ? 'Small screen' : 'Large screen'} onClick={() => resize(width > 400 ? SMALL : LARGE)}><Icon name={width > 400 ? 'smaller' : 'larger'} /></CallButton>}
          <CallButton label={big ? 'Exit full screen' : 'Full screen'} onClick={toggleFull}><Icon name={big ? 'unfull' : 'full'} /></CallButton>
          {!big && <CallButton label="Guard mode" tone={guarding ? 'active' : 'plain'} onClick={() => setGuarding((g) => !g)}><Icon name="guard" /></CallButton>}
          <CallButton label="End camera and microphone" tone="end" onClick={onStop}><Icon name="end" /></CallButton>
        </div>
      ) : (
        <form className="space-y-2" onSubmit={(e) => { e.preventDefault(); if (password) { onStart(password); setPassword('') } }}>
          <div className="flex items-center gap-2">
            <input type="password" className="input flex-1 min-w-0" autoComplete="off" placeholder="Camera password" aria-label="Camera password"
              value={password} onChange={(e) => setPassword(e.target.value)} autoFocus />
            <button type="submit" className="h-9 w-9 shrink-0 rounded-full grid place-items-center bg-green-600 hover:bg-green-500 text-white disabled:opacity-40"
              aria-label="Start camera and microphone" title="Start camera and microphone" disabled={!password}><Icon name="video" /></button>
          </div>
          <p className="text-[11px] text-zinc-500">The PC shows a notice while you watch.</p>
        </form>
      )}

      {state.on && !big && guarding && guard}

      {state.on && !big && (
        <button type="button" className={`absolute !mt-0 bottom-0 h-5 w-5 grid place-items-center text-zinc-500 hover:text-white touch-none select-none cursor-ew-resize ${rightHandle ? 'right-0' : 'left-0 -scale-x-100'}`}
          aria-label="Resize the camera panel" title="Drag to resize"
          onPointerDown={startSize} onPointerMove={sizeMove} onPointerUp={sizeEnd} onPointerCancel={sizeEnd} onKeyDown={sizeKeys}>
          <svg viewBox="0 0 12 12" className="h-3 w-3" stroke="currentColor" strokeWidth="1.5" aria-hidden="true"><path d="M11 3 3 11M11 7l-4 4" /></svg>
        </button>
      )}
    </div>
    </div>
  )
}
