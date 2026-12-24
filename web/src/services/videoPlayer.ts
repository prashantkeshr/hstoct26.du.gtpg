// Plays the PC's picture when it arrives as video: "H264", a keyframe flag, then the data
const HEADER = 0x34363248 // "H264" read as a little-endian number

export const isVideoPacket = (data: ArrayBuffer) =>
  data.byteLength > 5 && new DataView(data).getUint32(0, true) === HEADER

export async function canPlayVideo(): Promise<boolean> {
  if (typeof VideoDecoder === 'undefined' || sessionStorage.getItem('dh_no_video')) return false
  try {
    return (await VideoDecoder.isConfigSupported({ codec: 'avc1.42E033' })).supported === true
  } catch {
    return false
  }
}

// The stream names its own codec in the settings block (type 7) at the front of a keyframe
function codecOf(video: Uint8Array): string | null {
  for (let i = 0; i + 6 < video.length; i++) {
    if (video[i] === 0 && video[i + 1] === 0 && video[i + 2] === 1 && (video[i + 3] & 0x1f) === 7) {
      return 'avc1.' + [video[i + 4], video[i + 5], video[i + 6]].map((b) => b.toString(16).padStart(2, '0')).join('')
    }
  }
  return null
}

/** `shown` draws a decoded picture; `broken` is called once if this browser cannot play the stream. */
export function createVideoPlayer(shown: (frame: VideoFrame) => void, broken: () => void) {
  let decoder: VideoDecoder | null = null
  let codec = ''
  let time = 0
  let failed = false

  const fail = () => {
    if (failed) return
    failed = true
    sessionStorage.setItem('dh_no_video', '1')
    broken()
  }

  return {
    play(packet: ArrayBuffer) {
      if (failed) return
      const key = new Uint8Array(packet, 4, 1)[0] === 1
      const video = new Uint8Array(packet, 5)
      try {
        const named = key ? codecOf(video) : null
        if (named && (named !== codec || decoder?.state !== 'configured')) {
          if (decoder && decoder.state !== 'closed') decoder.close()
          decoder = new VideoDecoder({ output: shown, error: fail })
          decoder.configure({ codec: named, optimizeForLatency: true })
          codec = named
        }
        if (!decoder) return fail()
        decoder.decode(new EncodedVideoChunk({ type: key ? 'key' : 'delta', timestamp: (time += 50_000), data: video }))
      } catch {
        fail()
      }
    },
    close() {
      if (decoder && decoder.state !== 'closed') decoder.close()
      decoder = null
    },
  }
}
