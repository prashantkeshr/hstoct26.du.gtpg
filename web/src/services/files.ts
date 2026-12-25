import { getEndpoint } from './auth'
import { fileKey, openData, sealData, toLinkSafe } from './secure'
import { holdUpdate } from './update'

export interface SharedFile { id: string; name: string; size: number }

// The tunnel limits request size, so files travel in pieces
const CHUNK = 4 * 1024 * 1024
// An encrypted download is put together in memory before it can be saved
const MAX_DOWNLOAD = 500 * 1024 * 1024

const url = (path: string) => `${getEndpoint() ?? ''}/api/files${path}`
const text = new TextEncoder()

async function call(path: string, key: string, init: RequestInit = {}) {
  const res = await fetch(url(path), { ...init, headers: { 'X-File-Key': key, ...init.headers } })
  if (res.status === 403) throw new Error('Turn on file transfer in Dhurta Host on your PC.')
  return res
}

async function request(path: string, key: string, init: RequestInit = {}) {
  const res = await call(path, key, init)
  if (!res.ok) throw new Error('The PC did not accept the request. Reconnect and try again.')
  return res
}

/** An answer that is sealed on encrypted connections. */
async function answer(res: Response, label: string) {
  const secret = fileKey()
  if (!secret) return res.json()
  return JSON.parse(new TextDecoder().decode(await openData(secret, await res.arrayBuffer(), label)))
}

export const listFiles = async (key: string): Promise<SharedFile[]> => answer(await request('/', key), 'list')

export const newId = () => [...crypto.getRandomValues(new Uint8Array(16))].map((b) => b.toString(16).padStart(2, '0')).join('')

const RETRIES = 6
const wait = (ms: number) => new Promise((done) => window.setTimeout(done, ms))

async function sendPiece(key: string, id: string, file: File, path: string, batch: string, offset: number) {
  const secret = fileKey()
  let name = path
  let body: BodyInit = file.slice(offset, offset + CHUNK)
  if (secret) {
    name = toLinkSafe(await sealData(secret, text.encode(path), 'name'))
    body = await sealData(secret, await body.arrayBuffer(), `up|${id}|${offset}|${file.size}|${batch}|${name}`)
  }
  const query = `?name=${encodeURIComponent(name)}&batch=${batch}&offset=${offset}&total=${file.size}`
  const { saved } = await answer(await request(`/upload/${id}${query}`, key, { method: 'POST', body }), 'saved')
  return saved as string | null
}

/**
 * A broken connection does not start the file again: the PC is asked how much arrived.
 * The key is read on every request because reconnecting gives a new one.
 */
export async function uploadFile(key: () => string, file: File, onProgress: (fraction: number) => void,
  path = file.name, batch = ''): Promise<string> {
  const id = newId()
  let offset = 0
  let failures = 0
  const release = holdUpdate()
  try {
    for (;;) {
      try {
        const saved = await sendPiece(key(), id, file, path, batch, offset)
        failures = 0
        offset = Math.min(file.size, offset + CHUNK)
        onProgress(file.size ? offset / file.size : 1)
        if (saved) return saved
        if (offset >= file.size) throw new Error('The PC did not confirm the file.')
      } catch (e) {
        // TypeError means the network failed; a refusal from the PC is not retried
        if (!(e instanceof TypeError) || ++failures > RETRIES) throw e
        await wait(2000 * failures)
        offset = await request(`/upload/${id}`, key()).then((r) => r.json()).then((r) => r.received as number, () => offset)
      }
    }
  } finally {
    release()
  }
}

/** Sends files and folders. Returns the top-level names saved on the PC. */
export async function uploadItems(key: () => string, items: { file: File; path: string }[],
  report: (text: string) => void): Promise<string[]> {
  const batch = newId()
  const names = new Set<string>()
  for (const [i, { file, path }] of items.entries()) {
    const label = items.length > 1 ? `${i + 1} of ${items.length}: ${file.name}` : file.name
    const saved = await uploadFile(key, file, (f) => report(`Sending ${label} ${Math.round(f * 100)}%`), path, batch)
    names.add(saved.split('/')[0])
  }
  return [...names]
}

/** Moves just-sent files to where they were dropped, or to the window in front. Returns what happened. */
export async function placeFiles(key: string, names: string[], mode: 'drop' | 'paste', at = { x: 0, y: 0 }): Promise<string> {
  const secret = fileKey()
  const json = JSON.stringify({ names, mode, ...at })
  const res = await call('/place', key, {
    method: 'POST',
    headers: { 'Content-Type': secret ? 'application/octet-stream' : 'application/json' },
    body: secret ? await sealData(secret, text.encode(json), 'place') : json,
  })
  if (res.status === 404) return 'Saved in Downloads\\Dhurta. Update Dhurta Host to drop files in place.'
  if (!res.ok) return (await res.json().catch(() => ({}))).error ?? 'Saved in Downloads\\Dhurta.'
  const body = await answer(res, 'placed')
  if (body.where === 'folder') return `Saved in ${body.folder}`
  if (body.where === 'app') return 'Pasted into the app on the PC'
  return 'Saved in Downloads\\Dhurta'
}

const save = (href: string, name: string) => {
  const link = document.createElement('a')
  link.href = href
  link.download = name
  link.click()
}

async function fetchFile(key: string, file: SharedFile, report: (text: string) => void = () => {}) {
  const secret = fileKey()
  if (!secret) {
    // The browser downloads it itself, so large files are not held in memory
    const { ticket } = await (await request(`/${file.id}/ticket`, key, { method: 'POST' })).json()
    save(url(`/download/${ticket}`), file.name)
    return
  }
  if (file.size > MAX_DOWNLOAD) throw new Error('Encrypted downloads are limited to 500 MB per file.')
  const parts: Blob[] = []
  let offset = 0
  do {
    const res = await request(`/${file.id}/piece?offset=${offset}`, key)
    const piece = await openData(secret, await res.arrayBuffer(), `down|${file.id}|${offset}|${file.size}`)
    if (!piece.byteLength && offset < file.size) throw new Error('The file changed while downloading. Try again.')
    parts.push(new Blob([piece]))
    offset += piece.byteLength
    report(`Downloading ${file.name} ${file.size ? Math.round((offset / file.size) * 100) : 100}%`)
  } while (offset < file.size)
  const href = URL.createObjectURL(new Blob(parts))
  save(href, file.name)
  window.setTimeout(() => URL.revokeObjectURL(href), 60_000)
}

export async function downloadFile(key: string, file: SharedFile, report: (text: string) => void = () => {}) {
  const release = holdUpdate()
  try {
    await fetchFile(key, file, report)
  } finally {
    release()
  }
}
