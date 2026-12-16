import { useCallback, useEffect, useState } from 'react'

const EMPTY: ReadonlySet<string> = new Set()

type Stored = { scope: string; ids: ReadonlySet<string> }

const persistedByNamespace = new Map<string, Stored>()

function normalizeSelectionScope(scope: string): string {
  if (!scope) return ''
  const params = new URLSearchParams(scope)
  params.delete('page')
  params.delete('pageSize')
  return params.toString()
}

export function usePageSelection(scope: string, _pageIds: readonly string[], namespace = 'default') {
  const normalizedScope = normalizeSelectionScope(scope)
  const [stored, setStored] = useState<Stored>(() => {
    const saved = persistedByNamespace.get(namespace)
    return saved && saved.scope === normalizedScope ? saved : { scope: normalizedScope, ids: EMPTY }
  })

  const selected = stored.scope === normalizedScope ? stored.ids : EMPTY

  useEffect(() => {
    if (stored.scope !== normalizedScope) {
      const saved = persistedByNamespace.get(namespace)
      const next = saved && saved.scope === normalizedScope ? saved : { scope: normalizedScope, ids: EMPTY }
      setStored(next)
      persistedByNamespace.set(namespace, next)
    }
  }, [namespace, normalizedScope, stored.scope])

  const select = useCallback(
    (ids: ReadonlySet<string>) => {
      const next = { scope: normalizedScope, ids }
      setStored(next)
      persistedByNamespace.set(namespace, next)
    },
    [namespace, normalizedScope],
  )

  const clear = useCallback(() => {
    const next = { scope: normalizedScope, ids: EMPTY }
    setStored(next)
    persistedByNamespace.set(namespace, next)
  }, [namespace, normalizedScope])

  return { selected, select, clear }
}
