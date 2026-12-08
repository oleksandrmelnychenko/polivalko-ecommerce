import { useEffect, useLayoutEffect, useRef } from 'react'

const SUFFIX = 'Консоль Poli-Valko'

export function formatDocumentTitle(title: string | null | undefined): string {
  return title ? `${title} · ${SUFFIX}` : SUFFIX
}

function apply(title: string | null | undefined): void {
  document.title = formatDocumentTitle(title)
}

export function useDocumentTitle(title: string | null | undefined): void {
  useEffect(() => apply(title), [title])
}

export function useDefaultDocumentTitle(title: string | null | undefined, enabled = true): void {
  useLayoutEffect(() => {
    if (enabled) apply(title)
  }, [enabled, title])
}

export function useOverlayDocumentTitle(title: string | null | undefined): void {
  const previousRef = useRef<string | null>(null)

  useEffect(() => {
    const previous = document.title
    previousRef.current = previous
    return () => {
      document.title = previous
      previousRef.current = null
    }
  }, [])

  useEffect(() => {
    if (title) {
      apply(title)
    } else if (previousRef.current !== null) {
      document.title = previousRef.current
    }
  }, [title])
}
