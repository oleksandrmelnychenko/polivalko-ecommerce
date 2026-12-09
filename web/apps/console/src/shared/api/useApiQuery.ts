import { useCallback, useEffect, useEffectEvent, useState, useSyncExternalStore } from 'react'
import type { Problem } from '@polivalko/shared/api/problem'

export type ApiResult<T> = { data?: T; error?: unknown; response: Response }

export type ApiQueryStatus = 'loading' | 'ready' | 'error' | 'forbidden'

type Settled<T> = {
  attempt: string | null
  key: string | null
  status: Exclude<ApiQueryStatus, 'loading'>
  data?: T
  problem?: Problem
}

type CacheEntry<T> = {
  data: T
  updatedAt: number
}

type InFlightEntry<T> = {
  promise: Promise<ApiResult<T>>
  controller: AbortController
  subscribers: number
}

const MAX_CACHE_ENTRIES = 150
const cache = new Map<string, CacheEntry<unknown>>()
const inFlight = new Map<string, InFlightEntry<unknown>>()
const cacheListeners = new Map<string, Set<() => void>>()
const noopUnsubscribe = () => {}

function notifyKey(key: string) {
  const listeners = cacheListeners.get(key)
  if (!listeners) return
  for (const listener of listeners) listener()
}

function writeCache<T>(key: string, data: T) {
  cache.delete(key)
  cache.set(key, { data, updatedAt: Date.now() })
  if (cache.size > MAX_CACHE_ENTRIES) {
    const oldest = cache.keys().next().value
    if (oldest !== undefined) cache.delete(oldest)
  }
  notifyKey(key)
}

function subscribeCache(key: string, listener: () => void): () => void {
  let set = cacheListeners.get(key)
  if (!set) {
    set = new Set()
    cacheListeners.set(key, set)
  }
  set.add(listener)
  return () => {
    set.delete(listener)
    if (set.size === 0) cacheListeners.delete(key)
  }
}

export function clearApiCache() {
  const keys = Array.from(cache.keys())
  cache.clear()
  for (const entry of inFlight.values()) entry.controller.abort()
  inFlight.clear()
  for (const key of keys) notifyKey(key)
}

export function invalidateApiCache(prefix?: string) {
  if (!prefix) {
    const keys = Array.from(cache.keys())
    cache.clear()
    for (const key of keys) notifyKey(key)
    return
  }
  const removed: string[] = []
  for (const key of cache.keys()) {
    if (key.startsWith(prefix)) {
      cache.delete(key)
      removed.push(key)
    }
  }
  for (const key of removed) notifyKey(key)
}

export type ApiQuery<T> = {
  status: ApiQueryStatus
  data: T | undefined
  problem: Problem | undefined
  isLoading: boolean
  isFetching: boolean
  reload: () => void
  setData: (data: T) => void
}

export type ApiQueryOptions = {
  enabled?: boolean
  keepPrevious?: boolean
  staleTime?: number
}

export function useApiQuery<T>(
  key: string,
  load: (signal: AbortSignal) => Promise<ApiResult<T>>,
  options: ApiQueryOptions = {},
): ApiQuery<T> {
  const enabled = options.enabled ?? true
  const keepPrevious = options.keepPrevious ?? false
  const staleTime = options.staleTime ?? 0
  const [reloadState, setReloadState] = useState<{ key: string; nonce: number }>({ key, nonce: 0 })
  const nonce = reloadState.key === key ? reloadState.nonce : 0
  const [state, setState] = useState<Settled<T>>({ attempt: null, key: null, status: 'ready' })
  const current = `${key}#${nonce}`
  const fetchData = useEffectEvent(load)

  const cachedEntry = useSyncExternalStore(
    useCallback((listener) => (staleTime > 0 ? subscribeCache(key, listener) : noopUnsubscribe), [key, staleTime]),
    useCallback(
      () => (staleTime > 0 ? (cache.get(key) as CacheEntry<T> | undefined) : undefined),
      [key, staleTime],
    ),
  )

  useEffect(() => {
    if (!enabled) return undefined

    let cancelled = false
    if (nonce === 0 && staleTime > 0) {
      const hit = cache.get(key) as CacheEntry<T> | undefined
      if (hit && Date.now() - hit.updatedAt < staleTime) {
        void Promise.resolve().then(() => {
          if (!cancelled) setState({ attempt: current, key, status: 'ready', data: hit.data })
        })
        return () => {
          cancelled = true
        }
      }
    }
    const shareInFlight = nonce === 0
    let entry: InFlightEntry<T> | undefined
    let controller: AbortController

    if (shareInFlight) {
      const existing = inFlight.get(key) as InFlightEntry<T> | undefined
      if (existing) {
        entry = existing
        existing.subscribers += 1
        controller = existing.controller
      } else {
        controller = new AbortController()
        const promise = fetchData(controller.signal)
        entry = { promise, controller, subscribers: 1 }
        inFlight.set(key, entry as InFlightEntry<unknown>)
        void promise.finally(() => {
          if (inFlight.get(key) === entry) inFlight.delete(key)
        })
      }
    } else {
      controller = new AbortController()
      entry = { promise: fetchData(controller.signal), controller, subscribers: 1 }
    }

    entry.promise
      .then(({ data, error, response }) => {
        if (cancelled || controller.signal.aborted) return
        if (response.ok) {
          if (staleTime > 0 || cache.has(key)) {
            writeCache(key, data)
          }
          setState({ attempt: current, key, status: 'ready', data })
          return
        }
        setState((previous) => ({
          attempt: current,
          key,
          status: response.status === 403 ? 'forbidden' : 'error',
          data: previous.key === key ? previous.data : undefined,
          problem: error as Problem | undefined,
        }))
      })
      .catch(() => {
        if (cancelled || controller.signal.aborted) return
        setState((previous) => ({ attempt: current, key, status: 'error', data: previous.key === key ? previous.data : undefined }))
      })

    return () => {
      cancelled = true
      if (shareInFlight && entry) {
        entry.subscribers -= 1
        if (entry.subscribers <= 0) {
          if (inFlight.get(key) === entry) inFlight.delete(key)
          controller.abort()
        }
      } else {
        controller.abort()
      }
    }
  }, [current, enabled, key, nonce, staleTime])

  const settled = state.attempt === current
  const placeholder = keepPrevious && enabled && !settled
  const cachedData = cachedEntry?.data
  const data =
    state.key === key
      ? (state.data !== undefined ? state.data : cachedData)
      : cachedData !== undefined
        ? cachedData
        : placeholder
          ? state.data
          : undefined
  const status: ApiQueryStatus = settled ? state.status : data !== undefined ? 'ready' : 'loading'
  const reload = useCallback(
    () => setReloadState((prev) => ({ key, nonce: prev.key === key ? prev.nonce + 1 : 1 })),
    [key],
  )
  const setData = useCallback(
    (next: T) => {
      if (staleTime > 0 || cache.has(key)) writeCache(key, next)
      setState((previous) => (previous.key === key ? { ...previous, status: 'ready', data: next } : previous))
    },
    [key, staleTime],
  )

  return {
    status,
    data,
    problem: settled ? state.problem : undefined,
    isLoading: status === 'loading',
    isFetching: enabled && !settled,
    reload,
    setData,
  }
}
