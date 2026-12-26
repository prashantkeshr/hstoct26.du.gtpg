import type { ServerMessage } from '../types'
import { getEndpoint, setEndpoint, getAccessToken, refreshTokens } from './auth'
import { findPc, rememberFinder } from './finder'
import { deviceInfo } from './deviceInfo'
import { canPlayVideo } from './videoPlayer'
import { keepKey, keyFor, openChannel, randomNonce, setFileKey, toBase64, type Channel } from './secure'

type MessageHandler = (msg: ServerMessage) => void
type StateHandler = (state: 'connecting' | 'connected' | 'disconnected' | 'error') => void

export class SignalingClient {
  private ws: WebSocket | null = null
  private onMessage: MessageHandler
  private onStateChange: StateHandler
  private onFrame: (jpeg: ArrayBuffer) => void
  private pingInterval: number | null = null
  private reconnectTimeout: number | null = null
  private reconnectAttempts = 0
  // Long enough for a PC to restart, when it can be found again
  private maxReconnectAttempts = 8
  private lastKey: string | undefined
  private closed = false
  private renewed = false
  private trustKey: string
  private deviceId: string
  // Set while this connection is encrypted; the two chains keep messages in the order they were numbered
  private channel: Channel | null = null
  private sending: Promise<unknown> = Promise.resolve()

  constructor(onMessage: MessageHandler, onStateChange: StateHandler, onFrame: (jpeg: ArrayBuffer) => void, deviceId = '') {
    // Set once the PC owner ticks "Don't ask again for this device"
    this.trustKey = `dh_trust_${deviceId}`
    this.deviceId = deviceId
    this.onFrame = onFrame
    this.onMessage = onMessage
    this.onStateChange = onStateChange
  }

  connect(): void {
    const endpoint = getEndpoint()
    const token = getAccessToken()
    if (!endpoint || !token) {
      this.onStateChange('error')
      return
    }

    // Convert http(s):// to ws(s)://
    const wsUrl = endpoint.replace(/^http/, 'ws') + '/ws'
    this.onStateChange('connecting')

    try {
      this.ws = new WebSocket(wsUrl)
      this.ws.binaryType = 'arraybuffer'
    } catch {
      this.scheduleReconnect()
      return
    }

    const ws = this.ws
    const key = keyFor(endpoint, this.deviceId)
    this.lastKey = key
    const nonce = randomNonce()
    let receiving: Promise<unknown> = Promise.resolve()
    this.channel = null
    this.sending = Promise.resolve()
    setFileKey(null)

    const authenticate = async () => {
      // Send auth as the first message (JWT in message body, not URL)
      const device = await deviceInfo().catch(() => undefined)
      const video = await canPlayVideo()
      this.send({ type: 'Auth', token, device, binary: true, video, trust: localStorage.getItem(this.trustKey) ?? undefined })
    }

    ws.onopen = () => {
      if (key) ws.send(JSON.stringify({ type: 'Hello', nonce: toBase64(nonce) }))
      else authenticate()
    }

    const handle = (data: string | ArrayBuffer) => {
      if (this.ws !== ws) return
      if (data instanceof ArrayBuffer) {
        this.onFrame(data)
        return
      }
      try {
        const msg = JSON.parse(data) as ServerMessage
        if (msg.type === 'AuthOk') {
          if (msg.trust) localStorage.setItem(this.trustKey, msg.trust)
          if (key) {
            keepKey(this.deviceId, key)
            rememberFinder(key, msg.find)
            this.maxReconnectAttempts = msg.find ? 24 : 8
          }
          this.reconnectAttempts = 0
          this.renewed = false
          this.onStateChange('connected')
          this.startPing()
        } else if (msg.type === 'AuthFail') {
          if (!this.renewed && !/encrypt/i.test(msg.reason ?? '')) {
            // The sign-in token lasts 15 minutes; renew it once and try again
            this.renewed = true
            this.renew(msg)
            return
          }
          this.refuse(msg)
          return
        }
        this.onMessage(msg)
      } catch { /* ignore parse errors */ }
    }

    ws.onmessage = (ev) => {
      // With a key, nothing unencrypted is believed except the greeting and a refusal
      if (!key) return handle(ev.data)
      receiving = receiving.then(async () => {
        if (this.ws !== ws) return
        if (typeof ev.data === 'string') {
          const msg = JSON.parse(ev.data) as ServerMessage & { nonce?: string }
          if (msg.type === 'Hello' && msg.nonce && !this.channel) {
            this.channel = await openChannel(key, nonce, msg.nonce)
            setFileKey(this.channel.fileKey)
            await authenticate()
          } else if (msg.type === 'AuthFail') {
            // An older Dhurta Host answers the greeting this way. It is never answered in the clear
            this.refuse(this.channel ? msg : { ...msg, reason: 'Update Dhurta Host on your PC: this link expects an encrypted connection.' })
          }
          return
        }
        if (this.channel) handle(await this.channel.open(ev.data))
      }).catch(() => ws.close())
    }

    this.ws.onclose = () => {
      this.stopPing()
      if (!this.closed) {
        this.onStateChange('disconnected')
        this.scheduleReconnect()
      }
    }

    this.ws.onerror = () => {
      // onclose fires after onerror — reconnect logic handled there
    }
  }

  private refuse(msg: ServerMessage): void {
    this.closed = true
    this.stopPing()
    this.onStateChange('error')
    this.onMessage(msg)
    this.ws?.close()
  }

  private renew(refusal: ServerMessage): void {
    const ws = this.ws!
    ws.onclose = null
    ws.onmessage = null
    ws.close()
    this.stopPing()
    refreshTokens().then((ok) => {
      if (this.closed) return
      if (ok) this.connect()
      else {
        this.onStateChange('error')
        this.onMessage(refusal)
      }
    })
  }

  /** Drops the connection and opens a new one. */
  restart(): void {
    this.ws?.close()
  }

  send(msg: Record<string, unknown>): void {
    const ws = this.ws
    if (ws?.readyState !== WebSocket.OPEN) return
    const data = JSON.stringify(msg)
    const channel = this.channel
    if (!channel) {
      ws.send(data)
      return
    }
    const sealed = channel.seal(data)
    this.sending = this.sending.then(async () => {
      const packet = await sealed
      if (ws.readyState === WebSocket.OPEN) ws.send(packet)
    }).catch(() => ws.close())
  }

  disconnect(): void {
    this.closed = true
    this.clearReconnect()
    this.stopPing()
    if (this.ws) {
      this.send({ type: 'Disconnect' })
      const ws = this.ws
      this.sending.finally(() => ws.close(1000))
      this.ws = null
    }
  }

  private startPing(): void {
    this.pingInterval = window.setInterval(() => {
      this.send({ type: 'Ping' })
    }, 5_000)
  }

  private stopPing(): void {
    if (this.pingInterval !== null) {
      clearInterval(this.pingInterval)
      this.pingInterval = null
    }
  }

  private scheduleReconnect(): void {
    if (this.closed) return
    if (this.reconnectAttempts >= this.maxReconnectAttempts) {
      this.onStateChange('error')
      return
    }

    const delay = Math.min(1000 * 2 ** this.reconnectAttempts, 30_000)
    this.reconnectAttempts++
    this.reconnectTimeout = window.setTimeout(async () => {
      // A few misses may mean the PC restarted and has a new address
      if (this.reconnectAttempts > 2 && this.lastKey) {
        const found = await findPc(this.lastKey)
        if (this.closed) return
        if (found) setEndpoint(found.url)
      }
      this.connect()
    }, delay)
  }

  private clearReconnect(): void {
    if (this.reconnectTimeout !== null) {
      clearTimeout(this.reconnectTimeout)
      this.reconnectTimeout = null
    }
  }
}
