import { useRef, useState, type KeyboardEvent, type PointerEvent, type ReactNode } from 'react'

// Where the bar sits, as a share of the free space, so it stays on screen when the screen turns or resizes
type Place = { x: number; y: number; upright: boolean }

const STORE = 'dh_menu_place'
const HOME: Place = { x: 0.5, y: 0, upright: false }
const EDGE = 48
const clamp = (n: number) => Math.min(1, Math.max(0, n))

const saved = (): Place => {
  try {
    const place = JSON.parse(localStorage.getItem(STORE) ?? '') as Place
    return Number.isFinite(place.x) && Number.isFinite(place.y) ? { x: clamp(place.x), y: clamp(place.y), upright: !!place.upright } : HOME
  } catch { return HOME }
}

/** A floating menu that can be dragged by its handle. At the left or right edge it stands upright. */
export default function MovableBar({ children }: { children: ReactNode }) {
  const [place, setPlace] = useState(saved)
  const area = useRef<HTMLDivElement>(null)
  const bar = useRef<HTMLDivElement>(null)
  const grab = useRef<{ x: number; y: number; moved: boolean } | null>(null)

  const keep = (next: Place) => {
    setPlace(next)
    localStorage.setItem(STORE, JSON.stringify(next))
  }

  const down = (e: PointerEvent<HTMLButtonElement>) => {
    const box = bar.current!.getBoundingClientRect()
    grab.current = { x: e.clientX - box.left, y: e.clientY - box.top, moved: false }
    e.currentTarget.setPointerCapture(e.pointerId)
    e.preventDefault()
  }

  const at = (e: PointerEvent): Place => {
    const space = area.current!.getBoundingClientRect()
    const box = bar.current!.getBoundingClientRect()
    const share = (position: number, free: number, before: number) => (free > 1 ? clamp(position / free) : before)
    return {
      x: share(e.clientX - grab.current!.x - space.left, space.width - box.width, place.x),
      y: share(e.clientY - grab.current!.y - space.top, space.height - box.height, place.y),
      upright: place.upright,
    }
  }

  const move = (e: PointerEvent) => {
    if (!grab.current) return
    grab.current.moved = true
    setPlace(at(e))
  }

  const up = (e: PointerEvent) => {
    if (!grab.current) return
    if (grab.current.moved) {
      const space = area.current!.getBoundingClientRect()
      const left = e.clientX - space.left < EDGE, right = space.right - e.clientX < EDGE
      const next = at(e)
      keep({ x: left ? 0 : right ? 1 : next.x, y: next.y, upright: left || right })
    }
    grab.current = null
  }

  const keys = (e: KeyboardEvent) => {
    const step = ({ ArrowLeft: [-0.1, 0], ArrowRight: [0.1, 0], ArrowUp: [0, -0.1], ArrowDown: [0, 0.1] } as Record<string, number[]>)[e.key]
    if (!step) return
    e.preventDefault()
    e.stopPropagation() // not for the PC
    const x = clamp(place.x + step[0])
    keep({ x, y: clamp(place.y + step[1]), upright: x === 0 || x === 1 })
  }

  return (
    <div ref={area} className="absolute inset-2 z-20 pointer-events-none">
      <div ref={bar}
        className={`absolute pointer-events-auto max-w-full max-h-full items-center gap-0.5 rounded-lg bg-surface-1/90 border border-border p-1 ${
          place.upright ? 'grid grid-cols-2 justify-items-center content-start overflow-y-auto [&>.wide]:col-span-2' : 'flex flex-wrap justify-center'}`}
        style={{ width: 'max-content', left: `${place.x * 100}%`, top: `${place.y * 100}%`, transform: `translate(${-place.x * 100}%, ${-place.y * 100}%)` }}>
        <button type="button" className="wide shrink-0 h-8 w-7 rounded-md text-base leading-none text-zinc-400 hover:bg-surface-3 cursor-move touch-none select-none"
          title="Drag to move the menu. Double-click to put it back." aria-label="Move the menu"
          onPointerDown={down} onPointerMove={move} onPointerUp={up} onPointerCancel={() => { grab.current = null }}
          onDoubleClick={() => keep(HOME)} onKeyDown={keys}>
          ⠿
        </button>
        {children}
      </div>
    </div>
  )
}
