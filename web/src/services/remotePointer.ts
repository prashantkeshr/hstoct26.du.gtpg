// Turns mouse and touch input on the picture into messages for the PC
type Send = (msg: Record<string, unknown>) => void
export interface View { scale: number; x: number; y: number }
interface Point { x: number; y: number }

interface Options {
  send: Send
  screen: () => { width: number; height: number }
  view: () => View
  setView: (view: View) => void
}

const HOLD_MS = 450
const SLOP = 10
const SCROLL_STEP = 30

export function createRemotePointer({ send, screen, view, setView }: Options) {
  const touches = new Map<number, Point>()
  let start: Point = { x: 0, y: 0 }
  let holdTimer = 0
  let moved = false
  let held = false
  let dragging = false
  let gesture = false
  let pinch = { distance: 0, mid: { x: 0, y: 0 }, mode: '' as '' | 'zoom' | 'scroll' }
  let scrolled = { x: 0, y: 0 }
  let pending: Point | null = null
  let frame = 0

  // Position on the PC screen; the picture is letterboxed inside the canvas
  const toScreen = (canvas: HTMLCanvasElement, p: Point) => {
    const rect = canvas.getBoundingClientRect()
    const { width, height } = screen()
    const scale = Math.min(rect.width / width, rect.height / height)
    const left = rect.left + (rect.width - width * scale) / 2
    const top = rect.top + (rect.height - height * scale) / 2
    const clamp = (v: number, max: number) => Math.max(0, Math.min(max - 1, Math.round(v)))
    return { x: clamp((p.x - left) / scale, width), y: clamp((p.y - top) / scale, height) }
  }

  // At most one move per screen refresh, so moves never queue up
  const flush = () => {
    cancelAnimationFrame(frame)
    frame = 0
    if (pending) send({ type: 'MouseMove', ...pending })
    pending = null
  }
  const move = (canvas: HTMLCanvasElement, p: Point) => {
    pending = toScreen(canvas, p)
    frame ||= requestAnimationFrame(flush)
  }
  const button = (name: string, down: boolean) => {
    flush()
    send({ type: 'MouseButton', button: name, down })
  }
  const click = (name: string) => { button(name, true); button(name, false) }

  const scroll = (dx: number, dy: number) => {
    scrolled = { x: scrolled.x + dx, y: scrolled.y + dy }
    if (Math.abs(scrolled.y) >= SCROLL_STEP) {
      send({ type: 'MouseScroll', deltaX: 0, deltaY: Math.sign(scrolled.y) })
      scrolled.y = 0
    }
    if (Math.abs(scrolled.x) >= SCROLL_STEP) {
      send({ type: 'MouseScroll', deltaX: Math.sign(scrolled.x), deltaY: 0 })
      scrolled.x = 0
    }
  }

  const pair = () => {
    const [a, b] = [...touches.values()]
    return {
      distance: Math.hypot(a.x - b.x, a.y - b.y),
      mid: { x: (a.x + b.x) / 2, y: (a.y + b.y) / 2 },
    }
  }

  const twoFingers = (canvas: HTMLCanvasElement) => {
    const now = pair()
    const current = view()
    if (!pinch.mode) {
      if (Math.abs(now.distance - pinch.distance) > 24) pinch.mode = 'zoom'
      else if (Math.hypot(now.mid.x - pinch.mid.x, now.mid.y - pinch.mid.y) > SLOP) {
        pinch.mode = current.scale > 1 ? 'zoom' : 'scroll'
      } else return
    }
    if (pinch.mode === 'scroll') {
      // Content follows the fingers, as on a phone
      scroll(pinch.mid.x - now.mid.x, pinch.mid.y - now.mid.y)
    } else {
      const scale = Math.max(1, Math.min(5, current.scale * (now.distance / pinch.distance)))
      const box = canvas.parentElement!.parentElement!.getBoundingClientRect()
      const cx = now.mid.x - (box.left + box.width / 2)
      const cy = now.mid.y - (box.top + box.height / 2)
      const ratio = scale / current.scale
      const limit = (v: number, size: number) => Math.max(-size * (scale - 1) / 2, Math.min(size * (scale - 1) / 2, v))
      setView({
        scale,
        x: limit(cx - (cx - current.x) * ratio + now.mid.x - pinch.mid.x, box.width),
        y: limit(cy - (cy - current.y) * ratio + now.mid.y - pinch.mid.y, box.height),
      })
    }
    pinch = { ...pinch, distance: now.distance, mid: now.mid }
  }

  const finish = (e: React.PointerEvent<HTMLCanvasElement>, cancelled: boolean) => {
    const point = { x: e.clientX, y: e.clientY }
    if (e.pointerType !== 'touch') {
      move(e.currentTarget, point)
      button((['left', 'middle', 'right'] as const)[e.button] ?? 'left', false)
      return
    }
    if (!touches.delete(e.pointerId)) return
    window.clearTimeout(holdTimer)
    if (touches.size > 0) return
    if (dragging) button('left', false)
    else if (!gesture && !moved && !cancelled) {
      move(e.currentTarget, start)
      click(held ? 'right' : 'left')
    }
    gesture = dragging = held = moved = false
  }

  return {
    /** PC screen position under a mouse or finger on the picture */
    locate: toScreen,
    down(e: React.PointerEvent<HTMLCanvasElement>) {
      e.preventDefault()
      const canvas = e.currentTarget
      const point = { x: e.clientX, y: e.clientY }
      canvas.setPointerCapture(e.pointerId)
      if (e.pointerType !== 'touch') {
        // preventDefault also blocks the focus change that keyboard input needs
        canvas.focus()
        move(canvas, point)
        button((['left', 'middle', 'right'] as const)[e.button] ?? 'left', true)
        return
      }
      touches.set(e.pointerId, point)
      window.clearTimeout(holdTimer)
      if (touches.size === 1) {
        start = point
        holdTimer = window.setTimeout(() => {
          held = true
          navigator.vibrate?.(30)
        }, HOLD_MS)
      } else if (touches.size === 2) {
        if (dragging) button('left', false)
        dragging = false
        gesture = true
        scrolled = { x: 0, y: 0 }
        pinch = { ...pair(), mode: '' }
      }
    },
    move(e: React.PointerEvent<HTMLCanvasElement>) {
      const point = { x: e.clientX, y: e.clientY }
      if (e.pointerType !== 'touch') {
        move(e.currentTarget, point)
        return
      }
      if (!touches.has(e.pointerId)) return
      touches.set(e.pointerId, point)
      if (touches.size === 2) twoFingers(e.currentTarget)
      if (gesture) return
      if (!moved && Math.hypot(point.x - start.x, point.y - start.y) > SLOP) {
        moved = true
        window.clearTimeout(holdTimer)
        if (held) {
          move(e.currentTarget, start)
          button('left', true)
          dragging = true
        }
      }
      if (moved) move(e.currentTarget, point)
    },
    up: (e: React.PointerEvent<HTMLCanvasElement>) => finish(e, false),
    cancel: (e: React.PointerEvent<HTMLCanvasElement>) => finish(e, true),
    wheel: (e: React.WheelEvent) => scroll(e.deltaX, e.deltaY),
  }
}
