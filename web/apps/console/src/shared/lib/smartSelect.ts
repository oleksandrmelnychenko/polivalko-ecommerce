import type { ComboboxItem, ComboboxParsedItem, OptionsFilter } from '@mantine/core'
import { createSearchIndex, type SearchField, type SearchIndex } from '@polivalko/shared/lib/searchEngine'
import { useCallback, useEffect, useRef, useState } from 'react'

const LEADING_DECORATION_RE = /^[·—\s]+/

function isGroup(item: ComboboxParsedItem): item is { group: string; items: ComboboxItem[] } {
  return 'group' in item && Array.isArray(item.items)
}

/**
 * Pass-through Mantine options filter for server-backed searchable Select/MultiSelect.
 * Prevents Mantine from client-hiding server results matched by barcode/SKU/alias/translit/note.
 */
export const serverPassthroughFilter: OptionsFilter = ({ options }) => options

/**
 * Creates a Mantine OptionsFilter powered by @polivalko/shared/lib/searchEngine
 * (multi-token, UK/RU/EN translit, qwerty<->йцукен, diacritics, apostrophes, homoglyphs, fuzzy, ranked).
 * Optionally accepts extra searchable metadata (e.g. ancestor category path, slug, code, note) keyed by option value.
 */
export function createSmartOptionsFilter(
  metaByValue?: ReadonlyMap<string, string | readonly (string | null | undefined)[]> | Readonly<Record<string, string | readonly (string | null | undefined)[]>>,
): OptionsFilter {
  const getMeta = (value: string): string | readonly (string | null | undefined)[] | undefined => {
    if (!metaByValue) return undefined
    if (metaByValue instanceof Map) return metaByValue.get(value)
    return (metaByValue as Readonly<Record<string, string | readonly (string | null | undefined)[]>>)[value]
  }

  const flatIndexCache = new WeakMap<readonly ComboboxItem[], SearchIndex<ComboboxItem>>()
  const flatFields: readonly SearchField<ComboboxItem>[] = [
    { name: 'label', weight: 9, value: (item) => item.label.replace(LEADING_DECORATION_RE, '') },
    { name: 'meta', weight: 6, value: (item) => getMeta(item.value) },
    { name: 'value', weight: 2, isCode: true, value: (item) => item.value },
  ]

  const getIndex = (items: readonly ComboboxItem[], groupName?: string): SearchIndex<ComboboxItem> => {
    if (groupName === undefined) {
      const cached = flatIndexCache.get(items)
      if (cached) return cached
      const created = createSearchIndex(items, flatFields)
      flatIndexCache.set(items, created)
      return created
    }
    return createSearchIndex(items, [
      ...flatFields,
      { name: 'group', weight: 4, value: () => groupName },
    ])
  }

  return ({ options, search, limit }) => {
    const query = search.trim()
    if (!query) {
      return typeof limit === 'number' && limit > 0 ? options.slice(0, limit) : options
    }

    const filterItems = (items: readonly ComboboxItem[], groupName?: string): ComboboxItem[] => {
      const hits = getIndex(items, groupName).search(query, {
        limit: typeof limit === 'number' && limit > 0 ? limit : undefined,
      })
      return hits.map((h) => h.item)
    }

    const result: ComboboxParsedItem[] = []
    let remaining = typeof limit === 'number' && limit > 0 ? limit : Infinity

    for (const entry of options) {
      if (remaining <= 0) break
      if (isGroup(entry)) {
        const matched = filterItems(entry.items, entry.group)
        if (matched.length > 0) {
          const sliced = Number.isFinite(remaining) ? matched.slice(0, remaining) : matched
          result.push({ group: entry.group, items: sliced })
          remaining -= sliced.length
        }
      } else {
        // When all entries are flat ComboboxItems, reuse `options` directly so WeakMap index stays warm across keystrokes.
        const allFlat = options.every((o) => !isGroup(o))
        const flat = allFlat ? (options as readonly ComboboxItem[]) : options.filter((o): o is ComboboxItem => !isGroup(o))
        return filterItems(flat)
      }
    }
    return result
  }
}

export const smartOptionsFilter: OptionsFilter = createSmartOptionsFilter()

export type AsyncSelectOption<T> = {
  value: string
  label: string
  item: T
}

/**
 * Debounced, abortable async search hook for server-backed Mantine `<Select searchable>` pickers.
 * - Cancels superseded in-flight requests via AbortController + generation counter
 * - Clears stale results immediately when query length drops below `minLength`
 * - Suppresses Mantine's label-refetch quirk (when selecting an option fires `onSearchChange(option.label)`)
 * - Exposes `loading` and `error` states cleanly
 */
export function useAsyncSelectSearch<T>({
  search,
  minLength = 1,
  debounceMs = 250,
  enabled = true,
  initialQuery = '',
  fetchWhenEmpty = false,
}: {
  search: (query: string, signal: AbortSignal) => Promise<T[]>
  minLength?: number
  debounceMs?: number
  enabled?: boolean
  initialQuery?: string
  fetchWhenEmpty?: boolean
}) {
  const [query, setQuery] = useState(initialQuery)
  const [items, setItems] = useState<T[]>([])
  const [loading, setLoading] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const searchRef = useRef(search)
  const suppressedLabelRef = useRef<string | null>(null)
  const skipFetchForQueryRef = useRef<string | null>(null)
  const genRef = useRef(0)

  useEffect(() => {
    searchRef.current = search
  }, [search])

  const trimmedQuery = query.trim()
  const canFetch = enabled && (trimmedQuery.length > 0 ? trimmedQuery.length >= minLength : fetchWhenEmpty)

  const onSearchChange = useCallback(
    (next: string) => {
      if (suppressedLabelRef.current !== null && next === suppressedLabelRef.current) {
        suppressedLabelRef.current = null
        skipFetchForQueryRef.current = next
        setQuery(next)
        return
      }
      suppressedLabelRef.current = null
      skipFetchForQueryRef.current = null
      setQuery(next)
      const trimmed = next.trim()
      if ((trimmed.length === 0 && !fetchWhenEmpty) || (trimmed.length > 0 && trimmed.length < minLength)) {
        genRef.current++
        setItems([])
        setLoading(false)
        setError(null)
      }
    },
    [fetchWhenEmpty, minLength],
  )

  const suppressNextLabelSearch = useCallback((selectedLabel: string | null | undefined) => {
    suppressedLabelRef.current = selectedLabel ?? null
  }, [])

  const reset = useCallback((nextQuery = '') => {
    genRef.current++
    suppressedLabelRef.current = null
    skipFetchForQueryRef.current = null
    setQuery(nextQuery)
    setItems([])
    setLoading(false)
    setError(null)
  }, [])

  useEffect(() => {
    if (!canFetch) {
      genRef.current++
      return undefined
    }
    if (skipFetchForQueryRef.current !== null && query === skipFetchForQueryRef.current) {
      skipFetchForQueryRef.current = null
      return undefined
    }

    const gen = ++genRef.current
    const controller = new AbortController()
    const timer = window.setTimeout(async () => {
      setLoading(true)
      setError(null)
      try {
        const nextItems = await searchRef.current(trimmedQuery, controller.signal)
        if (controller.signal.aborted || gen !== genRef.current) return
        setItems(nextItems)
      } catch (err) {
        if (controller.signal.aborted || gen !== genRef.current) return
        setError(err instanceof Error ? err.message : 'Помилка пошуку')
      } finally {
        if (!controller.signal.aborted && gen === genRef.current) {
          setLoading(false)
        }
      }
    }, debounceMs)

    return () => {
      window.clearTimeout(timer)
      controller.abort()
    }
  }, [canFetch, debounceMs, query, trimmedQuery])

  return {
    query,
    setQuery,
    onSearchChange,
    suppressNextLabelSearch,
    items: canFetch ? items : [],
    setItems,
    loading: canFetch ? loading : false,
    error: canFetch ? error : null,
    reset,
  }
}
