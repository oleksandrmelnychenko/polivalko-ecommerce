// Lightweight Web Audio API sound feedback for POS barcode scanning.
// Zero external audio assets; works offline and silently no-ops if unavailable.

let sharedAudioCtx: AudioContext | null = null

function getAudioContext(): AudioContext | null {
  if (typeof window === 'undefined') return null
  const Ctor =
    window.AudioContext ??
    (window as unknown as { webkitAudioContext?: typeof AudioContext }).webkitAudioContext
  if (!Ctor) return null
  if (!sharedAudioCtx) {
    try {
      sharedAudioCtx = new Ctor()
    } catch {
      return null
    }
  }
  if (sharedAudioCtx.state === 'suspended') {
    void sharedAudioCtx.resume().catch(() => {})
  }
  return sharedAudioCtx
}

/** Crisp short cashier beep confirming a scanned item was added to the cart. */
export function playScanSuccess(): void {
  const ctx = getAudioContext()
  if (!ctx) return

  const now = ctx.currentTime
  const osc = ctx.createOscillator()
  const gain = ctx.createGain()

  osc.type = 'sine'
  osc.frequency.setValueAtTime(1046.5, now)
  osc.frequency.setValueAtTime(1396.9, now + 0.04)

  gain.gain.setValueAtTime(0.001, now)
  gain.gain.linearRampToValueAtTime(0.11, now + 0.008)
  gain.gain.exponentialRampToValueAtTime(0.001, now + 0.095)

  osc.connect(gain)
  gain.connect(ctx.destination)

  osc.start(now)
  osc.stop(now + 0.1)
}

/** Low double buzz alerting the cashier that the scanned barcode was not found. */
export function playScanError(): void {
  const ctx = getAudioContext()
  if (!ctx) return

  const now = ctx.currentTime
  for (const offset of [0, 0.11]) {
    const osc = ctx.createOscillator()
    const gain = ctx.createGain()

    osc.type = 'triangle'
    osc.frequency.setValueAtTime(220, now + offset)

    gain.gain.setValueAtTime(0.001, now + offset)
    gain.gain.linearRampToValueAtTime(0.14, now + offset + 0.01)
    gain.gain.exponentialRampToValueAtTime(0.001, now + offset + 0.085)

    osc.connect(gain)
    gain.connect(ctx.destination)

    osc.start(now + offset)
    osc.stop(now + offset + 0.09)
  }
}
