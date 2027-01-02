// Our own drawings of Windows-style hardware, built in 3D with CSS. Dhurta Host is open on every screen.
import { useEffect, useRef, useState, type CSSProperties, type ReactNode } from 'react'
import { QR_PATH, QR_SIZE } from './siteQr'

const METAL = 'linear-gradient(135deg,#f8fafc 0%,#9ca3af 22%,#4b5563 48%,#cbd5e1 72%,#6b7280 100%)'
const DECK = 'linear-gradient(180deg,#5b606b 0%,#8d93a0 12%,#b9bec8 100%)'
const box = (left: number, top: number, width: number, height: number, more: CSSProperties = {}): CSSProperties =>
  ({ position: 'absolute', left, top, width, height, ...more })

/** A stage drawn at a fixed size and shrunk to whatever width it is given. */
function Stage({ width, height, label, children }: { width: number; height: number; label: string; children: ReactNode }) {
  const ref = useRef<HTMLDivElement>(null)
  const [scale, setScale] = useState(0)
  useEffect(() => {
    const watch = new ResizeObserver(([entry]) => setScale(Math.min(1.1, entry.contentRect.width / width)))
    watch.observe(ref.current!)
    return () => watch.disconnect()
  }, [width])
  return (
    <div ref={ref} role="img" aria-label={label} className="w-full overflow-hidden" style={{ height: height * scale }}>
      <div aria-hidden="true" style={{ position: 'relative', width, height, transformOrigin: 'top left', transform: `scale(${scale})`, perspective: 1500, perspectiveOrigin: '50% 20%' }}>
        {children}
      </div>
    </div>
  )
}

/** The desktop wallpaper: a flower of folded ribbons. */
function Wallpaper({ id }: { id: string }) {
  return (
    <svg style={{ position: 'absolute', inset: 0 }} width="100%" height="100%" viewBox="0 0 400 260" preserveAspectRatio="xMidYMid slice">
      <defs>
        <radialGradient id={`${id}-sky`} cx="50%" cy="60%" r="75%"><stop offset="0" stopColor="#4c1d95" /><stop offset="1" stopColor="#0b0614" /></radialGradient>
        <linearGradient id={`${id}-petal`} x1="0" y1="1" x2="1" y2="0"><stop offset="0" stopColor="#7c3aed" /><stop offset="0.55" stopColor="#ec4899" /><stop offset="1" stopColor="#fbbf24" /></linearGradient>
      </defs>
      <rect width="400" height="260" fill={`url(#${id}-sky)`} />
      {[-78, -52, -26, 0, 26, 52, 78].map((turn) => (
        <path key={turn} d="M200 262C138 222 142 110 200 62C258 110 262 222 200 262Z" transform={`rotate(${turn} 200 250)`}
          fill={`url(#${id}-petal)`} fillOpacity="0.45" stroke="#fbcfe8" strokeOpacity="0.3" strokeWidth="0.8" />
      ))}
    </svg>
  )
}

const GRADIENT = 'linear-gradient(100deg,#db2777,#7c3aed)'
const screen: CSSProperties = { position: 'relative', width: '100%', height: '100%', overflow: 'hidden', background: '#09070b', color: '#fff', textAlign: 'center' }

const Mark = ({ size }: { size: number }) => <img src="/brand/mark.png" alt="" width={size} height={size} style={{ display: 'inline-block', verticalAlign: 'middle' }} />
const Title = ({ size }: { size: number }) => (
  <span style={{ fontSize: size, fontWeight: 600, whiteSpace: 'nowrap' }}>Dhurta <span style={{ color: '#ec4899' }}>Host</span></span>
)
const Pill = ({ children, quiet, size = 10 }: { children: ReactNode; quiet?: boolean; size?: number }) => (
  <span style={{ display: 'inline-block', padding: `${size * 0.5}px ${size * 1.2}px`, borderRadius: size * 0.7, fontSize: size, fontWeight: 500, whiteSpace: 'nowrap', background: quiet ? '#27232f' : GRADIENT }}>{children}</span>
)
const Online = ({ size }: { size: number }) => (
  <span style={{ fontSize: size, color: '#a1a1aa' }}><span style={{ display: 'inline-block', width: size * 0.7, height: size * 0.7, borderRadius: 99, background: '#4ade80', marginRight: 4 }} />Ready to connect</span>
)

/** A real code that opens host.dhurta.com. */
const Code = ({ size }: { size: number }) => (
  <svg width={size} height={size} viewBox={`-2 -2 ${QR_SIZE + 4} ${QR_SIZE + 4}`} shapeRendering="crispEdges" style={{ display: 'inline-block', flexShrink: 0 }}>
    <rect x="-2" y="-2" width={QR_SIZE + 4} height={QR_SIZE + 4} rx="1.5" fill="#fff" />
    <path d={QR_PATH} fill="#09070b" />
  </svg>
)

/** On the PC: the Dhurta Host window with its code. */
function HostWindow() {
  return (
    <div style={screen}>
      <Wallpaper id="pc" />
      <div style={box(46, 18, 430, 256, { borderRadius: 12, overflow: 'hidden', background: 'rgba(14,11,20,.96)', border: '1px solid rgba(255,255,255,.14)', boxShadow: '0 18px 40px rgba(0,0,0,.6)', textAlign: 'left' })}>
        <div style={{ display: 'flex', alignItems: 'center', gap: 7, padding: '8px 12px', borderBottom: '1px solid rgba(255,255,255,.08)' }}>
          <Mark size={18} /><Title size={13} /><span style={{ marginLeft: 'auto', color: '#a1a1aa', fontSize: 11, letterSpacing: 8 }}>─□✕</span>
        </div>
        <div style={{ display: 'flex', gap: 22, padding: '20px 22px', alignItems: 'center' }}>
          <div style={{ flex: 1 }}>
            <Online size={11} />
            <div style={{ fontSize: 20, fontWeight: 600, margin: '6px 0 4px' }}>Scan to connect</div>
            <div style={{ fontSize: 11, color: '#a1a1aa', lineHeight: 1.5 }}>Open your phone camera on this code, or type the address in any browser.</div>
            <div style={{ margin: '12px 0', padding: '7px 10px', borderRadius: 7, background: '#1c1826', fontSize: 12 }}>host.dhurta.com</div>
            <Pill>Copy link</Pill> <Pill quiet>Settings</Pill>
          </div>
          <Code size={150} />
        </div>
      </div>
      <div style={box(0, 286, 522, 26, { background: 'rgba(13,10,20,.85)', display: 'flex', justifyContent: 'center', alignItems: 'center', gap: 8 })}>
        {['#60a5fa', '#e4e4e7', '#fbbf24', '#34d399'].map((c) => <span key={c} style={{ width: 13, height: 13, borderRadius: 3, background: c }} />)}
        <Mark size={17} />
      </div>
    </div>
  )
}

/** On the laptop: the PC's screen, live inside a browser. */
function LiveSession() {
  return (
    <div style={screen}>
      <div style={{ display: 'flex', alignItems: 'center', gap: 6, height: 22, padding: '0 8px', background: '#1c1826' }}>
        {[0, 1, 2].map((i) => <span key={i} style={{ width: 6, height: 6, borderRadius: 9, background: '#52525b' }} />)}
        <span style={{ margin: '0 auto', width: 180, borderRadius: 6, background: '#09070b', fontSize: 8.5, lineHeight: '15px', color: '#d4d4d8' }}>host.dhurta.com</span>
      </div>
      <div style={{ position: 'absolute', inset: '22px 0 0' }}>
        <Wallpaper id="laptop" />
        <div style={box(0, 0, 322, 188, { display: 'flex', flexDirection: 'column', alignItems: 'center' })}>
          <div style={{ marginTop: 8, display: 'flex', gap: 9, padding: '5px 10px', borderRadius: 99, background: 'rgba(9,7,11,.92)', border: '1px solid rgba(255,255,255,.2)', fontSize: 8 }}>
            <span style={{ color: '#4ade80' }}>● Live</span><span>Keys</span><span>Files</span><span>Chat</span><span>Camera</span><span style={{ color: '#f87171' }}>End</span>
          </div>
          <div style={{ marginTop: 24, width: 150, padding: 12, borderRadius: 10, background: 'rgba(14,11,20,.94)', border: '1px solid rgba(255,255,255,.14)' }}>
            <Mark size={30} /><br /><Title size={13} /><br /><Online size={8.5} />
          </div>
        </div>
      </div>
    </div>
  )
}

/** On the tablet: signing in to the PC. */
function SignIn() {
  return (
    <div style={{ ...screen, paddingTop: 14 }}>
      <Mark size={34} /><br /><Title size={15} />
      <div style={{ margin: '8px auto 0', width: 160, textAlign: 'left', fontSize: 8, color: '#a1a1aa' }}>
        Password
        <div style={{ margin: '3px 0 8px', padding: '4px 8px', borderRadius: 6, background: '#1c1826', color: '#fff', letterSpacing: 2 }}>••••••••••••</div>
        <div style={{ textAlign: 'center' }}><Pill size={9}>Connect to my PC</Pill></div>
      </div>
    </div>
  )
}

/** On the phone: the home page with the code to share. */
function PhoneHome() {
  return (
    <div style={{ ...screen, paddingTop: 22, background: 'radial-gradient(circle at 50% 0,#2e1065,#09070b 65%)' }}>
      <Mark size={34} /><br /><Title size={13} />
      <div style={{ fontSize: 8, color: '#a1a1aa', margin: '3px 0 10px' }}>Your PC, in any browser</div>
      <Code size={78} />
      <div style={{ fontSize: 8.5, margin: '6px 0 10px' }}>host.dhurta.com</div>
      <Pill size={9}>Open session</Pill>
    </div>
  )
}

/** A glass panel in a metal rim, with light falling across it. */
function Panel({ style, radius, bezel, children }: { style: CSSProperties; radius: number; bezel: number; children: ReactNode }) {
  return (
    <div style={{ ...style, padding: 1.5, borderRadius: radius, background: METAL, boxShadow: '0 30px 45px -18px rgba(0,0,0,.9), 0 0 0 .5px #000' }}>
      <div style={{ position: 'relative', width: '100%', height: '100%', padding: bezel, borderRadius: radius - 1.5, background: '#030304' }}>
        <div style={{ position: 'relative', width: '100%', height: '100%', overflow: 'hidden', borderRadius: Math.max(3, radius - bezel - 2) }}>
          {children}
          <div style={{ position: 'absolute', inset: 0, background: 'linear-gradient(112deg,rgba(255,255,255,.16) 0%,rgba(255,255,255,.05) 34%,transparent 34.2%)' }} />
        </div>
      </div>
    </div>
  )
}

const Floor = ({ left, top, width }: { left: number; top: number; width: number }) => (
  <div style={box(left, top, width, 26, { background: 'radial-gradient(closest-side,rgba(0,0,0,.95),transparent)' })} />
)

/** Rows of keys and a trackpad, lying flat. */
function Keyboard({ pad }: { pad?: boolean }) {
  return (
    <div style={{ padding: '10px 22px' }}>
      {[14, 14, 13, 12, 9].map((count, row) => (
        <div key={row} style={{ display: 'flex', gap: 3, marginBottom: 3 }}>
          {Array.from({ length: count }, (_, i) => (
            <span key={i} style={{ height: pad ? 14 : 19, flex: row === 4 && i === 4 ? 5 : 1, borderRadius: 3, background: 'linear-gradient(180deg,#27272a,#09090b)', boxShadow: '0 1px 0 rgba(255,255,255,.5)' }} />
          ))}
        </div>
      ))}
      <div style={{ margin: '8px auto 0', width: '42%', height: pad ? 34 : 70, borderRadius: 7, background: 'linear-gradient(180deg,rgba(0,0,0,.14),rgba(255,255,255,.18))', boxShadow: 'inset 0 0 0 1px rgba(0,0,0,.25)' }} />
    </div>
  )
}

function Laptop({ left, top, turn, children }: { left: number; top: number; turn: number; children: ReactNode }) {
  return (
    <div style={box(left, top, 360, 290, { transformStyle: 'preserve-3d', transform: `rotateY(${turn}deg)` })}>
      <Panel style={box(12, 0, 336, 224)} radius={14} bezel={7}>{children}</Panel>
      <div style={box(12, 224, 336, 200, { transformOrigin: 'top center', transform: 'rotateX(73deg)', background: DECK, borderRadius: '4px 4px 20px 20px', boxShadow: 'inset 0 -3px 0 #e5e7eb' })}>
        <Keyboard />
        {/* The front edge, which gives the base its thickness */}
        <div style={box(0, 200, 336, 12, { transformOrigin: 'top center', transform: 'rotateX(-73deg)', background: 'linear-gradient(180deg,#f1f5f9,#6b7280 45%,#27272a)', borderRadius: '0 0 16px 16px' })} />
      </div>
    </div>
  )
}

function Phone({ left, top, turn, children }: { left: number; top: number; turn: number; children: ReactNode }) {
  return (
    <div style={box(left, top, 124, 254, { transform: `rotateY(${turn}deg)` })}>
      <div style={box(turn < 0 ? 5 : -5, 2, 124, 254, { borderRadius: 24, background: 'linear-gradient(90deg,#27272a,#9ca3af)' })} />
      <Panel style={box(0, 0, 124, 254)} radius={24} bezel={4}>
        {children}
        <span style={{ position: 'absolute', top: 7, left: '50%', marginLeft: -4, width: 8, height: 8, borderRadius: 8, background: '#000', boxShadow: '0 0 0 1px #27272a' }} />
      </Panel>
    </div>
  )
}

/** The PC at home with Dhurta Host open, and the same on a laptop, a tablet and a phone. */
export function Devices() {
  return (
    <Stage width={960} height={660} label="Dhurta Host open on a Windows PC, a laptop, a tablet and a phone, with a QR code for host.dhurta.com">
      <div style={box(0, -40, 960, 600, { background: 'radial-gradient(closest-side,rgba(147,51,234,.32),transparent)' })} />
      {/* The surface everything stands on */}
      <div style={box(0, 470, 960, 160, { background: 'radial-gradient(closest-side,rgba(236,72,153,.16),transparent)' })} />

      <Floor left={310} top={430} width={340} />
      <div style={box(444, 346, 72, 96, { background: 'linear-gradient(90deg,#52525b,#f4f4f5 40%,#a1a1aa 65%,#3f3f46)', clipPath: 'polygon(8% 0,92% 0,100% 100%,0 100%)' })} />
      <div style={box(384, 434, 192, 13, { borderRadius: 7, background: METAL, boxShadow: '0 14px 22px -6px #000' })} />
      <Panel style={box(210, 12, 540, 330)} radius={16} bezel={9}><HostWindow /></Panel>

      <Floor left={0} top={566} width={420} />
      <Laptop left={14} top={294} turn={13}><LiveSession /></Laptop>

      <Floor left={566} top={574} width={290} />
      <div style={box(586, 356, 250, 220, { transform: 'rotateY(-12deg)' })}>
        <div style={box(70, 170, 110, 60, { background: 'linear-gradient(180deg,#3f3f46,#d4d4d8)', clipPath: 'polygon(16% 0,84% 0,100% 100%,0 100%)' })} />
        <div style={box(48, 226, 154, 8, { borderRadius: 4, background: METAL })} />
        <Panel style={box(0, 0, 250, 184)} radius={16} bezel={8}><SignIn /></Panel>
      </div>

      <Floor left={806} top={606} width={160} />
      <Phone left={822} top={360} turn={-16}><PhoneHome /></Phone>
    </Stage>
  )
}

/** Guard mode: the laptop's camera notices somebody and the phone is told. */
export function GuardArt() {
  const Person = ({ id, frame }: { id: string; frame?: boolean }) => (
    <svg className="w-full h-full" viewBox="0 0 400 260" preserveAspectRatio="xMidYMid slice">
      <defs><linearGradient id={id} x1="0" y1="0" x2="0" y2="1"><stop offset="0" stopColor="#312e4a" /><stop offset="1" stopColor="#0b0912" /></linearGradient></defs>
      <rect width="400" height="260" fill={`url(#${id})`} />
      <path d="M30 40h90v110H30zM75 40v110M30 95h90M280 190h100M292 190v60M368 190v60" fill="none" stroke="#fff" strokeOpacity="0.1" strokeWidth="5" />
      <circle cx="200" cy="106" r="40" fill="#8b86a3" /><path d="M128 260c0-130 144-130 144 0z" fill="#6f6a88" />
      {frame && <path d="M138 78V52h28M262 78V52h-28M138 192v26h28M262 192v26h-28" fill="none" stroke="#fbbf24" strokeWidth="5" />}
      <circle cx="30" cy="22" r="7" fill="#f87171" />
    </svg>
  )
  return (
    <Stage width={480} height={390} label="A laptop camera noticing somebody and alerting a phone">
      <div style={box(20, 0, 440, 300, { background: 'radial-gradient(closest-side,rgba(236,72,153,.22),transparent)' })} />
      <Floor left={0} top={280} width={400} />
      <Laptop left={0} top={22} turn={18}><Person id="room" frame /></Laptop>
      <Floor left={346} top={300} width={130} />
      <Phone left={350} top={70} turn={-20}>
        <div style={{ position: 'relative', width: '100%', height: '100%' }}>
          <Person id="alert" />
          <div style={{ position: 'absolute', left: 6, right: 6, top: 24, padding: 8, borderRadius: 12, background: 'rgba(255,255,255,.94)', color: '#18181b', fontSize: 9, lineHeight: 1.35 }}>
            <b style={{ display: 'block' }}>Dhurta Host Guard</b>Movement seen on your PC
          </div>
        </div>
      </Phone>
    </Stage>
  )
}
