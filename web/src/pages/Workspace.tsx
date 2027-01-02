import { useEffect, useRef, useState, useCallback, useMemo } from 'react'
import { useNavigate, useParams } from 'react-router-dom'
import { SignalingClient } from '../services/signaling'
import { getEndpoint, getAccessToken } from '../services/auth'
import { useConnectionStore } from '../stores'
import KeyboardBar from '../components/KeyboardBar'
import Tips from '../components/Tips'
import Troubleshooting from '../components/Troubleshooting'
import FilesPanel from '../components/FilesPanel'
import { createAudioPlayer, isAudioPacket, isMicPacket } from '../services/audioPlayer'
import CameraPanel, { type CameraState } from '../components/CameraPanel'
import AppPanel from '../components/AppPanel'
import AdminPanel from '../components/AdminPanel'
import GuardSection, { GUARD_EMPTY, type GuardState } from '../components/GuardSection'
import { placeFiles, uploadItems } from '../services/files'
import { holdUpdate } from '../services/update'
import { fromDrop, fromFiles, type Item } from '../services/folders'
import ChatPanel, { type ChatLine } from '../components/ChatPanel'
import MovableBar from '../components/MovableBar'
import { saveScreenshot, startRecording, type Recording } from '../services/recorder'
import { createVideoPlayer, isVideoPacket } from '../services/videoPlayer'
import { createRemotePointer, type View } from '../services/remotePointer'
import type { ServerMessage } from '../types'
import { ServerMessageType } from '../types'

type ConnectionState = 'connecting' | 'auth' | 'waiting' | 'streaming' | 'reconnecting' | 'error' | 'closed'
// Stays under the agent's 64 KB WebSocket message limit
const MAX_CLIPBOARD_MESSAGE_BYTES = 60_000
// Picture modes, chosen on this device
const MODES = [
  { id: 'auto', label: 'PC setting', about: 'the quality chosen on the PC' },
  { id: 'sharp', label: 'Sharp', about: 'best for reading text' },
  { id: 'smooth', label: 'Smooth', about: 'best for movement' },
  { id: 'saver', label: 'Data saver', about: 'uses the least data' },
]
// A small ring for the local pointer when the PC draws the real one into the picture
const DOT_CURSOR = `url("data:image/svg+xml,%3Csvg xmlns='http://www.w3.org/2000/svg' width='10' height='10'%3E%3Ccircle cx='5' cy='5' r='3' fill='%23ec4899' stroke='white'/%3E%3C/svg%3E") 5 5, default`

export default function Workspace() {
  const { deviceId } = useParams<{ deviceId: string }>()
  const navigate = useNavigate()

  const canvasRef = useRef<HTMLCanvasElement>(null)
  const signalingRef = useRef<SignalingClient | null>(null)
  const cameraCanvasRef = useRef<HTMLCanvasElement>(null)
  const micRef = useRef<ReturnType<typeof createAudioPlayer> | null>(null)
  const containerRef = useRef<HTMLDivElement>(null)
  const stateRef = useRef<ConnectionState>('connecting')
  const pasteKeyRef = useRef(false)
  const [state, setState] = useState<ConnectionState>('connecting')
  const screenRef = useRef({ width: 1920, height: 1080 })
  const viewRef = useRef<View>({ scale: 1, x: 0, y: 0 })
  const heldKeysRef = useRef(new Map<string, string>())
  const framesRef = useRef(0)
  const pingSentRef = useRef(0)
  const audioRef = useRef<ReturnType<typeof createAudioPlayer> | null>(null)
  const fileKeyRef = useRef('')
  const sendFilesRef = useRef<(items: Item[], mode: 'drop' | 'paste', at?: { x: number; y: number }) => void>(() => {})

  const [sound, setSound] = useState(false)
  const [modes, setModes] = useState(false)
  const [mode, setMode] = useState(() => MODES.find((m) => m.id === localStorage.getItem('dh_mode')) ?? MODES[0])
  const [screens, setScreens] = useState({ count: 1, shown: -1 })
  const [chat, setChat] = useState({ available: false, open: false, unread: 0 })
  const [typing, setTyping] = useState(false)
  const typingTimer = useRef(0)
  const [chatLines, setChatLines] = useState<ChatLine[]>([])
  const [recording, setRecording] = useState<{ paused: boolean; seconds: number } | null>(null)
  const [recordMenu, setRecordMenu] = useState(false)
  const recordingRef = useRef<Recording | null>(null)
  // Sound is being received only for the recording
  const soundForRecordingRef = useRef(false)
  const [viewOnly, setViewOnly] = useState(false)
  const [filesOpen, setFilesOpen] = useState(false)
  const [remote, setRemote] = useState({ audio: false, fileKey: '' })
  const [cameraAllowed, setCameraAllowed] = useState(false)
  const [cameraOpen, setCameraOpen] = useState(false)
  const [appRemote, setAppRemote] = useState({ allowed: false, open: false, unlocked: false, problem: '', reboot: false })
  const [admin, setAdmin] = useState({ allowed: false, open: false, unlocked: false, problem: '' })
  const [guard, setGuard] = useState<GuardState>(GUARD_EMPTY)
  const [camera, setCamera] = useState<CameraState>({ on: false, cameras: [], current: 0, problem: '' })
  const [listening, setListening] = useState(true)
  const [cameraMode, setCameraMode] = useState(() => localStorage.getItem('dh_camera_mode') ?? 'balanced')
  // The PC says whether it waits for each picture to arrive before sending more
  const cameraPacedRef = useRef(false)
  const cameraSeenRef = useRef(0)
  const [cameraStalled, setCameraStalled] = useState(false)

  const [view, setViewState] = useState<View>(viewRef.current)
  const [keyboard, setKeyboard] = useState(false)
  const [tips, setTips] = useState(false)
  const [toolbar, setToolbar] = useState(true)
  const [fullscreen, setFullscreen] = useState(false)
  const [features, setFeatures] = useState({ textInput: false, drawsCursor: false })
  const [stats, setStats] = useState({ fps: 0, ping: 0 })

  const send = useCallback((msg: Record<string, unknown>) => {
    if (stateRef.current !== 'streaming') return
    if (msg.type === 'Ping') pingSentRef.current = performance.now()
    signalingRef.current?.send(msg)
  }, [])

  const setView = useCallback((next: View) => {
    viewRef.current = next
    setViewState(next)
  }, [])

  const pointer = useMemo(() => createRemotePointer({
    send, setView, screen: () => screenRef.current, view: () => viewRef.current,
  }), [send, setView])

  // Decode off the main thread and size the canvas to the picture that arrived
  const drawFrame = useCallback(async (data: ArrayBuffer | Blob) => {
    try {
      const bitmap = await createImageBitmap(data instanceof Blob ? data : new Blob([data], { type: 'image/jpeg' }))
      const canvas = canvasRef.current
      if (canvas) {
        if (canvas.width !== bitmap.width || canvas.height !== bitmap.height) {
          canvas.width = bitmap.width
          canvas.height = bitmap.height
        }
        canvas.getContext('2d')?.drawImage(bitmap, 0, 0)
        framesRef.current++
      }
      bitmap.close()
    } catch { /* a damaged frame is skipped */ }
  }, [])

  const videoRef = useRef<ReturnType<typeof createVideoPlayer> | null>(null)
  const showVideo = useCallback((frame: VideoFrame) => {
    const canvas = canvasRef.current
    if (canvas) {
      if (canvas.width !== frame.displayWidth || canvas.height !== frame.displayHeight) {
        canvas.width = frame.displayWidth
        canvas.height = frame.displayHeight
      }
      canvas.getContext('2d')?.drawImage(frame, 0, 0)
      framesRef.current++
    }
    frame.close()
    signalingRef.current?.send({ type: 'FrameAck' })
  }, [])

  // The PC sends the next frame only after this one is acknowledged, so delay cannot build up
  const handleBinaryFrame = useCallback((jpeg: ArrayBuffer) => {
    if (isAudioPacket(jpeg)) {
      audioRef.current?.play(jpeg)
      return
    }
    if (isMicPacket(jpeg)) {
      micRef.current?.play(jpeg)
      return
    }
    if (new DataView(jpeg).getUint32(0, true) === 0x314d4143) { // "CAM1": the camera's picture
      cameraSeenRef.current = performance.now()
      createImageBitmap(new Blob([jpeg.slice(4)], { type: 'image/jpeg' })).then((picture) => {
        const canvas = cameraCanvasRef.current
        if (canvas) {
          if (canvas.width !== picture.width || canvas.height !== picture.height) {
            canvas.width = picture.width
            canvas.height = picture.height
          }
          canvas.getContext('2d')?.drawImage(picture, 0, 0)
        }
        picture.close()
      }).catch(() => {}).finally(() => {
        if (cameraPacedRef.current) signalingRef.current?.send({ type: 'CameraAck' })
      })
      return
    }
    if (isVideoPacket(jpeg)) {
      // A browser that cannot play it reconnects and asks for pictures instead
      videoRef.current ??= createVideoPlayer(showVideo, () => signalingRef.current?.restart())
      videoRef.current.play(jpeg)
      return
    }
    drawFrame(jpeg).finally(() => signalingRef.current?.send({ type: 'FrameAck' }))
  }, [drawFrame, showVideo])

  // A camera that freezes would otherwise look like a still room
  useEffect(() => {
    setCameraStalled(false)
    if (!camera.on) return
    cameraSeenRef.current = performance.now()
    const timer = window.setInterval(() => setCameraStalled(performance.now() - cameraSeenRef.current > 6000), 1000)
    return () => window.clearInterval(timer)
  }, [camera.on, camera.current])

  useEffect(() => {
    if (state !== 'streaming') return
    let ticks = 0
    const timer = window.setInterval(() => {
      const fps = framesRef.current
      framesRef.current = 0
      setStats((s) => ({ ...s, fps }))
      if (ticks++ % 3 === 0) send({ type: 'Ping' })
    }, 1000)
    return () => window.clearInterval(timer)
  }, [state, send])

  // Keys held when the window loses focus would stay pressed on the PC
  useEffect(() => {
    const release = () => {
      heldKeysRef.current.forEach((key, code) => send({ type: 'KeyUp', key, code }))
      heldKeysRef.current.clear()
    }
    const onFullscreen = () => setFullscreen(document.fullscreenElement !== null)
    window.addEventListener('blur', release)
    document.addEventListener('fullscreenchange', onFullscreen)
    return () => {
      window.removeEventListener('blur', release)
      document.removeEventListener('fullscreenchange', onFullscreen)
      if (document.fullscreenElement) document.exitFullscreen().catch(() => {})
    }
  }, [send])

  const setStateAndRef = useCallback((s: ConnectionState | ((prev: ConnectionState) => ConnectionState)) => {
    setState((prev) => {
      const next = typeof s === 'function' ? s(prev) : s
      stateRef.current = next
      return next
    })
  }, [])
  const [errorMsg, setErrorMsg] = useState('')
  const [showOverlay, setShowOverlay] = useState(true)
  const [clipboardToast, setClipboardToast] = useState<string | null>(null)
  const toastTimerRef = useRef<ReturnType<typeof setTimeout> | null>(null)

  const setStatus = useConnectionStore((s) => s.setStatus)
  const setScreenDimensions = useConnectionStore((s) => s.setScreenDimensions)

  const showToast = useCallback((msg: string) => {
    setClipboardToast(msg)
    if (toastTimerRef.current) clearTimeout(toastTimerRef.current)
    toastTimerRef.current = setTimeout(() => setClipboardToast(null), 2000)
  }, [])

  const handleStateChange = useCallback(
    (wsState: 'connecting' | 'connected' | 'disconnected' | 'error') => {
      if (wsState === 'connecting') {
        videoRef.current?.close()
        videoRef.current = null
        setStateAndRef((prev) => prev === 'reconnecting' ? 'reconnecting' : 'connecting')
        setStatus('connecting')
        setShowOverlay(true)
      } else if (wsState === 'connected') {
        setStateAndRef('auth')
      } else if (wsState === 'disconnected') {
        // Auto-reconnect is in flight — show reconnecting rather than "Session ended"
        setStateAndRef('reconnecting')
        setStatus('connecting')
        setShowOverlay(true)
      } else if (wsState === 'error') {
        setStateAndRef('error')
        setStatus('error')
        setErrorMsg('Could not reconnect. Check the host agent and your network.')
      }
    },
    [setStatus, setStateAndRef]
  )

  const handleMessage = useCallback((msg: ServerMessage) => {
    switch (msg.type) {
      case ServerMessageType.AuthOk:
        setFeatures({ textInput: !!msg.textInput, drawsCursor: !!msg.drawsCursor })
        setRemote({ audio: !!msg.audio, fileKey: msg.fileKey ?? '' })
        fileKeyRef.current = msg.fileKey ?? ''
        // A new connection needs the camera password again
        setCameraAllowed(!!msg.camera)
        setAppRemote({ allowed: !!msg.app, open: false, unlocked: false, problem: '', reboot: false })
        setAdmin({ allowed: !!msg.admin, open: false, unlocked: false, problem: '' })
        setGuard(GUARD_EMPTY)
        setCamera({ on: false, cameras: [], current: 0, problem: '' })
        micRef.current?.close()
        micRef.current = null
        // Keep listening after a reconnect
        if (audioRef.current) signalingRef.current?.send({ type: 'Audio', down: true })
        setViewOnly(!!msg.viewOnly)
        setChat((c) => ({ ...c, available: !!msg.chat }))
        setModes(!!msg.modes)
        // The chosen mode survives reconnecting
        if (msg.modes && localStorage.getItem('dh_mode')) signalingRef.current?.send({ type: 'Mode', text: localStorage.getItem('dh_mode') })
        setStateAndRef('auth')
        break

      case ServerMessageType.Waiting:
        setStateAndRef('waiting')
        break

      case ServerMessageType.ScreenInfo: {
        const width = msg.screenWidth ?? msg.width ?? 1920
        const height = msg.screenHeight ?? msg.height ?? 1080
        screenRef.current = { width, height }
        setScreens({ count: msg.screens ?? 1, shown: msg.screen ?? -1 })
        viewRef.current = { scale: 1, x: 0, y: 0 }
        setViewState(viewRef.current)
        setScreenDimensions(width, height)
        if (canvasRef.current) {
          canvasRef.current.width = width
          canvasRef.current.height = height
        }
        setStateAndRef('streaming')
        setShowOverlay(false)
        break
      }

      // Older Dhurta Host versions send the picture as text
      case ServerMessageType.Frame:
        if (msg.data) {
          const bytes = Uint8Array.from(atob(msg.data), (c) => c.charCodeAt(0))
          drawFrame(new Blob([bytes], { type: 'image/jpeg' }))
        }
        break

      case ServerMessageType.Pong:
        if (pingSentRef.current) {
          const ping = Math.round(performance.now() - pingSentRef.current)
          pingSentRef.current = 0
          setStats((s) => ({ ...s, ping }))
        }
        break

      case ServerMessageType.ClipboardText:
        if (msg.text) {
          navigator.clipboard.writeText(msg.text).catch(() => {})
          showToast('Copied from host')
        }
        break

      case ServerMessageType.Chat: {
        const text = msg.text
        if (!text) break
        setTyping(false)
        setChatLines((lines) => [...lines.slice(-199), { mine: false, text, at: Date.now() }])
        setChat((c) => ({ ...c, unread: c.open ? 0 : c.unread + 1 }))
        break
      }

      case ServerMessageType.Typing:
        setTyping(true)
        window.clearTimeout(typingTimer.current)
        typingTimer.current = window.setTimeout(() => setTyping(false), 3000)
        break

      case ServerMessageType.AuthFail:
        setStateAndRef('error')
        setErrorMsg(msg.reason ?? 'Authentication failed. Please sign in again.')
        break

      case ServerMessageType.App:
        setAppRemote((a) => ({ ...a, unlocked: !!msg.unlocked, reboot: !!msg.reboot, problem: '' }))
        break

      case ServerMessageType.Admin:
        // "needed": something just typed or clicked was held back, so ask for the password
        setAdmin((a) => ({ allowed: true, open: a.open || !!msg.needed, unlocked: !!msg.unlocked, problem: '' }))
        break

      case ServerMessageType.Guard:
        setGuard((g) => ({ ...g, settings: msg.settings ?? null, events: msg.events ?? [], problem: msg.problem ?? '', telegram: !!msg.telegram }))
        break

      case ServerMessageType.GuardPhoto:
        setGuard((g) => ({ ...g, photo: msg.name && msg.data ? { name: msg.name, data: msg.data } : null }))
        break

      case ServerMessageType.Camera:
        cameraPacedRef.current = !!msg.paced
        setCamera({ on: !!msg.on, cameras: msg.cameras ?? [], current: msg.current ?? 0, problem: '', paced: !!msg.paced })
        if (!msg.on) {
          micRef.current?.close()
          micRef.current = null
        }
        break

      case ServerMessageType.Error:
        if (msg.code === 'APP') {
          setAppRemote((a) => ({ ...a, problem: msg.message ?? 'Dhurta Host could not be unlocked.' }))
          break
        }
        if (msg.code === 'GUARD') {
          setGuard((g) => ({ ...g, problem: msg.message ?? 'Guard mode could not be read.' }))
          break
        }
        if (msg.code === 'ADMIN') {
          setAdmin((a) => ({ ...a, problem: msg.message ?? 'Admin control could not be unlocked.' }))
          break
        }
        if (msg.code === 'CAMERA') {
          setCamera((c) => ({ ...c, problem: msg.message ?? 'The camera could not be started.' }))
          break
        }
        if (msg.code === 'AUDIO_OFF') {
          audioRef.current?.close()
          audioRef.current = null
          soundForRecordingRef.current = false
          setSound(false)
          showToast(msg.message ?? 'Sound is off on the PC.')
          break
        }
        if (msg.code === 'LOCK') {
          showToast(msg.message ?? 'The PC is locked.')
          break
        }
        if (msg.code === 'SAVER') {
          // The PC sends no sound while it saves, so stop asking for it
          if (audioRef.current && !soundForRecordingRef.current && msg.message?.includes('sound is off')) {
            signalingRef.current?.send({ type: 'Audio', down: false })
            audioRef.current.close()
            audioRef.current = null
            setSound(false)
          }
          showToast(msg.message ?? 'The PC changed its picture quality.')
          break
        }
        if (msg.code === 'FILES_COPIED') {
          setFilesOpen(true)
          showToast(msg.message ?? 'Files ready to download.')
          break
        }
        setErrorMsg(msg.message ?? 'An error occurred.')
        break
    }
  }, [setScreenDimensions, showToast, setStateAndRef, drawFrame])

  useEffect(() => {
    const ep = getEndpoint()
    const token = getAccessToken()
    if (!ep || !token) {
      navigate('/auth')
      return
    }

    setStatus('connecting')

    const sc = new SignalingClient(handleMessage, handleStateChange, handleBinaryFrame, deviceId)
    signalingRef.current = sc
    sc.connect()

    const onPaste = (e: ClipboardEvent) => {
      const fromKeyboard = pasteKeyRef.current
      pasteKeyRef.current = false
      // Pasting into a box on this page (chat, a password) stays on this device
      if (e.target instanceof HTMLInputElement || e.target instanceof HTMLTextAreaElement) return
      // Only forward paste when actively streaming (use ref to avoid effect re-runs)
      if (stateRef.current !== 'streaming' || !signalingRef.current) return
      e.preventDefault()

      const text = e.clipboardData?.getData('text/plain')
      // A copied file or screenshot is sent over and pasted on the PC
      const files = Array.from(e.clipboardData?.files ?? [])
      if (!text && files.length) {
        sendFilesRef.current(fromFiles(files), 'paste')
        return
      }
      if (text) {
        const message = { type: 'ClipboardSet', text }
        if (new TextEncoder().encode(JSON.stringify(message)).length > MAX_CLIPBOARD_MESSAGE_BYTES) {
          showToast('Too large to paste (limit about 60 KB)')
          return
        }
        signalingRef.current.send(message)
        showToast('Pasted to host')
      }
      // Ctrl is already held on the host; V goes after the clipboard is set
      if (fromKeyboard) {
        signalingRef.current.send({ type: 'KeyDown', key: 'v', code: 'KeyV' })
        signalingRef.current.send({ type: 'KeyUp', key: 'v', code: 'KeyV' })
      }
    }
    window.addEventListener('paste', onPaste)

    return () => {
      window.removeEventListener('paste', onPaste)
      sc.disconnect()
      recordingRef.current?.stop()
      recordingRef.current = null
      window.clearTimeout(typingTimer.current)
      audioRef.current?.close()
      audioRef.current = null
      videoRef.current?.close()
      videoRef.current = null
      signalingRef.current = null
      if (toastTimerRef.current) clearTimeout(toastTimerRef.current)
      micRef.current?.close()
      micRef.current = null
    }
  }, [navigate, deviceId, handleMessage, handleStateChange, handleBinaryFrame, setStatus, showToast])

  const sendKey = useCallback((e: React.KeyboardEvent, down: boolean) => {
    if (stateRef.current !== 'streaming') return
    // Leave Ctrl/Cmd+V to the browser so it fires the paste event
    if (down && (e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'v') {
      pasteKeyRef.current = true
      return
    }
    e.preventDefault()
    if (down) heldKeysRef.current.set(e.code, e.key)
    else heldKeysRef.current.delete(e.code)
    send({ type: down ? 'KeyDown' : 'KeyUp', key: e.key, code: e.code })
  }, [send])

  const toggleFullscreen = async () => {
    const keys = (navigator as Navigator & { keyboard?: { lock?: () => Promise<void>; unlock?: () => void } }).keyboard
    if (document.fullscreenElement) {
      keys?.unlock?.()
      await document.exitFullscreen()
      return
    }
    if (!containerRef.current?.requestFullscreen) {
      showToast('This browser has no full screen. Add the page to your Home Screen instead.')
      return
    }
    await containerRef.current.requestFullscreen()
    // Lets Alt+Tab and the Windows key reach the PC where the browser supports it
    keys?.lock?.().catch(() => {})
    const orientation = screen.orientation as ScreenOrientation & { lock?: (o: string) => Promise<void> }
    orientation.lock?.('landscape').catch(() => {})
  }

  const toggleSound = () => {
    if (!remote.audio) {
      showToast('Update Dhurta Host on your PC to hear its sound.')
      return
    }
    // A recording with sound keeps receiving; the button then only mutes the speaker
    if (recordingRef.current && audioRef.current) {
      const on = !sound
      audioRef.current.setAudible(on)
      soundForRecordingRef.current = !on
      setSound(on)
      return
    }
    if (audioRef.current) {
      audioRef.current.close()
      audioRef.current = null
    } else {
      audioRef.current = createAudioPlayer()
    }
    setSound(audioRef.current !== null)
    send({ type: 'Audio', down: audioRef.current !== null })
  }

  const openFiles = () => {
    if (remote.fileKey) setFilesOpen(true)
    else showToast('Update Dhurta Host on your PC to transfer files.')
  }

  const nextMode = () => {
    const next = MODES[(MODES.indexOf(mode) + 1) % MODES.length]
    setMode(next)
    localStorage.setItem('dh_mode', next.id)
    send({ type: 'Mode', text: next.id })
    showToast(`${next.label}: ${next.about}`)
  }

  // All monitors, then each one in turn
  const nextScreen = () => send({ type: 'SelectScreen', x: screens.shown + 1 >= screens.count ? -1 : screens.shown + 1 })

  const endSoundForRecording = () => {
    audioRef.current?.release()
    if (!soundForRecordingRef.current) return
    soundForRecordingRef.current = false
    audioRef.current?.close()
    audioRef.current = null
    send({ type: 'Audio', down: false })
  }

  const record = async (kind: 'picture' | 'sound' | 'voice') => {
    setRecordMenu(false)
    if (recordingRef.current || !canvasRef.current) return
    let tracks: MediaStreamTrack[] = []
    if (kind !== 'picture') {
      // Created before anything is awaited, while the browser still counts this as a tap
      if (!audioRef.current) {
        audioRef.current = createAudioPlayer()
        audioRef.current.setAudible(false)
        soundForRecordingRef.current = true
        send({ type: 'Audio', down: true })
      }
      let microphone: MediaStream | undefined
      if (kind === 'voice') {
        try {
          microphone = await navigator.mediaDevices.getUserMedia({ audio: true })
        } catch {
          endSoundForRecording()
          showToast('The browser did not allow the microphone.')
          return
        }
      }
      tracks = audioRef.current?.record(microphone) ?? []
    }
    const started = canvasRef.current ? startRecording(canvasRef.current, tracks) : null
    if (!started) {
      endSoundForRecording()
      showToast('This browser cannot record.')
      return
    }
    recordingRef.current = started
    setRecording({ paused: false, seconds: 0 })
    send({ type: 'Recording' }) // the PC is told it is being recorded
  }

  const pauseRecording = () => {
    if (!recording) return
    if (recording.paused) recordingRef.current?.resume()
    else recordingRef.current?.pause()
    setRecording({ ...recording, paused: !recording.paused })
  }

  const stopRecording = () => {
    recordingRef.current?.stop()
    recordingRef.current = null
    setRecording(null)
    endSoundForRecording()
    showToast('Recording saved on this device')
  }

  // Updating reloads the page, which would lose a recording that has not been saved
  const unsaved = recording !== null
  useEffect(() => (unsaved ? holdUpdate() : undefined), [unsaved])

  const running = recording !== null && !recording.paused
  useEffect(() => {
    if (!running) return
    const timer = window.setInterval(() => setRecording((r) => r && { ...r, seconds: r.seconds + 1 }), 1000)
    return () => window.clearInterval(timer)
  }, [running])

  const sendChat = (text: string) => {
    send({ type: 'Chat', text })
    setChatLines((lines) => [...lines.slice(-199), { mine: true, text, at: Date.now() }])
  }

  const sendFiles = async (items: Item[], mode: 'drop' | 'paste', at?: { x: number; y: number }) => {
    if (!fileKeyRef.current) {
      showToast(viewOnly ? 'View only: the PC did not give you control.' : 'Update Dhurta Host on your PC to send files.')
      return
    }
    try {
      if (!items.length) return
      const names = await uploadItems(() => fileKeyRef.current, items, showToast)
      showToast(await placeFiles(fileKeyRef.current, names, mode, at))
    } catch (e) {
      showToast(e instanceof Error && e.name !== 'TypeError' && e.name !== 'NotReadableError'
        ? e.message : 'Could not send it. Check the connection and try again.')
    }
  }
  sendFilesRef.current = sendFiles

  // Text goes through the PC's clipboard, then Ctrl+V
  const pasteText = (text: string) => {
    const message = { type: 'ClipboardSet', text }
    if (new TextEncoder().encode(JSON.stringify(message)).length > MAX_CLIPBOARD_MESSAGE_BYTES) {
      showToast('Too large to paste (limit about 60 KB)')
      return
    }
    send(message)
    for (const [type, key, code] of [['KeyDown', 'Control', 'ControlLeft'], ['KeyDown', 'v', 'KeyV'], ['KeyUp', 'v', 'KeyV'], ['KeyUp', 'Control', 'ControlLeft']]) {
      send({ type, key, code })
    }
    showToast('Pasted to host')
  }

  // Phones have no Ctrl+V, so this reads the clipboard of this device on request
  const pasteFromDevice = async () => {
    try {
      for (const item of await navigator.clipboard.read()) {
        if (item.types.includes('text/plain')) {
          pasteText(await (await item.getType('text/plain')).text())
          return
        }
        const image = item.types.find((t) => t.startsWith('image/'))
        if (image) {
          const blob = await item.getType(image)
          sendFiles(fromFiles([new File([blob], `pasted.${image.split('/')[1]}`, { type: image })]), 'paste')
          return
        }
      }
      showToast('Nothing to paste')
    } catch {
      showToast('The browser did not allow reading the clipboard.')
    }
  }

  const drop = (e: React.DragEvent) => {
    e.preventDefault()
    if (state !== 'streaming' || viewOnly || !canvasRef.current) return
    const at = pointer.locate(canvasRef.current, { x: e.clientX, y: e.clientY })
    if (e.dataTransfer.files.length) {
      fromDrop(e.dataTransfer).then((items) => sendFiles(items, 'drop', at))
        .catch((err) => showToast(err instanceof Error ? err.message : 'Could not read that folder.'))
      return
    }
    const text = e.dataTransfer.getData('text/plain')
    if (!text) return
    send({ type: 'MouseMove', ...at })
    send({ type: 'MouseButton', button: 'left', down: true })
    send({ type: 'MouseButton', button: 'left', down: false })
    pasteText(text)
  }

  // Made from a tap, or the browser keeps the microphone silent
  const startCamera = (password: string) => {
    micRef.current?.close()
    micRef.current = createAudioPlayer()
    setListening(true)
    setCamera((c) => ({ ...c, problem: '' }))
    send({ type: 'Camera', down: true, text: password, x: 0, quality: cameraMode, paced: true })
  }

  const changeCameraMode = (next: string) => {
    setCameraMode(next)
    localStorage.setItem('dh_camera_mode', next)
    send({ type: 'Camera', down: true, x: camera.current, quality: next, paced: true })
  }

  const stopCamera = () => {
    send({ type: 'Camera', down: false })
    micRef.current?.close()
    micRef.current = null
  }

  const disconnect = () => {
    signalingRef.current?.disconnect()
    setStateAndRef('closed')
    navigate('/dashboard')
  }

  const toolButton = 'shrink-0 h-8 px-2.5 rounded-md text-xs text-zinc-200 hover:bg-surface-3'

  return (
    <div ref={containerRef} className="relative w-full h-[100dvh] bg-black flex flex-col overflow-hidden" tabIndex={-1}
      onDragOver={(e) => e.preventDefault()} onDrop={drop}>
      {/* Picture */}
      <div className="relative flex-1 min-h-0 overflow-hidden">
        <div className="w-full h-full" style={{ transform: `translate(${view.x}px, ${view.y}px) scale(${view.scale})` }}>
          <canvas
            ref={canvasRef}
            className={`w-full h-full object-contain touch-none select-none outline-none ${state !== 'streaming' ? 'opacity-0' : 'opacity-100'}`}
            style={{ cursor: features.drawsCursor ? DOT_CURSOR : 'default', WebkitTouchCallout: 'none' }}
            onPointerDown={pointer.down}
            onPointerMove={pointer.move}
            onPointerUp={pointer.up}
            onPointerCancel={pointer.cancel}
            onWheel={pointer.wheel}
            onContextMenu={(e) => e.preventDefault()}
            onKeyDown={(e) => sendKey(e, true)}
            onKeyUp={(e) => sendKey(e, false)}
            tabIndex={0}
          />
        </div>
      </div>

      {keyboard && state === 'streaming' && <KeyboardBar send={send} canType={features.textInput} />}
      {tips && <Tips onClose={() => setTips(false)} />}
      {filesOpen && state === 'streaming' && <FilesPanel fileKey={remote.fileKey} currentKey={() => fileKeyRef.current}
        onClose={() => setFilesOpen(false)}
        onPasteFiles={(files) => { setFilesOpen(false); sendFiles(fromFiles(files), 'paste') }} />}
      {chat.open && state === 'streaming' && <ChatPanel lines={chatLines} typing={typing} onSend={sendChat}
        onTyping={() => send({ type: 'Typing' })} onClear={() => setChatLines([])}
        onClose={() => setChat((c) => ({ ...c, open: false }))} />}
      {cameraOpen && state === 'streaming' && <CameraPanel state={cameraStalled ? { ...camera, problem: 'No new camera picture for a while. Turn the camera off and on again.' } : camera} canvas={cameraCanvasRef} listening={listening}
        onStart={startCamera}
        onSwitch={() => send({ type: 'Camera', down: true, x: (camera.current + 1) % camera.cameras.length, quality: cameraMode, paced: true })}
        mode={cameraMode} onMode={changeCameraMode}
        onListen={() => { micRef.current?.setAudible(!listening); setListening(!listening) }}
        onStop={stopCamera}
        onClose={() => { if (camera.on) stopCamera(); setCameraOpen(false) }}
        guard={<GuardSection state={guard} cameras={camera.cameras}
          onRefresh={() => send({ type: 'Guard', button: 'get' })}
          onSave={(settings) => send({ type: 'Guard', button: 'set', text: JSON.stringify(settings) })}
          onPhoto={(name) => send({ type: 'Guard', button: 'photo', text: name })}
          onHidePhoto={() => setGuard((g) => ({ ...g, photo: null }))} />} />}
      {admin.open && state === 'streaming' && <AdminPanel unlocked={admin.unlocked} problem={admin.problem}
        onUnlock={(password) => { setAdmin((a) => ({ ...a, problem: '' })); send({ type: 'Admin', text: password }) }}
        onLock={() => send({ type: 'Admin', button: 'lock' })}
        onClose={() => setAdmin((a) => ({ ...a, open: false }))} />}
      {appRemote.open && state === 'streaming' && <AppPanel unlocked={appRemote.unlocked} problem={appRemote.problem}
        onUnlock={(password) => { setAppRemote((a) => ({ ...a, problem: '' })); send({ type: 'App', text: password }) }}
        onLock={() => send({ type: 'App', button: 'lock' })}
        onRestart={() => { send({ type: 'App', button: 'restart' }); showToast('Restarting Dhurta Host on the PC') }}
        canReboot={appRemote.reboot}
        onReboot={() => { send({ type: 'App', button: 'reboot' }); showToast('The PC restarts in 20 seconds') }}
        onClose={() => setAppRemote((a) => ({ ...a, open: false }))} />}
      {recordMenu && state === 'streaming' && (
        <div className="absolute top-24 left-1/2 -translate-x-1/2 z-30 card !p-2 w-64 space-y-1" role="menu" aria-label="Record">
          <button type="button" role="menuitem" className="btn-secondary w-full text-xs" onClick={() => record('picture')}>Picture only</button>
          {remote.audio && <button type="button" role="menuitem" className="btn-secondary w-full text-xs" onClick={() => record('sound')}>Picture and PC sound</button>}
          {remote.audio && <button type="button" role="menuitem" className="btn-secondary w-full text-xs" onClick={() => record('voice')}>Picture, PC sound and my voice</button>}
          <button type="button" role="menuitem" className="w-full text-xs text-zinc-400 py-1" onClick={() => setRecordMenu(false)}>Cancel</button>
        </div>
      )}

      {/* Overlay */}
      {showOverlay && (
        <div className="absolute inset-0 flex flex-col items-center justify-center bg-black/80 backdrop-blur-sm">
          {(state === 'connecting' || state === 'auth') && (
            <StatusOverlay
              title={state === 'connecting' ? 'Connecting…' : 'Authenticating…'}
              subtitle={state === 'connecting'
                ? 'Establishing secure WebSocket connection'
                : 'Verifying session token'}
            />
          )}
          {state === 'waiting' && (
            <StatusOverlay title="Waiting for approval…" subtitle="Click Accept on the PC. The request ends after one minute." />
          )}
          {state === 'reconnecting' && (
            <StatusOverlay
              title="Reconnecting…"
              subtitle="Network interrupted — restoring connection automatically"
            />
          )}
          {state === 'error' && (
            <div className="text-center">
              <div className="text-red-400 text-5xl mb-4">✕</div>
              <h2 className="text-white text-lg font-semibold mb-2">Connection failed</h2>
              <p className="text-zinc-400 text-sm mb-6 max-w-xs">{errorMsg}</p>
              <div className="flex gap-3 justify-center">
                <button onClick={() => navigate('/')} className="btn-secondary text-sm">
                  Home
                </button>
                <button onClick={() => navigate('/auth')} className="btn-secondary text-sm">
                  Sign in again
                </button>
                <button onClick={() => window.location.reload()} className="btn-primary text-sm">
                  Retry
                </button>
              </div>
              <div className="mt-6 max-w-xs mx-auto max-h-[40vh] overflow-y-auto"><Troubleshooting /></div>
            </div>
          )}
          {state === 'closed' && (
            <div className="text-center">
              <h2 className="text-white text-lg font-semibold mb-2">Session ended</h2>
              <p className="text-zinc-400 text-sm mb-6">The connection was closed.</p>
              <button onClick={() => navigate('/dashboard')} className="btn-secondary text-sm">
                Back to devices
              </button>
            </div>
          )}
        </div>
      )}

      {/* Clipboard toast */}
      {clipboardToast && (
        <div className="absolute top-14 left-1/2 -translate-x-1/2 z-40 bg-zinc-800 text-zinc-100 text-xs px-3 py-1.5 rounded-full shadow-lg pointer-events-none">
          {clipboardToast}
        </div>
      )}

      {/* Toolbar: always reachable, since touch screens cannot hover */}
      {state === 'streaming' && (
        <MovableBar>
            {toolbar && (
              <>
                <span className="shrink-0 px-1.5 text-[11px] text-zinc-400 tabular-nums">
                  <span className="status-dot bg-green-400 mr-1.5" />
                  {stats.ping ? `${stats.ping} ms` : 'Connected'} · {stats.fps} fps
                </span>
                {viewOnly && <span className="shrink-0 px-1.5 text-[11px] text-amber-400">View only</span>}
                {!viewOnly && <button type="button" className={toolButton} aria-pressed={keyboard} onClick={() => setKeyboard((k) => !k)}>Keyboard</button>}
                {modes && <button type="button" className={toolButton} title="Change the picture mode" onClick={nextMode}>{mode.label}</button>}
                {!viewOnly && screens.count > 1 && <button type="button" className={toolButton} onClick={nextScreen}>
                  {screens.shown < 0 ? 'All screens' : `Screen ${screens.shown + 1}`}</button>}
                {chat.available && <button type="button" className={toolButton}
                  onClick={() => setChat((c) => ({ ...c, open: !c.open, unread: 0 }))}>{chat.unread ? `Chat (${chat.unread})` : 'Chat'}</button>}
                {chat.available && !recording && <button type="button" className={toolButton}
                  aria-expanded={recordMenu} onClick={() => setRecordMenu((m) => !m)}>Record</button>}
                {recording && <button type="button" className={`${toolButton} !text-red-400 tabular-nums`} onClick={stopRecording}>
                  ■ Stop {Math.floor(recording.seconds / 60)}:{String(recording.seconds % 60).padStart(2, '0')}</button>}
                {recording && <button type="button" className={toolButton} onClick={pauseRecording}>{recording.paused ? 'Resume' : 'Pause'}</button>}
                {cameraAllowed && <button type="button" className={`${toolButton} ${camera.on ? '!text-red-400' : ''}`} aria-pressed={cameraOpen}
                  onClick={() => { if (cameraOpen && camera.on) stopCamera(); setCameraOpen((o) => !o) }}>Camera</button>}
                {admin.allowed && <button type="button" className={toolButton} aria-pressed={admin.open}
                  onClick={() => setAdmin((a) => ({ ...a, open: !a.open }))}>{admin.unlocked ? 'Admin on' : 'Admin'}</button>}
                {appRemote.allowed && <button type="button" className={toolButton} aria-pressed={appRemote.open}
                  onClick={() => setAppRemote((a) => ({ ...a, open: !a.open }))}>PC app</button>}
                <button type="button" className={toolButton} title="Save a picture of the screen to this device"
                  onClick={() => { if (canvasRef.current) { saveScreenshot(canvasRef.current); showToast('Screenshot saved') } }}>Screenshot</button>
                <button type="button" className={toolButton} aria-pressed={sound} onClick={toggleSound}>{sound ? 'Sound on' : 'Sound'}</button>
                {!viewOnly && <button type="button" className={toolButton} onClick={openFiles}>Files</button>}
                <button type="button" className={toolButton} onClick={() => toggleFullscreen().catch(() => {})}>
                  {fullscreen ? 'Exit full screen' : 'Full screen'}
                </button>
                {view.scale > 1 && <button type="button" className={toolButton} onClick={() => setView({ scale: 1, x: 0, y: 0 })}>Fit</button>}
                {!viewOnly && <button type="button" className={toolButton} title="Copy the PC's clipboard to this device" onClick={() => send({ type: 'ClipboardGet' })}>Copy</button>}
                {!viewOnly && <button type="button" className={toolButton} title="Paste this device's clipboard on the PC" onClick={pasteFromDevice}>Paste</button>}
                <button type="button" className={toolButton} onClick={() => setTips(true)}>Tips</button>
                <button type="button" className={toolButton} title="Lock the PC now" onClick={() => send({ type: 'Lock' })}>Lock PC</button>
                <button type="button" className={`${toolButton} !text-red-400`} onClick={disconnect}>Disconnect</button>
              </>
            )}
            <button type="button" className={toolButton} aria-expanded={toolbar} onClick={() => setToolbar((t) => !t)}>
              {toolbar ? 'Hide' : 'Menu'}
            </button>
        </MovableBar>
      )}
    </div>
  )
}

function StatusOverlay({ title, subtitle }: { title: string; subtitle: string }) {
  return (
    <div className="text-center">
      <div className="w-8 h-8 rounded-full border-2 border-zinc-700 border-t-pink-500 animate-spin mx-auto mb-5" />
      <h2 className="text-white text-base font-semibold mb-1">{title}</h2>
      <p className="text-zinc-400 text-sm">{subtitle}</p>
    </div>
  )
}
