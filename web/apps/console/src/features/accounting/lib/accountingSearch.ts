import { compareSortableValues } from '@polivalko/shared/lib/searchEngine'
import { useCallback, useEffect, useRef, useState } from 'react'
import { useAsyncSelectSearch } from '@/shared/lib/smartSelect'

export {
  applyDateRangeChange,
  normalizeDateRange,
  parseDecimalValue,
  utcMonthLastDay,
  utcMonthRange,
  utcQuarterRange,
} from './accountingDateUtils'

function isEmptySortable(value: unknown): boolean {
  return value === null || value === undefined || value === '' || (typeof value === 'number' && Number.isNaN(value))
}

/**
 * Compares two sortable values with Ukrainian collation (`compareSortableValues`)
 * while keeping empty/null/undefined values at the end for both ascending and descending directions.
 */
export function compareDirectional(a: unknown, b: unknown, direction: 'asc' | 'desc'): number {
  const aEmpty = isEmptySortable(a)
  const bEmpty = isEmptySortable(b)
  if (aEmpty && bEmpty) return 0
  if (aEmpty) return 1
  if (bEmpty) return -1
  const cmp = compareSortableValues(a, b)
  return direction === 'asc' ? cmp : -cmp
}

/**
 * Wraps `useAsyncSelectSearch` for Mantine `<Select searchable>` with guaranteed suppression
 * of Mantine's post-selection `onSearchChange(selectedOption.label)` refetch regardless of
 * whether Mantine fires `onSearchChange` before or after `onChange`.
 */
export function useAccountingAsyncSelect<T>({
  search,
  minLength = 1,
  debounceMs = 250,
  enabled = true,
  initialLabel = '',
  fetchWhenEmpty = false,
  clearInputOnSelect = false,
}: {
  search: (query: string, signal: AbortSignal) => Promise<T[]>
  minLength?: number
  debounceMs?: number
  enabled?: boolean
  initialLabel?: string
  fetchWhenEmpty?: boolean
  clearInputOnSelect?: boolean
}) {
  const [searchValue, setSearchValue] = useState(initialLabel)
  const suppressedLabelRef = useRef<string | null>(initialLabel.trim() || null)
  const itemsRef = useRef<T[]>([])
  const searchRef = useRef(search)

  useEffect(() => {
    searchRef.current = search
  }, [search])

  const wrappedSearch = useCallback(async (query: string, signal: AbortSignal) => {
    if (suppressedLabelRef.current !== null && query === suppressedLabelRef.current) {
      return itemsRef.current
    }
    return searchRef.current(query, signal)
  }, [])

  const {
    query,
    onSearchChange: rawOnSearchChange,
    suppressNextLabelSearch,
    items,
    setItems,
    loading,
    error,
    reset: rawReset,
  } = useAsyncSelectSearch<T>({
    search: wrappedSearch,
    minLength,
    debounceMs,
    enabled,
    initialQuery: '',
    fetchWhenEmpty,
  })

  useEffect(() => {
    itemsRef.current = items
  }, [items])

  const onSearchChange = useCallback(
    (next: string) => {
      if (suppressedLabelRef.current !== null && next.trim() === suppressedLabelRef.current) {
        if (!clearInputOnSelect) setSearchValue(next)
        return
      }
      suppressedLabelRef.current = null
      setSearchValue(next)
      rawOnSearchChange(next)
    },
    [clearInputOnSelect, rawOnSearchChange],
  )

  const markSelectedLabel = useCallback(
    (label: string | null | undefined) => {
      const clean = (label ?? '').trim()
      suppressedLabelRef.current = clean || null
      suppressNextLabelSearch(label ?? null)
      if (clearInputOnSelect) {
        setSearchValue('')
        rawReset('')
      } else {
        setSearchValue(label ?? '')
        if (!clean) {
          rawOnSearchChange('')
        }
      }
    },
    [clearInputOnSelect, rawOnSearchChange, rawReset, suppressNextLabelSearch],
  )

  const reset = useCallback(
    (nextLabel = '') => {
      const clean = nextLabel.trim()
      suppressedLabelRef.current = clean || null
      setSearchValue(nextLabel)
      rawReset('')
    },
    [rawReset],
  )

  return {
    searchValue,
    query,
    onSearchChange,
    markSelectedLabel,
    items,
    setItems,
    loading,
    error,
    reset,
  }
}
