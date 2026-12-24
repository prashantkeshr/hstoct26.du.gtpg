/** Records the picture shown here into a video file that stays on this device. */
export function startRecording(canvas: HTMLCanvasElement): (() => void) | null {
  if (typeof MediaRecorder === 'undefined' || !canvas.captureStream) return null
  const type = ['video/mp4', 'video/webm;codecs=vp9', 'video/webm'].find((t) => MediaRecorder.isTypeSupported(t))
  if (!type) return null

  const stream = canvas.captureStream(15)
  const recorder = new MediaRecorder(stream, { mimeType: type, videoBitsPerSecond: 2_500_000 })
  const parts: Blob[] = []
  recorder.ondataavailable = (e) => { if (e.data.size) parts.push(e.data) }
  recorder.onstop = () => {
    stream.getTracks().forEach((t) => t.stop())
    const link = document.createElement('a')
    link.href = URL.createObjectURL(new Blob(parts, { type }))
    const stamp = new Date().toISOString().slice(0, 19).replace(/[:T]/g, '-')
    link.download = `dhurta-recording-${stamp}.${type.startsWith('video/mp4') ? 'mp4' : 'webm'}`
    link.click()
    window.setTimeout(() => URL.revokeObjectURL(link.href), 60_000)
  }
  recorder.start(1000)
  return () => { if (recorder.state !== 'inactive') recorder.stop() }
}
