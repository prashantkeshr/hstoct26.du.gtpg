import { useState, type InputHTMLAttributes } from 'react'

/** A password box with a button to show what was typed. */
export default function PasswordInput({ className = 'input', ...props }: InputHTMLAttributes<HTMLInputElement>) {
  const [shown, setShown] = useState(false)
  return (
    <div className="relative">
      <input {...props} type={shown ? 'text' : 'password'} className={`${className} pr-16`}
        autoCapitalize="none" autoCorrect="off" spellCheck={false} />
      <button type="button" aria-pressed={shown} aria-label={shown ? 'Hide password' : 'Show password'}
        className="absolute inset-y-0 right-0 px-3 text-xs text-zinc-400 hover:text-zinc-200"
        onClick={() => setShown((s) => !s)}>
        {shown ? 'Hide' : 'Show'}
      </button>
    </div>
  )
}
