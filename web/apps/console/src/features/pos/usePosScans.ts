import { useCallback, useLayoutEffect, useRef, useState } from 'react'
import { resolvePosScan, type ScanReview } from './barcodeScanner'
import { lookupPosProducts, type PosLookupItem } from './posApi'

type Options = {
  saleId: string
  storeId: string | null
  orgId: string | null
  registerId: string | null
  onAdd: (item: PosLookupItem, quantity: number, code: string) => void
  onReview: () => void
}

// Each scan belongs to one checkout. Search text can change independently of outstanding scans.
export function usePosScans({ saleId, storeId, orgId, registerId, onAdd, onReview }: Options) {
  const requests = useRef(new Set<AbortController>())
  const [pending, setPending] = useState(0)
  const [reviews, setReviews] = useState<ScanReview<PosLookupItem>[]>([])

  useLayoutEffect(() => {
    const active = requests.current
    return () => {
      for (const request of active) request.abort()
      active.clear()
      setPending(0)
      setReviews([])
    }
  }, [saleId, storeId, orgId, registerId])

  const scan = useCallback(async (code: string) => {
    if (!code.trim()) return
    const controller = new AbortController()
    const { signal } = controller
    requests.current.add(controller)
    setPending(requests.current.size)
    const timeout = window.setTimeout(() => controller.abort('timeout'), 12000)
    try {
      const result = await resolvePosScan(code, async (term) => {
        const response = await lookupPosProducts(term, storeId, orgId, signal)
        return response.data
      })
      if (!requests.current.has(controller)) return
      if (result.kind === 'add') {
        onAdd(result.item, result.quantity, result.code)
      } else {
        setReviews(prev => [...prev, result])
        onReview()
      }
    } finally {
      window.clearTimeout(timeout)
      if (requests.current.delete(controller)) setPending(requests.current.size)
    }
  }, [onAdd, onReview, orgId, storeId])

  const review = reviews[0]
  const dismiss = useCallback(() => {
    setReviews(prev => prev.filter(item => item !== review))
  }, [review])
  return { scan, pending, review, reviewCount: reviews.length, dismiss }
}
