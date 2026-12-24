// Plays the PC's sound packets: "AUD1", sample rate, then 16-bit mono samples
const HEADER = 0x31445541 // "AUD1" read as a little-endian number
const MAX_DELAY = 0.35

export const isAudioPacket = (data: ArrayBuffer) =>
  data.byteLength > 8 && new DataView(data).getUint32(0, true) === HEADER

export function createAudioPlayer() {
  // Must be created from a tap, or the browser keeps it silent
  const context = new AudioContext()
  context.resume().catch(() => {})
  let next = 0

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
      source.connect(context.destination)
      source.start(next)
      next += buffer.duration
    },
    close: () => { context.close().catch(() => {}) },
  }
}
