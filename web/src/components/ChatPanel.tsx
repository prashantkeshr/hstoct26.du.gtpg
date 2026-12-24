import { useState } from 'react'

export interface ChatLine { mine: boolean; text: string }

interface Props { lines: ChatLine[]; onSend: (text: string) => void; onClose: () => void }

export default function ChatPanel({ lines, onSend, onClose }: Props) {
  const [text, setText] = useState('')
  const submit = (e: React.FormEvent) => {
    e.preventDefault()
    if (!text.trim()) return
    onSend(text.trim())
    setText('')
  }

  return (
    <div className="absolute bottom-3 right-3 left-3 sm:left-auto sm:w-80 z-30 card space-y-3" role="dialog" aria-label="Chat">
      <div className="flex items-center justify-between">
        <h2 className="text-sm font-semibold text-white">Chat with the PC</h2>
        <button type="button" onClick={onClose} className="text-xs text-pink-400">Close</button>
      </div>
      <ul className="max-h-48 overflow-y-auto space-y-1 text-xs" aria-live="polite">
        {lines.length === 0 && <li className="text-zinc-500">Messages are not saved.</li>}
        {lines.map((line, i) => (
          <li key={i} className={`break-words ${line.mine ? 'text-zinc-400' : 'text-zinc-100'}`}>
            <span className="font-medium">{line.mine ? 'You' : 'PC'}:</span> {line.text}
          </li>
        ))}
      </ul>
      <form onSubmit={submit} className="flex gap-2">
        <input className="input flex-1" value={text} maxLength={2000} placeholder="Message" onChange={(e) => setText(e.target.value)} />
        <button type="submit" className="btn-primary !px-3 text-sm">Send</button>
      </form>
    </div>
  )
}
