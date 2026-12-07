import { useDebouncedCallback } from '@mantine/hooks'
import { useCallback, useState } from 'react'

/**
 * Synchronized debounced search state for URL-backed search inputs:
 * - Syncs local `text` whenever external `value` changes (URL navigation / reset)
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
  const commit = useDebouncedCallback(onCommit, delay)

  if (seen !== value) {
    setSeen(value)
    if (value !== text.trim()) {
      setText(value)
    }
  }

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
