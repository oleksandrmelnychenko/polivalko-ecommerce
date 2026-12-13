type Pending<T> = {
  promise: Promise<T>
  controller: AbortController
  subscribers: number
}

// Normal subscribers share a key. Explicit reloads are independent, but still
// belong to the session and must be cancelled when its cache is cleared.
const pending = new Map<string | symbol, Pending<unknown>>()

export function cancelQueryRequests() {
  const requests = [...pending.values()]
  pending.clear()
  for (const entry of requests) entry.controller.abort()
}

export function acquireQuery<T>(key: string, load: (signal: AbortSignal) => Promise<T>, reload: boolean) {
  const id = reload ? Symbol(key) : key
  const existing = pending.get(id) as Pending<T> | undefined
  const controller = existing?.controller ?? new AbortController()
  const entry = existing ?? { controller, subscribers: 0, promise: load(controller.signal) }
  if (!existing) {
    pending.set(id, entry)
    const forget = () => {
      if (pending.get(id) === entry) pending.delete(id)
    }
    // A discarded finally() chain would reject a second time on a failed request.
    void entry.promise.then(forget, forget)
  }

  entry.subscribers++
  return {
    promise: entry.promise,
    signal: controller.signal,
    release() {
      if (--entry.subscribers === 0) {
        if (pending.get(id) === entry) pending.delete(id)
        controller.abort()
      }
    },
  }
}
