import { Component, type ReactNode } from 'react'
import Troubleshooting from './Troubleshooting'

interface Props { title: string; message: string; details?: string }

/** Full-page message with a way back. Plain links reload the app, which also clears a broken state. */
export function ErrorScreen({ title, message, details }: Props) {
  const base = import.meta.env.BASE_URL
  return (
    <div className="min-h-screen flex items-center justify-center px-4 py-8">
      <div className="card w-full max-w-sm text-center space-y-4">
        <img src="/brand/mark.png" alt="Dhurta Host" width={64} height={64} className="mx-auto" />
        <h1 className="text-lg font-semibold text-white">{title}</h1>
        <p className="text-sm text-zinc-400">{message}</p>
        {details && <p className="text-xs font-mono text-zinc-500 break-words">{details}</p>}
        <div className="flex gap-3">
          <a href={base} className="btn-secondary flex-1">Back to home</a>
          <a href={`${base}auth`} className="btn-primary flex-1">Connect again</a>
        </div>
        <Troubleshooting />
      </div>
    </div>
  )
}

export class ErrorBoundary extends Component<{ children: ReactNode }, { failed: boolean }> {
  state = { failed: false, details: '' }

  static getDerivedStateFromError(error: unknown) {
    return { failed: true, details: error instanceof Error ? error.message : String(error) }
  }

  render() {
    return this.state.failed
      ? <ErrorScreen title="Something went wrong" message="This page stopped working. Your PC is not affected." details={this.state.details} />
      : this.props.children
  }
}
