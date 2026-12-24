import { useEffect, useRef, useState } from 'react'
import { parseHostLink } from '../services/hostLink'
import { rememberKey } from '../services/secure'

interface Props {
  onLink: (link: string) => void
  onClose: () => void
}

// Frames are decoded in the browser; nothing from the camera leaves the device
export default function QrScanner({ onLink, onClose }: Props) {
  const videoRef = useRef<HTMLVideoElement>(null)
  const onLinkRef = useRef(onLink)
  const [message, setMessage] = useState('Point the camera at the code in the Dhurta Host window.')

  useEffect(() => { onLinkRef.current = onLink }, [onLink])

  useEffect(() => {
    let stream: MediaStream | null = null
    let timer = 0
    let closed = false
    const canvas = document.createElement('canvas')

    const start = async () => {
      try {
        const { default: jsQR } = await import('jsqr')
        stream = await navigator.mediaDevices.getUserMedia({ video: { facingMode: 'environment' } })
        const video = videoRef.current
        if (closed || !video) {
          stream.getTracks().forEach((t) => t.stop())
          return
        }
        video.srcObject = stream
        await video.play()

        const scan = () => {
          if (closed) return
          const { videoWidth: w, videoHeight: h } = video
          const context = canvas.getContext('2d', { willReadFrequently: true })
          if (w && h && context) {
            const scale = Math.min(1, 800 / Math.max(w, h))
            canvas.width = Math.round(w * scale)
            canvas.height = Math.round(h * scale)
            context.drawImage(video, 0, 0, canvas.width, canvas.height)
            const image = context.getImageData(0, 0, canvas.width, canvas.height)
            const code = jsQR(image.data, image.width, image.height)
            if (code) {
              const link = parseHostLink(code.data)
              if (link) {
                rememberKey(code.data)
                onLinkRef.current(link)
                return
              }
              setMessage('That code is not from Dhurta Host.')
            }
          }
          timer = window.setTimeout(scan, 200)
        }
        scan()
      } catch {
        if (!closed) setMessage('Camera unavailable. Allow camera access, or paste the link instead.')
      }
    }
    start()

    return () => {
      closed = true
      window.clearTimeout(timer)
      stream?.getTracks().forEach((t) => t.stop())
    }
  }, [])

  return (
    <div className="space-y-3">
      <video ref={videoRef} className="w-full aspect-square object-cover rounded-lg bg-black" muted playsInline />
      <p className="text-xs text-zinc-400" role="status">{message}</p>
      <button type="button" onClick={onClose} className="btn-secondary w-full text-xs">
        Cancel
      </button>
    </div>
  )
}
