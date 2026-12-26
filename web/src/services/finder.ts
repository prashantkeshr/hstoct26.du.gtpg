// Finds a paired PC again after its address changes. The PC posts an encrypted, signed note
// on ntfy.sh under a name only key holders know; nothing is asked unless the PC turned it on.
import { parseHostLink } from './hostLink'
import { fileKeyUnder, toLinkSafe } from './secure'

const STORE = 'dh_find'
const RELAY = 'https://ntfy.sh'
const text = new TextEncoder()

// By encryption key: the PC's public key, and the time of the newest note already believed
type Entry = { pub: string; seen: number }

const stored = (): Record<string, Entry> => {
  try { return JSON.parse(localStorage.getItem(STORE) ?? '{}') } catch { return {} }
}
const save = (all: Record<string, Entry>) => localStorage.setItem(STORE, JSON.stringify(all))

const bytes = (value: string) =>
  Uint8Array.from(atob(value.replace(/-/g, '+').replace(/_/g, '/')), (c) => c.charCodeAt(0))
const digest = async (value: string) => new Uint8Array(await crypto.subtle.digest('SHA-256', text.encode(value)))

/** Called on every encrypted sign-in: the PC hands over its public key, or nothing if lookup is off. */
export function rememberFinder(key: string, pub: string | undefined): void {
  const all = stored()
  if (pub) all[key] = { pub, seen: all[key]?.pub === pub ? all[key].seen : 0 }
  else delete all[key]
  save(all)
}

export const canFind = () => Object.keys(stored()).length > 0

export type Found = { url: string; time: number }

async function read(key: string, entry: Entry): Promise<Found | null> {
  const topic = `dh${toLinkSafe(await digest(`dhurta-topic|${key}`)).slice(0, 40)}`
  const res = await fetch(`${RELAY}/${topic}/json?poll=1&since=all`, { signal: AbortSignal.timeout(10_000), referrerPolicy: 'no-referrer' })
  if (!res.ok) return null
  const signer = await crypto.subtle.importKey('spki', bytes(entry.pub), { name: 'ECDSA', namedCurve: 'P-256' }, false, ['verify'])
  const opener = await crypto.subtle.importKey('raw', await digest(`dhurta-find|${key}`), 'AES-GCM', false, ['decrypt'])

  let newest: Found | null = null
  for (const line of (await res.text()).split('\n')) {
    try {
      const note = JSON.parse(line) as { event?: string; message?: string }
      if (note.event !== 'message' || !note.message) continue
      const [body, signature] = note.message.split('.')
      const packet = bytes(body)
      // Only the PC itself can sign, so someone holding the key alone cannot send us elsewhere
      if (!await crypto.subtle.verify({ name: 'ECDSA', hash: 'SHA-256' }, signer, bytes(signature), packet)) continue
      const plain = await crypto.subtle.decrypt({ name: 'AES-GCM', iv: packet.slice(0, 12) }, opener, packet.slice(12))
      const { u, t } = JSON.parse(new TextDecoder().decode(plain)) as { u: string; t: number }
      const url = parseHostLink(u)
      if (url && t >= entry.seen && (!newest || t > newest.time)) newest = { url, time: t }
    } catch { /* anything malformed is not from the PC */ }
  }
  return newest
}

/**
 * The newest address of a paired PC, ready to connect to, or null. With a key, only that PC
 * is looked for; without one, whichever paired PC posted most recently.
 */
export async function findPc(onlyKey?: string): Promise<Found | null> {
  const all = stored()
  let best: (Found & { key: string }) | null = null
  for (const [key, entry] of Object.entries(all)) {
    if (onlyKey && key !== onlyKey) continue
    const found = await read(key, entry).catch(() => null)
    if (found && (!best || found.time > best.time)) best = { ...found, key }
  }
  if (!best) return null
  all[best.key].seen = best.time
  save(all)
  fileKeyUnder(best.url, best.key)
  return { url: best.url, time: best.time }
}
