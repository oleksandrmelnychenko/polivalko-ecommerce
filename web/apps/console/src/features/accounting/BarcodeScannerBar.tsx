import { Loader, TextInput } from '@mantine/core'
import { IconAlertCircle, IconBarcode, IconCheck } from '@tabler/icons-react'
import { useEffect, useRef, useState, type KeyboardEvent } from 'react'
import { read } from './api'
import './scanner.css'
export { computePriceDelta, computeSaleMargin, formatPriceInput, incrementLineQuantity, type PriceDeltaInfo } from './lib/scannerMath'

export type AccountingProductLookup = {
  id: string
  name: string
  sku: string
  barcode: string | null
  unit: string
  retailPrice: number | null
  lastPurchasePrice: number | null
  exactMatch: boolean
  warehouseStock?: number | null
  reservedStock?: number | null
}

export type ProductPriceMeta = {
  lastPurchasePrice: number | null
  retailPrice: number | null
  warehouseStock?: number | null
  reservedStock?: number | null
  unit?: string
}

export type StockScope = {
  orgId?: string | null
  storeId?: string | null
}

export type ScanOutcome = {
  summary?: string
  error?: string
}

function stockScopeQuery(scope?: StockScope): string {
  if (!scope?.orgId || !scope?.storeId) return ''
  return `&orgId=${encodeURIComponent(scope.orgId)}&storeId=${encodeURIComponent(scope.storeId)}`
}

export function searchAccountingProducts(search: string, signal?: AbortSignal, scope?: StockScope) {
  return read<AccountingProductLookup[]>('products?search=' + encodeURIComponent(search) + stockScopeQuery(scope), { signal })
}

export function fetchAccountingProductsByIds(ids: string[], signal?: AbortSignal, scope?: StockScope) {
  const unique = Array.from(new Set(ids.filter(Boolean)))
  if (!unique.length) {
    return Promise.resolve({
      response: new Response('[]', { status: 200 }),
      data: [] as AccountingProductLookup[],
    })
  }
  return read<AccountingProductLookup[]>('products?ids=' + encodeURIComponent(unique.join(',')) + stockScopeQuery(scope), { signal })
}

type Feedback = { tone: 'success' | 'error'; text: string }

type BarcodeScannerBarProps = {
  label?: string
  placeholder?: string
  disabled?: boolean
  stockScope?: StockScope
  onScanned: (product: AccountingProductLookup) => ScanOutcome
}

export function BarcodeScannerBar({
  label = 'Сканер штрихкоду / швидке додавання',
  placeholder = 'Скануйте штрихкод або введіть код + Enter…',
  disabled = false,
  stockScope,
  onScanned,
}: BarcodeScannerBarProps) {
  const [code, setCode] = useState('')
  const [pendingCount, setPendingCount] = useState(0)
  const [feedback, setFeedback] = useState<Feedback | null>(null)
  const inputRef = useRef<HTMLInputElement>(null)
  const onScannedRef = useRef(onScanned)
  const stockScopeRef = useRef(stockScope)
  const queueRef = useRef<Promise<void>>(Promise.resolve())
  const mountedRef = useRef(true)
  const clearTimerRef = useRef<number | null>(null)

  useEffect(() => {
    onScannedRef.current = onScanned
  }, [onScanned])

  useEffect(() => {
    stockScopeRef.current = stockScope
  }, [stockScope])

  useEffect(() => {
    mountedRef.current = true
    return () => {
      mountedRef.current = false
      if (clearTimerRef.current !== null) window.clearTimeout(clearTimerRef.current)
    }
  }, [])

  function showFeedback(next: Feedback) {
    if (!mountedRef.current) return
    setFeedback(next)
    if (clearTimerRef.current !== null) window.clearTimeout(clearTimerRef.current)
    clearTimerRef.current = window.setTimeout(() => {
      if (mountedRef.current) setFeedback(null)
    }, next.tone === 'error' ? 5000 : 3200)
  }

  function refocusInput() {
    window.requestAnimationFrame(() => {
      if (mountedRef.current && !disabled) {
        inputRef.current?.focus()
      }
    })
  }

  function handleKeyDown(event: KeyboardEvent<HTMLInputElement>) {
    if (event.key !== 'Enter') return
    event.preventDefault()
    event.stopPropagation()

    const trimmed = code.trim()
    if (!trimmed || disabled) return

    setCode('')
    refocusInput()

    queueRef.current = queueRef.current.then(async () => {
      if (!mountedRef.current) return
      setPendingCount((c) => c + 1)
      try {
        const res = await searchAccountingProducts(trimmed, undefined, stockScopeRef.current)
        if (!mountedRef.current) return
        if (!res.response.ok || !res.data) {
          showFeedback({ tone: 'error', text: `Не вдалося знайти «${trimmed}». Повторіть сканування.` })
          return
        }
        const matches = res.data.filter((item) => item.exactMatch)
        if (matches.length > 1) {
          showFeedback({ tone: 'error', text: `Код «${trimmed}» мають кілька товарів. Оберіть товар вручну.` })
          return
        }
        const exact = matches[0]
        if (!exact) {
          showFeedback({ tone: 'error', text: `Товар зі штрихкодом «${trimmed}» не знайдено` })
          return
        }
        const outcome = onScannedRef.current(exact)
        if (outcome.error) {
          showFeedback({ tone: 'error', text: outcome.error })
        } else if (outcome.summary) {
          showFeedback({ tone: 'success', text: outcome.summary })
        } else {
          showFeedback({ tone: 'success', text: exact.name })
        }
      } catch {
        if (mountedRef.current) {
          showFeedback({ tone: 'error', text: `Помилка зв’язку під час сканування «${trimmed}».` })
        }
      } finally {
        if (mountedRef.current) {
          setPendingCount((c) => Math.max(0, c - 1))
        }
      }
    })
  }

  return (
    <div className="scanner-bar">
      <div className="scanner-bar-head">
        <span className="scanner-bar-title">
          <IconBarcode size={15} />
          {label}
        </span>
        <span className="scanner-bar-hint">Enter — додати або +1</span>
      </div>
      <TextInput
        ref={inputRef}
        aria-label={label}
        placeholder={placeholder}
        leftSection={<IconBarcode size={16} />}
        rightSection={pendingCount > 0 ? <Loader size={14} /> : undefined}
        value={code}
        disabled={disabled}
        maxLength={160}
        autoComplete="off"
        onChange={(e) => setCode(e.currentTarget.value)}
        onKeyDown={handleKeyDown}
      />
      {feedback && (
        <div className="scanner-feedback" data-tone={feedback.tone} role="status" aria-live="polite">
          {feedback.tone === 'success' ? <IconCheck size={14} /> : <IconAlertCircle size={14} />}
          <span>{feedback.text}</span>
        </div>
      )}
    </div>
  )
}
