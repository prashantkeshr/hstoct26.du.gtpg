import { useCallback, useEffect, useState } from 'react'
import { downloadFile, listFiles, uploadFile, type SharedFile } from '../services/files'

const size = (bytes: number) => bytes < 1_048_576 ? `${Math.ceil(bytes / 1024)} KB` : `${(bytes / 1_048_576).toFixed(1)} MB`

interface Props { fileKey: string; onClose: () => void; onPasteFiles: (files: File[]) => void }

export default function FilesPanel({ fileKey, onClose, onPasteFiles }: Props) {
  const [files, setFiles] = useState<SharedFile[]>([])
  const [status, setStatus] = useState('')
  const [busy, setBusy] = useState(false)

  const fail = (e: unknown) => setStatus(e instanceof Error && e.name !== 'TypeError' ? e.message : 'The connection to the PC was lost.')

  const refresh = useCallback(() => {
    listFiles(fileKey).then(setFiles).catch(fail)
  }, [fileKey])

  useEffect(() => { refresh() }, [refresh])

  const send = async (list: FileList) => {
    setBusy(true)
    try {
      for (const file of Array.from(list)) {
        const saved = await uploadFile(fileKey, file, (f) => setStatus(`Sending ${file.name}: ${Math.round(f * 100)}%`))
        setStatus(`Saved on the PC as ${saved} in Downloads\\Dhurta`)
      }
    } catch (e) { fail(e) }
    setBusy(false)
  }

  return (
    <div className="absolute inset-0 z-30 bg-black/80 flex items-center justify-center p-4">
      <div className="card w-full max-w-sm max-h-full overflow-y-auto space-y-4" role="dialog" aria-label="Files">
        <div>
          <h2 className="text-sm font-semibold text-white mb-2">Send to the PC</h2>
          <label className={`btn-primary w-full cursor-pointer ${busy ? 'opacity-50 pointer-events-none' : ''}`}>
            {busy ? 'Sending…' : 'Send file'}
            <input type="file" multiple className="sr-only" disabled={busy}
              onChange={(e) => { if (e.target.files?.length) send(e.target.files); e.target.value = '' }} />
          </label>
          <label className="btn-secondary w-full cursor-pointer mt-2">
            Send and paste into the open window
            <input type="file" multiple className="sr-only"
              onChange={(e) => { if (e.target.files?.length) onPasteFiles(Array.from(e.target.files)); e.target.value = '' }} />
          </label>
          <p className="text-xs text-zinc-500 mt-2">On a computer you can also drag files onto the picture: onto the desktop or a folder to save them there.</p>
        </div>

        <div>
          <div className="flex items-center justify-between mb-2">
            <h2 className="text-sm font-semibold text-white">Shared by the PC</h2>
            <button type="button" onClick={refresh} className="text-xs text-blue-400">Refresh</button>
          </div>
          {files.length === 0 && <p className="text-xs text-zinc-500">Nothing yet. Copy files on the PC and tap Copy here, or use Dhurta Host → Files → Share files.</p>}
          <ul className="space-y-1.5">
            {files.map((file) => (
              <li key={file.id} className="flex items-center gap-2 text-xs">
                <span className="flex-1 truncate text-zinc-200">{file.name}</span>
                <span className="text-zinc-500">{size(file.size)}</span>
                <button type="button" className="btn-secondary !py-1 !px-2 text-xs"
                  onClick={() => downloadFile(fileKey, file).catch(fail)}>Download</button>
              </li>
            ))}
          </ul>
        </div>

        {status && <p className="text-xs text-zinc-300 break-words" role="status">{status}</p>}
        <button type="button" onClick={onClose} className="btn-secondary w-full">Close</button>
      </div>
    </div>
  )
}
