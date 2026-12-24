export interface Recording { stop: () => void; pause: () => void; resume: () => void }

const stamp = () => new Date().toISOString().slice(0, 19).replace(/[:T]/g, '-')

export function saveFile(blob: Blob, name: string): void {
  const link = document.createElement('a')
  link.href = URL.createObjectURL(blob)
  link.download = name
  link.click()
  window.setTimeout(() => URL.revokeObjectURL(link.href), 60_000)
}

export const saveScreenshot = (canvas: HTMLCanvasElement) =>
  canvas.toBlob((blob) => { if (blob) saveFile(blob, `dhurta-screenshot-${stamp()}.png`) }, 'image/png')

/** Records the picture shown here, with the given sound tracks, into a file that stays on this device. */
export function startRecording(canvas: HTMLCanvasElement, sound: MediaStreamTrack[] = []): Recording | null {
  if (typeof MediaRecorder === 'undefined' || !canvas.captureStream) return null
  const kinds = sound.length
    ? ['video/mp4;codecs=avc1,mp4a.40.2', 'video/webm;codecs=vp9,opus', 'video/webm']
    : ['video/mp4', 'video/webm;codecs=vp9', 'video/webm']
  const type = kinds.find((t) => MediaRecorder.isTypeSupported(t))
  if (!type) return null

  const stream = canvas.captureStream(15)
  sound.forEach((track) => stream.addTrack(track))
  const recorder = new MediaRecorder(stream, { mimeType: type, videoBitsPerSecond: 2_500_000 })
  const parts: Blob[] = []
  recorder.ondataavailable = (e) => { if (e.data.size) parts.push(e.data) }
  recorder.onstop = () => {
    stream.getTracks().forEach((t) => t.stop())
    saveFile(new Blob(parts, { type }), `dhurta-recording-${stamp()}.${type.startsWith('video/mp4') ? 'mp4' : 'webm'}`)
  }
  recorder.start(1000)
  return {
    stop: () => { if (recorder.state !== 'inactive') recorder.stop() },
    pause: () => { if (recorder.state === 'recording') recorder.pause() },
    resume: () => { if (recorder.state === 'paused') recorder.resume() },
  }
}
