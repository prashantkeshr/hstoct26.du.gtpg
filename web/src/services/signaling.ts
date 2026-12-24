import type { ServerMessage } from '../types'
import { getEndpoint, getAccessToken, refreshTokens } from './auth'
import { deviceInfo } from './deviceInfo'
import { canPlayVideo } from './videoPlayer'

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
  private maxReconnectAttempts = 8
  private closed = false
  private renewed = false
  private trustKey: string

  constructor(onMessage: MessageHandler, onStateChange: StateHandler, onFrame: (jpeg: ArrayBuffer) => void, deviceId = '') {
    // Set once the PC owner ticks "Don't ask again for this device"
    this.trustKey = `dh_trust_${deviceId}`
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

    this.ws.onopen = async () => {
      // Send auth as the first message (JWT in message body, not URL)
      const device = await deviceInfo().catch(() => undefined)
      const video = await canPlayVideo()
      this.send({ type: 'Auth', token, device, binary: true, video, trust: localStorage.getItem(this.trustKey) ?? undefined })
    }

    this.ws.onmessage = (ev) => {
      if (ev.data instanceof ArrayBuffer) {
        this.onFrame(ev.data)
        return
      }
      try {
        const msg = JSON.parse(ev.data as string) as ServerMessage
        if (msg.type === 'AuthOk') {
          if (msg.trust) localStorage.setItem(this.trustKey, msg.trust)
          this.reconnectAttempts = 0
          this.renewed = false
          this.onStateChange('connected')
          this.startPing()
        } else if (msg.type === 'AuthFail') {
          if (!this.renewed) {
            // The sign-in token lasts 15 minutes; renew it once and try again
            this.renewed = true
            this.renew(msg)
            return
          }
          this.closed = true
          this.onStateChange('error')
          this.onMessage(msg)
          this.ws?.close()
          return
        }
        this.onMessage(msg)
      } catch { /* ignore parse errors */ }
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
    if (this.ws?.readyState === WebSocket.OPEN) {
      this.ws.send(JSON.stringify(msg))
    }
  }

  disconnect(): void {
    this.closed = true
    this.clearReconnect()
    this.stopPing()
    if (this.ws) {
      this.send({ type: 'Disconnect' })
      this.ws.close(1000)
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
    this.reconnectTimeout = window.setTimeout(() => this.connect(), delay)
  }

  private clearReconnect(): void {
    if (this.reconnectTimeout !== null) {
      clearTimeout(this.reconnectTimeout)
      this.reconnectTimeout = null
    }
  }
}
