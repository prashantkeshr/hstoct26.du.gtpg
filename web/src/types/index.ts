// ── Domain types ──────────────────────────────────────────────────────────────

export interface AuthTokens {
  accessToken: string
  refreshToken: string
  expiresIn: number
  sessionId: string
}

export interface DeviceInfo {
  id: string
  name: string
  os: string
  osVersion: string
  agentVersion: string
  screenWidth: number
  screenHeight: number
  lastSeenAt: string
  unattendedAccess: boolean
  status: DeviceStatus
}

export type DeviceStatus =
  | 'online'
  | 'offline'
  | 'connecting'
  | 'connected'
  | 'reconnecting'
  | 'auth_failed'

export type ConnectionQuality = 'excellent' | 'good' | 'fair' | 'poor' | 'unknown'

export interface AccessKey {
  id: string
  label: string
  createdAt: string
  expiresAt: string | null
  lastUsedAt: string | null
}

// ── WebSocket message types ───────────────────────────────────────────────────

// Const object usable as enum values at runtime
export const ServerMessageType = {
  AuthOk: 'AuthOk',
  AuthFail: 'AuthFail',
  ScreenInfo: 'ScreenInfo',
  Frame: 'Frame',
  Chat: 'Chat',
  Hello: 'Hello',
  Typing: 'Typing',
  Camera: 'Camera',
  App: 'App',
  Admin: 'Admin',
  Guard: 'Guard',
  GuardPhoto: 'GuardPhoto',
  ClipboardText: 'ClipboardText',
  Pong: 'Pong',
  Error: 'Error',
  Waiting: 'Waiting',
} as const

export type ClientMessageType =
  | 'Auth'
  | 'MouseMove' | 'MouseButton' | 'MouseScroll'
  | 'KeyDown' | 'KeyUp'
  | 'ClipboardGet' | 'ClipboardSet'
  | 'Ping' | 'Disconnect' | 'TextInput' | 'FrameAck' | 'Audio' | 'Lock'

export interface ServerMessage {
  type: string
  // AuthOk
  sessionId?: string
  textInput?: boolean
  drawsCursor?: boolean
  audio?: boolean
  fileKey?: string
  viewOnly?: boolean
  trust?: string
  screenWidth?: number
  screenHeight?: number
  screens?: number
  screen?: number
  chat?: boolean
  modes?: boolean
  camera?: boolean
  // Camera
  on?: boolean
  cameras?: string[]
  current?: number
  paced?: boolean
  find?: string
  app?: boolean
  admin?: boolean
  needed?: boolean
  reboot?: boolean
  // Guard mode
  settings?: import('../components/GuardSection').GuardSettings
  events?: import('../components/GuardSection').GuardEvent[]
  problem?: string
  telegram?: boolean
  name?: string
  unlocked?: boolean
  // AuthFail
  reason?: string
  // Error
  code?: string
  message?: string
  // Frame
  data?: string
  // ClipboardText
  text?: string
  // ScreenInfo
  width?: number
  height?: number
}

// ── API response types ────────────────────────────────────────────────────────

export interface ApiError {
  error: string
}

export interface DeviceInfoPublic {
  hasOwner: boolean
  agentVersion: string | null
}

export interface ApiResult<T = void> {
  ok: boolean
  error?: string
  data?: T
}
