import { useEffect, useRef, useState } from 'react'
import { saveFile } from '../services/recorder'

export interface ChatLine { mine: boolean; text: string; at: number }

interface Props {
  lines: ChatLine[]
  typing: boolean
  onSend: (text: string) => void
  onTyping: () => void
  onClear: () => void
  onClose: () => void
}

const QUICK = ['Hello', 'Are you there?', 'Please wait', 'Done, thank you']
const clock = (at: number) => new Date(at).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' })

export default function ChatPanel({ lines, typing, onSend, onTyping, onClear, onClose }: Props) {
  const [text, setText] = useState('')
  const [copied, setCopied] = useState(-1)
  const end = useRef<HTMLDivElement>(null)
  const told = useRef(0)

  useEffect(() => { end.current?.scrollIntoView({ block: 'end' }) }, [lines.length, typing])

  const submit = () => {
    if (!text.trim()) return
    onSend(text.trim())
    setText('')
  }

  const type = (value: string) => {
    setText(value)
    if (value && Date.now() - told.current > 2000) {
      told.current = Date.now()
      onTyping()
    }
  }

  const copy = (i: number) => navigator.clipboard.writeText(lines[i].text)
    .then(() => { setCopied(i); window.setTimeout(() => setCopied(-1), 1200) }, () => {})

  const save = () => saveFile(new Blob([lines.map((l) => `${clock(l.at)}  ${l.mine ? 'You' : 'PC'}: ${l.text}`).join('\n')],
    { type: 'text/plain' }), `dhurta-chat-${new Date().toISOString().slice(0, 10)}.txt`)

  return (
    <div className="absolute bottom-3 right-3 left-3 sm:left-auto sm:w-96 z-30 card !p-3 flex flex-col gap-2 max-h-[70%]" role="dialog" aria-label="Chat">
      <div className="flex items-center gap-3">
        <h2 className="flex-1 text-sm font-semibold text-white">Chat with the PC</h2>
        {lines.length > 0 && <button type="button" onClick={save} className="text-xs text-zinc-400">Save</button>}
        {lines.length > 0 && <button type="button" onClick={onClear} className="text-xs text-zinc-400">Clear</button>}
        <button type="button" onClick={onClose} className="text-xs text-pink-400">Close</button>
      </div>
      <div className="flex-1 min-h-24 overflow-y-auto space-y-1.5" aria-live="polite">
        {lines.length === 0 && <p className="text-xs text-zinc-500">Messages are not saved unless you tap Save.</p>}
        {lines.map((line, i) => (
          <div key={line.at + '-' + i} className={`flex ${line.mine ? 'justify-end' : 'justify-start'}`}>
            <button type="button" title="Copy" onClick={() => copy(i)}
              className={`max-w-[85%] text-left rounded-2xl px-3 py-1.5 text-xs select-text ${line.mine ? 'bg-pink-800 text-white rounded-br-sm' : 'bg-surface-3 text-zinc-100 rounded-bl-sm'}`}>
              <span className="whitespace-pre-wrap break-words">{line.text}</span>
              <span className="block text-[10px] opacity-60 text-right">{copied === i ? 'Copied' : clock(line.at)}</span>
            </button>
          </div>
        ))}
        {typing && <p className="text-[11px] italic text-zinc-500">PC is typing…</p>}
        <div ref={end} />
      </div>
      <div className="flex gap-1 overflow-x-auto">
        {QUICK.map((quick) => (
          <button key={quick} type="button" onClick={() => onSend(quick)}
            className="shrink-0 rounded-full border border-border px-2.5 py-1 text-[11px] text-zinc-300">{quick}</button>
        ))}
      </div>
      <form onSubmit={(e) => { e.preventDefault(); submit() }} className="flex gap-2 items-end">
        <textarea className="input flex-1 resize-none" rows={2} value={text} maxLength={2000} placeholder="Message"
          onChange={(e) => type(e.target.value)}
          onKeyDown={(e) => { if (e.key === 'Enter' && !e.shiftKey) { e.preventDefault(); submit() } }} />
        <button type="submit" className="btn-primary !px-3 text-sm">Send</button>
      </form>
    </div>
  )
}
