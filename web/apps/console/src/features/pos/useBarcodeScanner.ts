import { useCallback, useEffect, useRef } from 'react'
import {
  isEditableEventTarget,
  isValidGtinChecksum,
  physicalKeyFromCode,
  sanitizeBarcode,
} from './barcodeScanner'

const MAX_INTER_KEY_MS = 65
const AUTO_COMMIT_INTER_KEY_MS = 55
const IDLE_RESET_MS = 160
const AUTO_COMMIT_IDLE_MS = 175
const MIN_SCAN_LENGTH = 4
const MIN_AUTO_COMMIT_DIGITS = 8

type UseBarcodeScannerOptions = {
  /** Disable while a modal is open or POS is not ready. */
  enabled: boolean
  /** Invoked when a hardware HID barcode scanner completes a scan (Enter, Tab, or auto-commit digit burst). */
  onScan: (barcode: string) => void
}

/**
 * Listens globally for USB / Bluetooth / 2.4GHz HID keyboard-wedge barcode scanners.
 * Works even when the cashier clicked away from the search box (e.g. onto a category,
 * product tile, or payment toggle), supports Enter/Tab suffixes AND suffix-less numeric scanners,
 * while never interfering with normal typing in form inputs.
 */
export function useBarcodeScanner({ enabled, onScan }: UseBarcodeScannerOptions): void {
  const onScanRef = useRef(onScan)
  useEffect(() => {
    onScanRef.current = onScan
  }, [onScan])

  useEffect(() => {
    if (!enabled) return

    let buffer = ''
    let lastKeyAt = 0
    let maxGap = 0
    let resetTimer: number | null = null

    const clearBuffer = () => {
      buffer = ''
      lastKeyAt = 0
      maxGap = 0
      if (resetTimer !== null) {
        window.clearTimeout(resetTimer)
        resetTimer = null
      }
    }

    const commitIfReady = (code: string) => {
      const cleaned = sanitizeBarcode(code)
      clearBuffer()
      if (cleaned.length >= MIN_SCAN_LENGTH) {
        onScanRef.current(cleaned)
      }
    }

    const scheduleIdleCheck = () => {
      if (resetTimer !== null) window.clearTimeout(resetTimer)
      resetTimer = window.setTimeout(() => {
        const cleaned = sanitizeBarcode(buffer)
        // Auto-commit suffix-less hardware scanners when an 8..14 digit burst arrives at scanner speed.
        const looksLikeHardwareDigitScan =
          /^\d{8,15}$/.test(cleaned) &&
          maxGap <= AUTO_COMMIT_INTER_KEY_MS &&
          (cleaned.length >= MIN_AUTO_COMMIT_DIGITS || isValidGtinChecksum(cleaned))

        if (looksLikeHardwareDigitScan) {
          commitIfReady(cleaned)
        } else {
          clearBuffer()
        }
      }, AUTO_COMMIT_IDLE_MS)
    }

    const handleKeyDown = (event: KeyboardEvent) => {
      if (event.ctrlKey || event.metaKey || event.altKey) return
      // Let focused inputs handle their own typing (the main search bar uses useSearchInputScanner).
      if (isEditableEventTarget(event.target)) {
        clearBuffer()
        return
      }

      const now = performance.now()

      if (event.key === 'Enter' || event.key === 'Tab') {
        const recentEnough = lastKeyAt > 0 && now - lastKeyAt <= MAX_INTER_KEY_MS * 2
        if (buffer.length >= MIN_SCAN_LENGTH && recentEnough) {
          event.preventDefault()
          event.stopPropagation()
          commitIfReady(buffer)
          return
        }
        clearBuffer()
        return
      }

      if (event.key === 'Shift' || event.key === 'CapsLock') return

      const char =
        physicalKeyFromCode(event.code, event.shiftKey) ??
        (event.key.length === 1 ? event.key : null)

      if (!char) {
        clearBuffer()
        return
      }

      if (buffer.length > 0) {
        const gap = now - lastKeyAt
        if (gap > MAX_INTER_KEY_MS) {
          buffer = ''
          maxGap = 0
        } else {
          maxGap = Math.max(maxGap, gap)
        }
      }

      buffer += char
      lastKeyAt = now
      scheduleIdleCheck()
    }

    window.addEventListener('keydown', handleKeyDown, true)
    return () => {
      window.removeEventListener('keydown', handleKeyDown, true)
      clearBuffer()
    }
  }, [enabled])
}

type UseSearchInputScannerOptions = {
  /** Called when a fast hardware scanner burst is detected inside the search input. */
  onHardwareScan: (barcode: string) => void
  /** Called to clear or restore the search text when a burst gets separated from stale text (e.g. "газоно611698159668"). */
  onStripBurstFromInput: () => void
}

/**
 * Tracks keystroke cadence INSIDE the main search TextInput so if the cashier had
 * stale search text like "газоно" in the box and scans a barcode with a physical scanner,
 * the burst ("611698159668") is cleanly separated from "газоно" — whether the scanner
 * ends with Enter, Tab, or sends no suffix at all.
 */
export function useSearchInputScanner({
  onHardwareScan,
  onStripBurstFromInput,
}: UseSearchInputScannerOptions) {
  const burstRef = useRef({
    chars: '',
    lastAt: 0,
    maxGap: 0,
    timer: null as number | null,
  })

  const onScanRef = useRef(onHardwareScan)
  const onStripRef = useRef(onStripBurstFromInput)
  useEffect(() => {
    onScanRef.current = onHardwareScan
    onStripRef.current = onStripBurstFromInput
  }, [onHardwareScan, onStripBurstFromInput])

  const resetBurst = useCallback(() => {
    const state = burstRef.current
    state.chars = ''
    state.lastAt = 0
    state.maxGap = 0
    if (state.timer !== null) {
      window.clearTimeout(state.timer)
      state.timer = null
    }
  }, [])

  useEffect(() => () => resetBurst(), [resetBurst])

  /**
   * Call from the search input's `onKeyDown`.
   * Returns `true` when the key was handled as a hardware barcode scan commit (Enter/Tab).
   */
  const handleInputKeyDown = useCallback(
    (event: React.KeyboardEvent<HTMLInputElement>): boolean => {
      if (event.ctrlKey || event.metaKey || event.altKey) {
        resetBurst()
        return false
      }

      const state = burstRef.current
      const now = performance.now()

      if (event.key === 'Enter' || event.key === 'Tab') {
        const recent = state.lastAt > 0 && now - state.lastAt <= MAX_INTER_KEY_MS * 2
        const code = sanitizeBarcode(state.chars)
        const isFastBurst =
          recent && code.length >= MIN_SCAN_LENGTH && state.maxGap <= MAX_INTER_KEY_MS

        resetBurst()
        if (isFastBurst) {
          event.preventDefault()
          onStripRef.current()
          onScanRef.current(code)
          return true
        }
        return false
      }

      if (event.key === 'Shift' || event.key === 'CapsLock') return false

      const char =
        physicalKeyFromCode(event.code, event.shiftKey) ??
        (event.key.length === 1 ? event.key : null)

      if (!char) {
        resetBurst()
        return false
      }

      if (state.chars.length > 0) {
        const gap = now - state.lastAt
        if (gap > MAX_INTER_KEY_MS) {
          state.chars = ''
          state.maxGap = 0
        } else {
          state.maxGap = Math.max(state.maxGap, gap)
        }
      }

      state.chars += char
      state.lastAt = now

      if (state.timer !== null) window.clearTimeout(state.timer)
      state.timer = window.setTimeout(() => {
        const code = sanitizeBarcode(state.chars)
        const looksLikeSuffixlessScan =
          /^\d{8,15}$/.test(code) &&
          state.maxGap <= AUTO_COMMIT_INTER_KEY_MS &&
          (code.length >= MIN_AUTO_COMMIT_DIGITS || isValidGtinChecksum(code))

        resetBurst()
        if (looksLikeSuffixlessScan) {
          onStripRef.current()
          onScanRef.current(code)
        }
      }, IDLE_RESET_MS)

      return false
    },
    [resetBurst],
  )

  return { handleInputKeyDown, resetBurst }
}
