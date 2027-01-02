import type { ButtonHTMLAttributes } from 'react'

// Simple line drawings on a 24 x 24 grid
const ICONS = {
  keyboard: 'M3 6h18v12H3zM7 10h.01M11 10h.01M15 10h.01M18 10h.01M7 14h10',
  quality: 'M4 7h10M18 7h2M4 17h4M12 17h8M14 4v6M8 14v6',
  screen: 'M3 4h18v12H3zM9 20h6M12 16v4',
  chat: 'M4 5h16v11H9l-5 4z',
  record: 'M12 4a8 8 0 1 0 0 16 8 8 0 0 0 0-16zM12 9a3 3 0 1 0 0 6 3 3 0 0 0 0-6z',
  stop: 'M7 7h10v10H7z',
  pause: 'M9 6v12M15 6v12',
  play: 'M8 5l11 7-11 7z',
  camera: 'M3 8h4l2-3h6l2 3h4v11H3zM12 10a3 3 0 1 0 0 6 3 3 0 0 0 0-6z',
  admin: 'M12 3l8 3v6c0 5-4 8-8 9-4-1-8-4-8-9V6z',
  app: 'M4 5h16v14H4zM4 9h16M7 7h.01M10 7h.01',
  shot: 'M4 8V4h4M16 4h4v4M20 16v4h-4M8 20H4v-4M8 12h8M12 8v8',
  sound: 'M4 9h4l5-4v14l-5-4H4zM16 9a4 4 0 0 1 0 6M19 6a8 8 0 0 1 0 12',
  muted: 'M4 9h4l5-4v14l-5-4H4zM17 10l4 4M21 10l-4 4',
  files: 'M3 6h6l2 2h10v11H3z',
  full: 'M4 9V4h5M15 4h5v5M20 15v5h-5M9 20H4v-5',
  unfull: 'M9 4v5H4M20 9h-5V4M15 20v-5h5M4 15h5v5',
  fit: 'M4 4h16v16H4zM9 9h6v6H9z',
  copy: 'M9 9h11v11H9zM5 15H4V4h11v1',
  paste: 'M8 5H5v16h14V5h-3M8 3h8v4H8zM8 12h8M8 16h5',
  tips: 'M12 3a9 9 0 1 0 0 18 9 9 0 0 0 0-18zM9.5 9a2.5 2.5 0 1 1 3.5 2.3c-.7.4-1 .9-1 1.7M12 17h.01',
  lock: 'M6 11h12v9H6zM8 11V8a4 4 0 0 1 8 0v3M12 14v3',
  power: 'M12 3v9M7 6a8 8 0 1 0 10 0',
  hide: 'M6 15l6-6 6 6',
  menu: 'M4 6h16M4 12h16M4 18h16',
}

type Props = ButtonHTMLAttributes<HTMLButtonElement> & {
  icon: keyof typeof ICONS
  label: string
  /** A small number or dot on the corner. */
  badge?: string | number
}

/** A menu button as a small tile: an icon with a short name under it, as touch screens cannot hover. */
export default function ToolButton({ icon, label, badge, title, className = '', ...rest }: Props) {
  return (
    <button type="button" title={title ?? label} aria-label={title ?? label}
      className={`relative shrink-0 w-11 h-10 flex flex-col items-center justify-center gap-0.5 rounded-md text-zinc-200 hover:bg-surface-3 aria-pressed:bg-surface-3 ${className}`}
      {...rest}>
      <svg viewBox="0 0 24 24" className="w-[18px] h-[18px]" fill="none" stroke="currentColor" strokeWidth="1.8" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
        <path d={ICONS[icon]} />
      </svg>
      <span className="max-w-full truncate text-[9px] leading-none tabular-nums">{label}</span>
      {!!badge && <span className="absolute top-0 right-0.5 min-w-3.5 px-0.5 rounded-full bg-red-500 text-white text-[9px] leading-3.5 text-center">{badge}</span>}
    </button>
  )
}
