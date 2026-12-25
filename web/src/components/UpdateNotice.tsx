import { useUpdate } from '../services/update'

export default function UpdateNotice() {
  const { ready, busy, later } = useUpdate()
  if (!ready) return null

  return (
    <div className="fixed bottom-3 left-1/2 -translate-x-1/2 z-50 w-[min(calc(100%-1.5rem),26rem)] card !p-3 shadow-lg flex flex-wrap items-center gap-2"
      role="status">
      <p className="flex-1 min-w-[12rem] text-xs text-zinc-200">
        <span className="block font-semibold text-white">An update is ready</span>
        {busy ? 'Finish the recording or file transfer first.' : 'It reloads this page. You stay signed in.'}
      </p>
      <button type="button" className="btn-secondary text-xs" onClick={later}>Later</button>
      <button type="button" className="btn-primary text-xs" disabled={busy} onClick={() => window.location.reload()}>Update</button>
    </div>
  )
}
