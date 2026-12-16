import { useEffect, useState } from 'react'
import { api } from '@/shared/api/client'

const uuid = /^[a-f0-9]{8}-(?:[a-f0-9]{4}-){3}[a-f0-9]{12}$/i

// Coalesce mounted rows across tables, including repeated products in the same order.
const pending = new Map<string, Promise<string | null>>()
const queue = new Map<string, (code: string | null) => void>()
const cache = new Map<string, { value: string | null; expires: number }>()

async function flush() {
  const entries = Array.from(queue)
  queue.clear()
  for (let offset = 0; offset < entries.length; offset += 100) {
    const batch = entries.slice(offset, offset + 100)
    const ids = batch.map(([id]) => id)
    const result = await api.GET('/api/v1/console/catalog/product-codes', {
      params: { query: { ids } },
    }).catch(() => null)
    for (const [id, resolve] of batch) {
      const value = result?.data?.[id] ?? null
      if (result?.data) {
        if (cache.size >= 2000) cache.delete(cache.keys().next().value!)
        cache.set(id, { value, expires: Date.now() + 60_000 })
      }
      pending.delete(id)
      resolve(value)
    }
  }
}

function lookup(id: string) {
  const hit = cache.get(id)
  if (hit && hit.expires > Date.now()) return Promise.resolve(hit.value)
  const current = pending.get(id)
  if (current) return current
  const request = new Promise<string | null>(resolve => {
    if (!queue.size) queueMicrotask(() => void flush())
    queue.set(id, resolve)
  })
  pending.set(id, request)
  return request
}

type CodeProps = { id?: string | null; code?: string | null }

export function ProductMeta({ id, code, sku }: CodeProps & { sku?: string | null }) {
  const value = useProductCode(id, code)
  return (
    <span className="staff-product-meta" translate="no">
      {value && <span className="staff-product-code">Код {value}</span>}
      {sku && sku !== value && <span>Арт. {sku}</span>}
    </span>
  )
}

export function ProductCodeValue({ id, code }: CodeProps) {
  const value = useProductCode(id, code)
  return <span translate="no">{value || '—'}</span>
}

export function ProductCode({ id, code }: CodeProps) {
  const value = useProductCode(id, code)
  return value ? <small translate="no" className="staff-product-code">Код {value}</small> : null
}

function useProductCode(id?: string | null, code?: string | null) {
  const ref = code && uuid.test(code) ? code : undefined
  const key = (id || ref)?.toLowerCase()
  const known = ref ? null : code
  const [row, setRow] = useState<{ key: string; value: string | null } | null>(null)
  useEffect(() => {
    if (known || !key || !uuid.test(key)) return
    let active = true
    void lookup(key).then(value => { if (active) setRow({ key, value }) })
    return () => { active = false }
  }, [key, known])
  return known || (row && row.key === key ? row.value : null)
}
