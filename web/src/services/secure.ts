// End-to-end encryption with the PC. The secret arrives in the part of the link after "#",
// which browsers never send to any server, so the tunnel in the middle cannot learn it.
const STORE = 'dh_e2e'
const text = new TextEncoder()

const stored = (): Record<string, string> => {
  try { return JSON.parse(localStorage.getItem(STORE) ?? '{}') } catch { return {} }
}
const trim = (url: string) => url.replace(/\/+$/, '')

/** Keeps the key from a scanned or copied link, filed under the address it came with. */
export function rememberKey(link: string): void {
  const hash = link.indexOf('#')
  if (hash < 0) return
  const params = new URLSearchParams(link.slice(hash + 1))
  const host = params.get('host'), key = params.get('key')
  if (host && key && /^[\w-]{43}$/.test(key)) localStorage.setItem(STORE, JSON.stringify({ ...stored(), [trim(host)]: key }))
}

/** Files a key under a new address of the same PC. */
export function fileKeyUnder(endpoint: string, key: string): void {
  localStorage.setItem(STORE, JSON.stringify({ ...stored(), [trim(endpoint)]: key }))
}

// PCs this browser has signed in to. A link to any other one gets a warning before the password is asked for
const KNOWN = 'dh_known'
const known = (): string[] => {
  try { return JSON.parse(localStorage.getItem(KNOWN) ?? '[]') } catch { return [] }
}

export function isKnownPc(endpoint: string): boolean {
  const all = stored(), key = all[trim(endpoint)]
  // The key stays the same when the address changes; an address without a key is known only by itself
  if (!key) return known().includes(`host:${trim(endpoint)}`)
  return known().includes(`key:${key}`) || Object.entries(all).some(([name, value]) => name.startsWith('pc:') && value === key)
}

export function markKnownPc(endpoint: string): void {
  const key = stored()[trim(endpoint)]
  const add = [`host:${trim(endpoint)}`, ...(key ? [`key:${key}`] : [])]
  localStorage.setItem(KNOWN, JSON.stringify([...known().filter((k) => !add.includes(k)), ...add].slice(-40)))
}

// A temporary address changes on every restart, so the key is also filed under the PC itself
export const keyFor = (endpoint: string, deviceId: string): string | undefined => {
  const all = stored()
  return all[trim(endpoint)] ?? (deviceId ? all[`pc:${deviceId}`] : undefined)
}

export function keepKey(deviceId: string, key: string): void {
  if (deviceId) localStorage.setItem(STORE, JSON.stringify({ ...stored(), [`pc:${deviceId}`]: key }))
}

export const toBase64 = (bytes: Uint8Array) => btoa(String.fromCharCode(...bytes))
const fromBase64 = (value: string) =>
  Uint8Array.from(atob(value.replace(/-/g, '+').replace(/_/g, '/')), (c) => c.charCodeAt(0))
export const toLinkSafe = (bytes: Uint8Array) => toBase64(bytes).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '')
export const randomNonce = () => crypto.getRandomValues(new Uint8Array(16))

export interface Channel {
  seal: (message: string) => Promise<ArrayBuffer>
  /** The next message from the PC: a string, or bytes. Throws if it was altered, repeated or out of order. */
  open: (packet: ArrayBuffer) => Promise<string | ArrayBuffer>
  /** Encrypts this connection's file transfers. */
  fileKey: CryptoKey
}

// Each side adds a random number, so every connection has new keys; a counter stops replays
export async function openChannel(key: string, mine: Uint8Array, theirs: string): Promise<Channel> {
  const salt = new Uint8Array([...mine, ...fromBase64(theirs)])
  const secret = await crypto.subtle.importKey('raw', fromBase64(key), 'HKDF', false, ['deriveKey'])
  const derive = (use: string, usage: KeyUsage[]) => crypto.subtle.deriveKey(
    { name: 'HKDF', hash: 'SHA-256', salt, info: text.encode(use) }, secret, { name: 'AES-GCM', length: 256 }, false, usage)
  const [send, receive, fileKey] = await Promise.all([
    derive('dhurta viewer to host', ['encrypt']),
    derive('dhurta host to viewer', ['decrypt']),
    derive('dhurta files', ['encrypt', 'decrypt']),
  ])

  const counter = (n: number) => {
    const iv = new Uint8Array(12)
    new DataView(iv.buffer).setBigUint64(4, BigInt(n))
    return iv
  }
  let sent = 0, received = 0
  return {
    fileKey,
    seal(message) {
      const body = text.encode(message)
      const plain = new Uint8Array(body.length + 1) // first byte 0: text
      plain.set(body, 1)
      return crypto.subtle.encrypt({ name: 'AES-GCM', iv: counter(sent++) }, send, plain)
    },
    async open(packet) {
      const plain = await crypto.subtle.decrypt({ name: 'AES-GCM', iv: counter(received++) }, receive, packet)
      return new Uint8Array(plain, 0, 1)[0] === 0 ? new TextDecoder().decode(plain.slice(1)) : plain.slice(1)
    },
  }
}

// ── File pieces and lists: a random nonce, then the data, tied to its place by a label ──

let files: CryptoKey | null = null
export const setFileKey = (key: CryptoKey | null) => { files = key }
export const fileKey = () => files

export async function sealData(key: CryptoKey, data: BufferSource, label: string): Promise<Uint8Array<ArrayBuffer>> {
  const iv = crypto.getRandomValues(new Uint8Array(12))
  const sealed = await crypto.subtle.encrypt({ name: 'AES-GCM', iv, additionalData: text.encode(label) }, key, data)
  const packet = new Uint8Array(12 + sealed.byteLength)
  packet.set(iv)
  packet.set(new Uint8Array(sealed), 12)
  return packet
}

export const openData = (key: CryptoKey, packet: ArrayBuffer, label: string): Promise<ArrayBuffer> =>
  crypto.subtle.decrypt({ name: 'AES-GCM', iv: packet.slice(0, 12), additionalData: text.encode(label) }, key, packet.slice(12))
