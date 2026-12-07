import { useCallback, useEffect, useRef, useState } from 'react'
import { useLocation } from 'react-router-dom'

export const ROUTE_MODAL_EXIT_FALLBACK_MS = 260

/** Pure helper so modal open/close state never gets stuck across route navigations. */
export function isRouteModalOpen(closedLocationKey: string | null, currentLocationKey: string): boolean {
  return closedLocationKey !== currentLocationKey
}

/**
 * Manages open/close transition state for route-backed modals (e.g. /catalog/products/:id).
 * - Automatically reopens whenever navigation produces a new location.key (even to the same :id).
 * - Guarantees onExited runs exactly once per close, with a fallback timer if CSS transition end
 *   is skipped or interrupted (e.g. reduced motion, rapid navigation, background tab).
 */
export function useRouteModal(onExited: () => void) {
  const { key } = useLocation()
  const [closedKey, setClosedKey] = useState<string | null>(null)
  const exitedKeyRef = useRef<string | null>(null)
  const onExitedRef = useRef(onExited)
  useEffect(() => {
    onExitedRef.current = onExited
  }, [onExited])

  const opened = isRouteModalOpen(closedKey, key)

  const finishClose = useCallback(() => {
    if (closedKey !== key) return
    if (exitedKeyRef.current === key) return
    exitedKeyRef.current = key
    onExitedRef.current()
  }, [closedKey, key])

  useEffect(() => {
    if (opened) return
    const timer = window.setTimeout(finishClose, ROUTE_MODAL_EXIT_FALLBACK_MS)
    return () => window.clearTimeout(timer)
  }, [finishClose, opened])

  const close = useCallback(() => {
    setClosedKey(key)
  }, [key])

  return {
    opened,
    close,
    onExitTransitionEnd: finishClose,
  }
}
