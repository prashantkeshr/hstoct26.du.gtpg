import { useEffect, useRef, useState } from 'react'

interface Props {
  send: (msg: Record<string, unknown>) => void
  /** False for a Dhurta Host older than 0.4: it gets key presses instead of text */
  canType: boolean
}

type Key = [label: string, key: string, code: string]

const MODIFIERS: Key[] = [
  ['Ctrl', 'Control', 'ControlLeft'], ['Alt', 'Alt', 'AltLeft'],
  ['Shift', 'Shift', 'ShiftLeft'], ['Win', 'Meta', 'MetaLeft'],
]
const KEYS: Key[] = [
  ['Esc', 'Escape', 'Escape'], ['Tab', 'Tab', 'Tab'], ['Enter', 'Enter', 'Enter'],
  ['⌫', 'Backspace', 'Backspace'], ['Del', 'Delete', 'Delete'],
  ['←', 'ArrowLeft', 'ArrowLeft'], ['↑', 'ArrowUp', 'ArrowUp'],
  ['↓', 'ArrowDown', 'ArrowDown'], ['→', 'ArrowRight', 'ArrowRight'],
  ['Home', 'Home', 'Home'], ['End', 'End', 'End'],
  ['PgUp', 'PageUp', 'PageUp'], ['PgDn', 'PageDown', 'PageDown'],
]
const FUNCTION_KEYS: Key[] = Array.from({ length: 12 }, (_, i) => [`F${i + 1}`, `F${i + 1}`, `F${i + 1}`])
const SHORTCUTS: [label: string, keys: string[]][] = [
  ['Copy', ['ControlLeft', 'KeyC']], ['Paste', ['ControlLeft', 'KeyV']], ['Cut', ['ControlLeft', 'KeyX']],
  ['Undo', ['ControlLeft', 'KeyZ']], ['Select all', ['ControlLeft', 'KeyA']], ['Save', ['ControlLeft', 'KeyS']],
  ['Alt+Tab', ['AltLeft', 'Tab']], ['Desktop', ['MetaLeft', 'KeyD']], ['Task manager', ['ControlLeft', 'ShiftLeft', 'Escape']],
]
// The text box always holds some filler so that Backspace has something to delete
const FILLER = '    '

// US-layout keys for one character, or null if it has no key of its own
const PLAIN = "`-=[]\\;',./ "
const SHIFTED = '~_+{}|:"<>?'
const PUNCTUATION = ['Backquote', 'Minus', 'Equal', 'BracketLeft', 'BracketRight', 'Backslash', 'Semicolon', 'Quote', 'Comma', 'Period', 'Slash', 'Space']
const DIGIT_SYMBOLS = ')!@#$%^&*('

function keysFor(char: string): string[] | null {
  if (/[a-z]/.test(char)) return [`Key${char.toUpperCase()}`]
  if (/[A-Z]/.test(char)) return ['ShiftLeft', `Key${char}`]
  if (/[0-9]/.test(char)) return [`Digit${char}`]
  if (char === '\n') return ['Enter']
  if (PLAIN.includes(char)) return [PUNCTUATION[PLAIN.indexOf(char)]]
  if (SHIFTED.includes(char)) return ['ShiftLeft', PUNCTUATION[SHIFTED.indexOf(char)]]
  if (DIGIT_SYMBOLS.includes(char)) return ['ShiftLeft', `Digit${DIGIT_SYMBOLS.indexOf(char)}`]
  return null
}

const buttonClass = 'shrink-0 min-w-10 h-9 px-2.5 rounded-md text-xs font-medium border border-border'
const keepFocus = (e: React.PointerEvent) => e.preventDefault()

export default function KeyboardBar({ send, canType }: Props) {
  const inputRef = useRef<HTMLTextAreaElement>(null)
  const sentRef = useRef(FILLER)
  const [held, setHeld] = useState<string[]>([])
  const [showFunctionKeys, setShowFunctionKeys] = useState(false)

  useEffect(() => { inputRef.current?.focus() }, [])

  const key = (type: 'KeyDown' | 'KeyUp', code: string, name = '') => send({ type, code, key: name })

  // Sticky modifiers apply to the next key only
  const press = (codes: string[]) => {
    const all = [...held, ...codes]
    all.forEach((c) => key('KeyDown', c))
    ;[...all].reverse().forEach((c) => key('KeyUp', c))
    setHeld([])
  }

  const reset = () => {
    sentRef.current = FILLER
    if (inputRef.current) inputRef.current.value = FILLER
  }

  // Phone keyboards rewrite whole words (autocorrect), so send the difference
  const handleInput = () => {
    const value = inputRef.current?.value ?? ''
    const before = sentRef.current
    let same = 0
    while (same < value.length && value[same] === before[same]) same++
    const added = value.slice(same)
    for (let i = same; i < before.length; i++) press(['Backspace'])
    if (added) {
      const shortcut = held.length > 0 && added.length === 1 ? keysFor(added.toLowerCase()) : null
      if (shortcut) press(shortcut)
      else if (canType) send({ type: 'TextInput', text: added })
      else Array.from(added).forEach((char) => { const keys = keysFor(char); if (keys) press(keys) })
    }
    sentRef.current = value
    if (value.length > 200 || value.length < 2) reset()
  }

  // Changes are read from the end of the box, so the cursor must stay there
  const caretToEnd = () => {
    const box = inputRef.current
    if (box && box.selectionStart !== box.value.length) box.setSelectionRange(box.value.length, box.value.length)
  }

  const renderKey = ([label, name, code]: Key) => (
    <button key={code} type="button" onPointerDown={keepFocus} onClick={() => press([code])}
      aria-label={name} className={`${buttonClass} bg-surface-2 text-zinc-200`}>
      {label}
    </button>
  )

  return (
    <div className="shrink-0 w-full bg-surface-1 border-t border-border p-2 space-y-2">
      <textarea
        ref={inputRef}
        defaultValue={FILLER}
        onInput={handleInput}
        onFocus={() => { reset(); caretToEnd() }}
        onSelect={caretToEnd}
        onClick={caretToEnd}
        onKeyUp={caretToEnd}
        onKeyDown={(e) => { if (e.key === 'Enter') { e.preventDefault(); press(['Enter']); reset() } }}
        rows={1}
        autoCapitalize="off"
        autoComplete="off"
        autoCorrect="off"
        spellCheck={false}
        aria-label="Type on the PC"
        className="input resize-none whitespace-pre overflow-hidden"
      />
      <p className="text-[11px] text-zinc-500">
        Tap the box above to open your keyboard. What you type goes to the PC.
        {!canType && ' Update Dhurta Host on your PC for emoji and other languages.'}
      </p>
      <div className="flex gap-1.5 overflow-x-auto pb-1">
        {MODIFIERS.map(([label, , code]) => (
          <button key={code} type="button" onPointerDown={keepFocus} aria-pressed={held.includes(code)}
            onClick={() => setHeld((h) => h.includes(code) ? h.filter((c) => c !== code) : [...h, code])}
            className={`${buttonClass} ${held.includes(code) ? 'bg-pink-600 text-white' : 'bg-surface-2 text-zinc-200'}`}>
            {label}
          </button>
        ))}
        <button type="button" onPointerDown={keepFocus} onClick={() => setShowFunctionKeys((v) => !v)}
          aria-pressed={showFunctionKeys} className={`${buttonClass} bg-surface-2 text-zinc-200`}>
          Fn
        </button>
        {(showFunctionKeys ? FUNCTION_KEYS : KEYS).map(renderKey)}
      </div>
      <div className="flex gap-1.5 overflow-x-auto pb-1">
        {SHORTCUTS.map(([label, codes]) => (
          <button key={label} type="button" onPointerDown={keepFocus} onClick={() => press(codes)}
            className={`${buttonClass} bg-surface-2 text-zinc-300`}>
            {label}
          </button>
        ))}
      </div>
    </div>
  )
}
