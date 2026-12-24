import { getEndpoint } from './auth'

export interface SharedFile { id: string; name: string; size: number }

// The tunnel limits request size, so files travel in pieces
const CHUNK = 4 * 1024 * 1024

const url = (path: string) => `${getEndpoint() ?? ''}/api/files${path}`

async function request(path: string, key: string, init: RequestInit = {}) {
  const res = await fetch(url(path), { ...init, headers: { 'X-File-Key': key } })
  if (res.status === 403) throw new Error('Turn on file transfer in Dhurta Host on your PC.')
  if (!res.ok) throw new Error('The PC did not accept the request. Reconnect and try again.')
  return res.json()
}

export const listFiles = (key: string): Promise<SharedFile[]> => request('/', key)

export async function uploadFile(key: string, file: File, onProgress: (fraction: number) => void): Promise<string> {
  const id = [...crypto.getRandomValues(new Uint8Array(16))].map((b) => b.toString(16).padStart(2, '0')).join('')
  let offset = 0
  for (;;) {
    const query = `?name=${encodeURIComponent(file.name)}&offset=${offset}&total=${file.size}`
    const { saved } = await request(`/upload/${id}${query}`, key, { method: 'POST', body: file.slice(offset, offset + CHUNK) })
    offset = Math.min(file.size, offset + CHUNK)
    onProgress(file.size ? offset / file.size : 1)
    if (saved) return saved
    if (offset >= file.size) throw new Error('The PC did not confirm the file.')
  }
}

/** Moves just-sent files to where they were dropped, or to the window in front. Returns what happened. */
export async function placeFiles(key: string, names: string[], mode: 'drop' | 'paste', at = { x: 0, y: 0 }): Promise<string> {
  const res = await fetch(url('/place'), {
    method: 'POST',
    headers: { 'X-File-Key': key, 'Content-Type': 'application/json' },
    body: JSON.stringify({ names, mode, ...at }),
  })
  if (res.status === 404) return 'Saved in Downloads\\Dhurta. Update Dhurta Host to drop files in place.'
  const body = await res.json().catch(() => ({}))
  if (!res.ok) return body.error ?? 'Saved in Downloads\\Dhurta.'
  if (body.where === 'folder') return `Saved in ${body.folder}`
  if (body.where === 'app') return 'Pasted into the app on the PC'
  return 'Saved in Downloads\\Dhurta'
}

// The browser downloads it itself, so large files are not held in memory
export async function downloadFile(key: string, file: SharedFile) {
  const { ticket } = await request(`/${file.id}/ticket`, key, { method: 'POST' })
  const link = document.createElement('a')
  link.href = url(`/download/${ticket}`)
  link.download = file.name
  link.click()
}
