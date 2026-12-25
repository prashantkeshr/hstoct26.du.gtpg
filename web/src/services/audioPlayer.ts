// Plays the PC's sound packets: "AUD1", sample rate, then 16-bit mono samples
const HEADER = 0x31445541 // "AUD1" read as a little-endian number
const MAX_DELAY = 0.35

export const isAudioPacket = (data: ArrayBuffer) =>
  data.byteLength > 8 && new DataView(data).getUint32(0, true) === HEADER

// The camera's microphone uses the same packets, tagged "MIC1"
export const isMicPacket = (data: ArrayBuffer) =>
  data.byteLength > 8 && new DataView(data).getUint32(0, true) === 0x3143494d

export function createAudioPlayer() {
  // Must be created from a tap, or the browser keeps it silent
  const context = new AudioContext()
  context.resume().catch(() => {})
  const speaker = context.createGain()
  speaker.connect(context.destination)
  let tape: MediaStreamAudioDestinationNode | null = null
  let voice: MediaStream | null = null
  let next = 0

  const release = () => {
    voice?.getTracks().forEach((t) => t.stop())
    voice = null
    tape = null
  }

  return {
    play(data: ArrayBuffer) {
      const rate = new DataView(data).getUint32(4, true)
      const samples = new Int16Array(data, 8, (data.byteLength - 8) >> 1)
      const buffer = context.createBuffer(1, samples.length, rate)
      const channel = buffer.getChannelData(0)
      for (let i = 0; i < samples.length; i++) channel[i] = samples[i] / 32768
      const now = context.currentTime
      if (next < now) next = now + 0.08 // small cushion against uneven arrival
      if (next - now > MAX_DELAY) return // fallen behind: skip to stay in step with the picture
      const source = context.createBufferSource()
      source.buffer = buffer
      source.connect(speaker)
      if (tape) source.connect(tape)
      source.start(next)
      next += buffer.duration
    },
    /** Off keeps receiving, for a recording, without playing it aloud. */
    setAudible: (audible: boolean) => { speaker.gain.value = audible ? 1 : 0 },
    /** The sound track for a recording; `microphone` is mixed in but never played back. */
    record(microphone?: MediaStream): MediaStreamTrack[] {
      release()
      tape = context.createMediaStreamDestination()
      // A silent source keeps the track running while the PC is quiet
      const quiet = context.createConstantSource()
      quiet.offset.value = 0
      quiet.connect(tape)
      quiet.start()
      if (microphone) {
        voice = microphone
        context.createMediaStreamSource(microphone).connect(tape)
      }
      return tape.stream.getAudioTracks()
    },
    release,
    close: () => { release(); context.close().catch(() => {}) },
  }
}
