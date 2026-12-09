import { useDebouncedCallback } from '@mantine/hooks'
import { useCallback, useEffect, useRef, useState } from 'react'

/**
 * Synchronized debounced search state for URL-backed search inputs:
 * - Syncs local `text` whenever external `value` changes (URL navigation / reset)
 * - Cancels any pending debounced commit when external `value` changes
 * - `clear()` cancels pending debounce and commits `''` immediately (zero lag)
 * - `flush()` commits pending text immediately (for Enter or before changing dropdown/tab filters)
 * - `cancel()` aborts pending commit (for full filter reset)
 */
export function useDebouncedSearch(
  value: string,
  onCommit: (next: string) => void,
  delay = 300,
) {
  const [text, setText] = useState(value)
  const [seen, setSeen] = useState(value)
  const lastCommittedRef = useRef<{ raw: string; trimmed: string } | null>(null)
  const commitAndTrack = useCallback(
    (next: string) => {
      lastCommittedRef.current = { raw: next, trimmed: next.trim() }
      onCommit(next)
    },
    [onCommit],
  )
  const commit = useDebouncedCallback(commitAndTrack, delay)

  if (seen !== value) {
    setSeen(value)
    if (value !== text.trim()) {
      setText(value)
    }
  }

  useEffect(() => {
    const committed = lastCommittedRef.current
    if (committed && (value === committed.raw || value === committed.trimmed)) {
      lastCommittedRef.current = null
      return
    }
    lastCommittedRef.current = null
    commit.cancel()
  }, [commit, value])

  const changeText = useCallback(
    (next: string) => {
      setText(next)
      commit(next)
    },
    [commit],
  )

  const clear = useCallback(() => {
    commit.cancel()
    setText('')
    if (value !== '') {
      lastCommittedRef.current = { raw: '', trimmed: '' }
      onCommit('')
    }
  }, [commit, onCommit, value])

  const flush = useCallback(() => {
    commit.flush()
  }, [commit])

  const cancel = useCallback(() => {
    commit.cancel()
    setText('')
  }, [commit])

  return {
    text,
    changeText,
    clear,
    flush,
    cancel,
  }
}
