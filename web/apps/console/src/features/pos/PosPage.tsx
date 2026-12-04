import {
  ActionIcon,
  Alert,
  Button,
  Group,
  Modal,
  NumberInput,
  SegmentedControl,
  Select,
  Stack,
  Switch,
  Text,
  TextInput,
  Tooltip,
} from '@mantine/core'
import {
  IconBarcode,
  IconBuildingWarehouse,
  IconCash,
  IconCheck,
  IconCreditCard,
  IconExternalLink,
  IconFileInvoice,
  IconMinus,
  IconPackage,
  IconPlus,
  IconReceipt,
  IconRefresh,
  IconShoppingCart,
  IconTrash,
} from '@tabler/icons-react'
import { useCallback, useEffect, useMemo, useRef, useState } from 'react'
import { usePermissions } from '@/features/auth'
import { withCsrf } from '@/shared/api/csrf'
import { fieldErrors, problemMessage } from '@/shared/api/problem'
import { useApiQuery } from '@/shared/api/useApiQuery'
import { PermissionKeys } from '@/shared/auth/permissionKeys'
import { ConfirmDialog } from '@/shared/ui/ConfirmDialog'
import { DocumentLink } from '@/shared/ui/DocumentLink'
import { PageHeader } from '@/shared/ui/PageHeader'
import { PageState } from '@/shared/ui/PageState'
import { TableChip } from '@/shared/ui/TableChip'
import { notifyError, notifySuccess } from '@/shared/ui/notify'
import {
  FISCAL_REGISTERS_CHANGED_EVENT,
  closePosShift,
  createPosSale,
  getPosContext,
  getPosShift,
  lookupPosProducts,
  openPosShift,
  retryPosFiscalize,
  type PosLookupItem,
  type PosRegisterContext,
  type PosSaleResult,
  type PosShiftStatus,
} from './posApi'
import './pos.css'

type PaymentMode = 'cash' | 'card' | 'mixed'

type CartItem = {
  productId: string
  name: string
  sku: string
  barcode: string | null
  unit: string
  price: number
  quantity: number
  stock: number
  imageUrl: string | null
}

function roundMoney(value: number): number {
  return Math.round((value + Number.EPSILON) * 100) / 100
}

function roundQty(value: number): number {
  return Math.round((value + Number.EPSILON) * 1000) / 1000
}

function formatMoney(value: number): string {
  return new Intl.NumberFormat('uk-UA', {
    minimumFractionDigits: 2,
    maximumFractionDigits: 2,
  }).format(value)
}

function formatQty(value: number): string {
  return new Intl.NumberFormat('uk-UA', {
    minimumFractionDigits: 0,
    maximumFractionDigits: 3,
  }).format(value)
}

function newSaleId(): string {
  return crypto.randomUUID()
}

function shiftLabel(status: string | undefined): { text: string; tone: 'success' | 'warning' | 'neutral' } {
  switch (status) {
    case 'OPENED':
      return { text: 'Зміна відкрита', tone: 'success' }
    case 'OPENING':
    case 'CREATED':
      return { text: 'Відкривається…', tone: 'warning' }
    case 'CLOSING':
      return { text: 'Закривається…', tone: 'warning' }
    case 'CLOSED':
      return { text: 'Зміна закрита', tone: 'neutral' }
    default:
      return { text: 'Стан невідомий', tone: 'neutral' }
  }
}

export function PosPage() {
  const { can } = usePermissions()
  const canSell =
    can(PermissionKeys.Accounting.Edit) &&
    can(PermissionKeys.Accounting.Post) &&
    can(PermissionKeys.Accounting.Pay)
  const canManageShift = can(PermissionKeys.Accounting.Pay)

  const contextQuery = useApiQuery('pos-context', () => getPosContext())
  const { reload: reloadContext } = contextQuery

  const [selectedRegisterId, setSelectedRegisterId] = useState<string | null>(null)
  const [selectedStoreId, setSelectedStoreId] = useState<string | null>(null)
  const [shiftState, setShiftState] = useState<{
    registerId: string | null
    data: PosShiftStatus | null
    error: string
  }>({ registerId: null, data: null, error: '' })
  const [shiftReloadNonce, setShiftReloadNonce] = useState(0)
  const [shiftBusy, setShiftBusy] = useState(false)
  const [confirmCloseShift, setConfirmCloseShift] = useState(false)

  const [query, setQuery] = useState('')
  const [lookupResults, setLookupResults] = useState<PosLookupItem[]>([])
  const [lookupOpen, setLookupOpen] = useState(false)
  const [lookupLoading, setLookupLoading] = useState(false)
  const [highlightedIdx, setHighlightedIdx] = useState(0)

  const [cart, setCart] = useState<CartItem[]>([])
  const [saleId, setSaleId] = useState<string>(() => newSaleId())
  const [paymentMode, setPaymentMode] = useState<PaymentMode>('cash')
  const [cashTendered, setCashTendered] = useState<number | ''>('')
  const [mixedCash, setMixedCash] = useState<number>(0)
  const [issueFiscalReceipt, setIssueFiscalReceipt] = useState(true)
  const [submitting, setSubmitting] = useState(false)
  const [submitError, setSubmitError] = useState('')

  const [completedSale, setCompletedSale] = useState<{ result: PosSaleResult; changeDue: number } | null>(null)
  const [retryingFiscal, setRetryingFiscal] = useState(false)

  const scannerRef = useRef<HTMLInputElement>(null)
  const scannerWrapRef = useRef<HTMLDivElement>(null)

  // Listen to Header PRRO changes.
  useEffect(() => {
    const onRegistersChanged = () => reloadContext()
    window.addEventListener(FISCAL_REGISTERS_CHANGED_EVENT, onRegistersChanged)
    return () => window.removeEventListener(FISCAL_REGISTERS_CHANGED_EVENT, onRegistersChanged)
  }, [reloadContext])

  const context = contextQuery.data

  const activeRegisters = useMemo<PosRegisterContext[]>(
    () => (context?.registers ?? []).filter((r) => r.activeInPos && r.enabled),
    [context?.registers],
  )

  const selectableRegisters = useMemo<PosRegisterContext[]>(() => {
    if (activeRegisters.length > 0) return activeRegisters
    return (context?.registers ?? []).filter((r) => r.enabled)
  }, [activeRegisters, context?.registers])

  // Sync selected register with active POS registers from Header.
  const effectiveRegister = useMemo<PosRegisterContext | null>(() => {
    if (selectableRegisters.length === 0) return null
    if (selectedRegisterId) {
      const found = selectableRegisters.find((r) => r.id === selectedRegisterId)
      if (found) return found
    }
    return selectableRegisters[0]
  }, [selectableRegisters, selectedRegisterId])

  const effectiveStoreId = selectedStoreId ?? context?.defaultStoreId ?? context?.stores[0]?.id ?? null

  // Fetch Checkbox shift status whenever selected register changes.
  const activeShiftRegisterId = effectiveRegister?.enabled ? effectiveRegister.id : null

  const refreshShift = useCallback(() => {
    setShiftReloadNonce((n) => n + 1)
  }, [])

  useEffect(() => {
    if (!activeShiftRegisterId) return
    let cancelled = false
    const registerId = activeShiftRegisterId
    void getPosShift(registerId)
      .then((res) => {
        if (cancelled) return
        if (res.data) {
          setShiftState({ registerId, data: res.data, error: '' })
        } else {
          setShiftState({
            registerId,
            data: null,
            error: problemMessage(res.error, 'Не вдалося перевірити стан зміни Checkbox.'),
          })
        }
      })
      .catch(() => {
        if (cancelled) return
        setShiftState({ registerId, data: null, error: 'Немає зв’язку з Checkbox.' })
      })
    return () => {
      cancelled = true
    }
  }, [activeShiftRegisterId, shiftReloadNonce])

  const shift = activeShiftRegisterId && shiftState.registerId === activeShiftRegisterId ? shiftState.data : null
  const shiftError = activeShiftRegisterId && shiftState.registerId === activeShiftRegisterId ? shiftState.error : ''
  const shiftLoading = !!activeShiftRegisterId && shiftState.registerId !== activeShiftRegisterId

  // Autofocus scanner input on mount.
  useEffect(() => {
    if (contextQuery.status === 'ready') {
      scannerRef.current?.focus()
    }
  }, [contextQuery.status])

  // Close lookup dropdown on outside click.
  useEffect(() => {
    const onPointerDown = (event: MouseEvent) => {
      if (scannerWrapRef.current && !scannerWrapRef.current.contains(event.target as Node)) {
        setLookupOpen(false)
      }
    }
    document.addEventListener('mousedown', onPointerDown)
    return () => document.removeEventListener('mousedown', onPointerDown)
  }, [])

  // Debounced live product search.
  useEffect(() => {
    const trimmed = query.trim()
    if (!trimmed) return

    const controller = new AbortController()
    const timer = window.setTimeout(async () => {
      setLookupLoading(true)
      try {
        const res = await lookupPosProducts(trimmed, effectiveStoreId, effectiveRegister?.orgId ?? null, controller.signal)
        if (!controller.signal.aborted && res.data) {
          setLookupResults(res.data)
          setHighlightedIdx(0)
          setLookupOpen(true)
        }
      } catch {
        // Ignore aborted requests.
      } finally {
        if (!controller.signal.aborted) setLookupLoading(false)
      }
    }, 140)

    return () => {
      window.clearTimeout(timer)
      controller.abort()
    }
  }, [query, effectiveStoreId, effectiveRegister?.orgId])

  const addItemToCart = useCallback((item: PosLookupItem) => {
    setSubmitError('')
    setCart((prev) => {
      const idx = prev.findIndex((c) => c.productId === item.id)
      if (idx >= 0) {
        const next = [...prev]
        next[idx] = { ...next[idx], quantity: roundQty(next[idx].quantity + 1), stock: item.stock }
        return next
      }
      return [
        ...prev,
        {
          productId: item.id,
          name: item.name,
          sku: item.sku,
          barcode: item.barcode,
          unit: item.unit || 'шт',
          price: item.price,
          quantity: 1,
          stock: item.stock,
          imageUrl: item.imageUrl,
        },
      ]
    })
    setQuery('')
    setLookupResults([])
    setLookupOpen(false)
    scannerRef.current?.focus()
  }, [])

  const handleScannerEnter = async () => {
    const trimmed = query.trim()
    if (!trimmed) return

    // Check current results first for instant barcode scan.
    const exactLocal = lookupResults.find((item) => item.exactMatch)
    if (exactLocal) {
      addItemToCart(exactLocal)
      return
    }

    // Immediate lookup (scanner often fires Enter before debounce settles).
    setLookupLoading(true)
    try {
      const res = await lookupPosProducts(trimmed, effectiveStoreId, effectiveRegister?.orgId ?? null)
      const items = res.data ?? []
      const exact = items.find((item) => item.exactMatch)
      if (exact) {
        addItemToCart(exact)
        return
      }
      if (items.length === 1) {
        addItemToCart(items[0])
        return
      }
      if (items.length > 0 && lookupOpen && highlightedIdx < items.length) {
        addItemToCart(items[highlightedIdx])
        return
      }
      setLookupResults(items)
      setLookupOpen(true)
      if (items.length === 0) {
        notifyError(`Товар за запитом «${trimmed}» не знайдено.`)
      }
    } finally {
      setLookupLoading(false)
    }
  }

  const updateCartQty = (productId: string, nextQty: number) => {
    if (!Number.isFinite(nextQty) || nextQty <= 0) return
    setCart((prev) =>
      prev.map((item) => (item.productId === productId ? { ...item, quantity: roundQty(nextQty) } : item)),
    )
  }

  const updateCartPrice = (productId: string, nextPrice: number) => {
    if (!Number.isFinite(nextPrice) || nextPrice < 0) return
    setCart((prev) =>
      prev.map((item) => (item.productId === productId ? { ...item, price: roundMoney(nextPrice) } : item)),
    )
  }

  const removeCartItem = (productId: string) => {
    setCart((prev) => prev.filter((item) => item.productId !== productId))
  }

  const grandTotal = useMemo(
    () => roundMoney(cart.reduce((sum, item) => sum + roundMoney(item.quantity * item.price), 0)),
    [cart],
  )

  const cashAmount = useMemo(() => {
    if (paymentMode === 'cash') return grandTotal
    if (paymentMode === 'card') return 0
    return Math.min(grandTotal, Math.max(0, roundMoney(mixedCash)))
  }, [paymentMode, grandTotal, mixedCash])

  const cardAmount = useMemo(() => {
    if (paymentMode === 'card') return grandTotal
    if (paymentMode === 'cash') return 0
    return roundMoney(Math.max(0, grandTotal - cashAmount))
  }, [paymentMode, grandTotal, cashAmount])

  const tenderedNumeric = typeof cashTendered === 'number' && Number.isFinite(cashTendered) ? cashTendered : grandTotal
  const changeDue = paymentMode === 'cash' ? roundMoney(tenderedNumeric - grandTotal) : 0
  const isCashShort = paymentMode === 'cash' && cashTendered !== '' && tenderedNumeric < grandTotal

  const missingCashAccount = cashAmount > 0 && !!effectiveRegister && !effectiveRegister.cashAccountId
  const missingBankAccount = cardAmount > 0 && !!effectiveRegister && !effectiveRegister.bankAccountId
  const canCheckout =
    canSell &&
    cart.length > 0 &&
    cart.every((item) => item.price > 0 && item.quantity > 0) &&
    grandTotal > 0 &&
    !!effectiveStoreId &&
    (!issueFiscalReceipt || !!effectiveRegister) &&
    !isCashShort &&
    !missingCashAccount &&
    !missingBankAccount &&
    !submitting

  const handleCheckout = useCallback(async () => {
    if (!canCheckout || !effectiveStoreId) return
    setSubmitting(true)
    setSubmitError('')

    try {
      const result = await withCsrf((headers) =>
        createPosSale(headers, {
          id: saleId,
          registerId: effectiveRegister?.id ?? null,
          orgId: effectiveRegister?.orgId ?? context?.defaultStockOrgId ?? null,
          storeId: effectiveStoreId,
          lines: cart.map((item) => ({
            productId: item.productId,
            quantity: item.quantity,
            price: item.price,
          })),
          cashAmount,
          cardAmount,
          issueFiscalReceipt: issueFiscalReceipt && !!effectiveRegister,
          cashAccountId: cashAmount > 0 ? effectiveRegister?.cashAccountId ?? null : null,
          bankAccountId: cardAmount > 0 ? effectiveRegister?.bankAccountId ?? null : null,
        }),
      )

      if (!result.data) {
        const msg =
          Object.values(fieldErrors(result.error)).join(' ') ||
          problemMessage(result.error, 'Не вдалося провести продаж.')
        setSubmitError(msg)
        notifyError(msg)
        return
      }

      const sale = result.data
      setCompletedSale({ result: sale, changeDue: paymentMode === 'cash' ? Math.max(0, changeDue) : 0 })
      if (sale.fiscalReceipt?.fiscalCode) {
        notifySuccess(`Продаж ${sale.number} проведено · Чек ${sale.fiscalReceipt.fiscalCode}`)
      } else if (sale.fiscalError) {
        notifyError(`Продаж ${sale.number} збережено, але Checkbox повернув помилку.`)
      } else {
        notifySuccess(`Продаж ${sale.number} проведено.`)
      }
      if (effectiveRegister && sale.fiscalReceipt) {
        refreshShift()
      }
    } catch {
      const msg = 'Немає зв’язку із сервером. Спробуйте повторити — продаж захищено від дублювання.'
      setSubmitError(msg)
      notifyError(msg)
    } finally {
      setSubmitting(false)
    }
  }, [
    canCheckout,
    effectiveStoreId,
    saleId,
    effectiveRegister,
    context?.defaultStockOrgId,
    cart,
    cashAmount,
    cardAmount,
    issueFiscalReceipt,
    paymentMode,
    changeDue,
    refreshShift,
  ])

  const startNewSale = useCallback(() => {
    setCompletedSale(null)
    setCart([])
    setSaleId(newSaleId())
    setCashTendered('')
    setMixedCash(0)
    setSubmitError('')
    setQuery('')
    window.setTimeout(() => scannerRef.current?.focus(), 40)
  }, [])

  // Keyboard shortcuts: F9 to checkout, Enter on completed modal for new sale.
  useEffect(() => {
    const onKeyDown = (event: KeyboardEvent) => {
      if (event.key === 'F9') {
        event.preventDefault()
        if (!completedSale && canCheckout) {
          void handleCheckout()
        }
      } else if (event.key === 'Enter' && completedSale && !retryingFiscal) {
        const target = event.target as HTMLElement | null
        if (target?.tagName !== 'A' && target?.tagName !== 'BUTTON') {
          event.preventDefault()
          startNewSale()
        }
      }
    }
    window.addEventListener('keydown', onKeyDown)
    return () => window.removeEventListener('keydown', onKeyDown)
  }, [completedSale, canCheckout, handleCheckout, retryingFiscal, startNewSale])

  const handleRetryFiscal = async () => {
    if (!completedSale || retryingFiscal) return
    setRetryingFiscal(true)
    try {
      const res = await withCsrf((headers) => retryPosFiscalize(headers, completedSale.result.documentId))
      if (res.data) {
        setCompletedSale({ ...completedSale, result: res.data })
        if (res.data.fiscalReceipt?.fiscalCode) {
          notifySuccess(`Фіскальний чек видано: ${res.data.fiscalReceipt.fiscalCode}`)
        } else if (res.data.fiscalError) {
          notifyError(res.data.fiscalError)
        }
      } else {
        notifyError(problemMessage(res.error, 'Не вдалося повторити фіскалізацію.'))
      }
    } finally {
      setRetryingFiscal(false)
    }
  }

  const handleOpenShift = async () => {
    if (!effectiveRegister || shiftBusy) return
    setShiftBusy(true)
    try {
      const res = await withCsrf((headers) => openPosShift(headers, effectiveRegister.id))
      if (res.data) {
        setShiftState({ registerId: effectiveRegister.id, data: res.data, error: '' })
        notifySuccess(`Зміну відкрито (${effectiveRegister.label}).`)
      } else {
        const msg = problemMessage(res.error, 'Не вдалося відкрити зміну Checkbox.')
        setShiftState((prev) => ({ registerId: effectiveRegister.id, data: prev.data, error: msg }))
        notifyError(msg)
      }
    } finally {
      setShiftBusy(false)
    }
  }

  const handleCloseShift = async () => {
    if (!effectiveRegister || shiftBusy) return
    setConfirmCloseShift(false)
    setShiftBusy(true)
    try {
      const res = await withCsrf((headers) => closePosShift(headers, effectiveRegister.id))
      if (res.data) {
        setShiftState({ registerId: effectiveRegister.id, data: res.data, error: '' })
        notifySuccess(`Зміну закрито (Z-звіт сформовано · ${effectiveRegister.label}).`)
      } else {
        const msg = problemMessage(res.error, 'Не вдалося закрити зміну Checkbox.')
        setShiftState((prev) => ({ registerId: effectiveRegister.id, data: prev.data, error: msg }))
        notifyError(msg)
      }
    } finally {
      setShiftBusy(false)
    }
  }

  const shiftBadge = shiftLabel(shift?.status)

  return (
    <>
      <PageHeader
        title="Каса (POS)"
        heading="Каса (POS)"
        actions={
          context && context.stores.length > 0 ? (
            <Group gap="xs">
              <IconBuildingWarehouse size={16} />
              <Select
                size="xs"
                w={210}
                aria-label="Склад відвантаження"
                value={effectiveStoreId}
                onChange={(value) => setSelectedStoreId(value)}
                data={context.stores.map((s) => ({ value: s.id, label: s.title }))}
                allowDeselect={false}
              />
            </Group>
          ) : null
        }
      />

      {contextQuery.status !== 'ready' || !context ? (
        <PageState kind={contextQuery.status === 'ready' ? 'empty' : contextQuery.status} onRetry={reloadContext} />
      ) : (
        <div className="pos-workspace">
          {/* Left column: Scanner + Cart */}
          <div className="pos-left-col">
            <section className="pos-card">
              <div className="pos-card-head">
                <h2 className="pos-card-title">
                  <IconBarcode size={18} />
                  Сканер штрихкоду / пошук товару
                </h2>
                <Text size="xs" c="dimmed">
                  Скануйте штрихкод або введіть назву / артикул і натисніть Enter
                </Text>
              </div>

              <div className="pos-scanner-box" ref={scannerWrapRef}>
                <TextInput
                  ref={scannerRef}
                  size="md"
                  placeholder="Штрихкод, артикул або назва товару…"
                  leftSection={<IconBarcode size={18} />}
                  rightSection={
                    query ? (
                      <ActionIcon
                        variant="subtle"
                        color="gray"
                        size="sm"
                        aria-label="Очистити пошук"
                        onClick={() => {
                          setQuery('')
                          setLookupResults([])
                          setLookupOpen(false)
                          scannerRef.current?.focus()
                        }}
                      >
                        ×
                      </ActionIcon>
                    ) : null
                  }
                  value={query}
                  onChange={(e) => {
                    const next = e.currentTarget.value
                    setQuery(next)
                    if (!next.trim()) {
                      setLookupResults([])
                      setLookupOpen(false)
                      setLookupLoading(false)
                    }
                  }}
                  onFocus={() => {
                    if (lookupResults.length > 0) setLookupOpen(true)
                  }}
                  onKeyDown={(e) => {
                    if (e.key === 'ArrowDown' && lookupOpen && lookupResults.length > 0) {
                      e.preventDefault()
                      setHighlightedIdx((prev) => (prev + 1) % lookupResults.length)
                    } else if (e.key === 'ArrowUp' && lookupOpen && lookupResults.length > 0) {
                      e.preventDefault()
                      setHighlightedIdx((prev) => (prev - 1 + lookupResults.length) % lookupResults.length)
                    } else if (e.key === 'Escape') {
                      setLookupOpen(false)
                    } else if (e.key === 'Enter') {
                      e.preventDefault()
                      void handleScannerEnter()
                    }
                  }}
                />

                {lookupOpen && (lookupLoading || lookupResults.length > 0) ? (
                  <div className="pos-lookup-dropdown" role="listbox" aria-label="Результати пошуку товарів">
                    {lookupLoading && lookupResults.length === 0 ? (
                      <Text size="xs" c="dimmed" p="sm">
                        Пошук товарів…
                      </Text>
                    ) : (
                      lookupResults.map((item, idx) => (
                        <button
                          key={item.id}
                          type="button"
                          role="option"
                          aria-selected={idx === highlightedIdx}
                          data-active={idx === highlightedIdx}
                          className="pos-lookup-row"
                          onMouseEnter={() => setHighlightedIdx(idx)}
                          onClick={() => addItemToCart(item)}
                        >
                          {item.imageUrl ? (
                            <img src={item.imageUrl} alt="" className="pos-lookup-thumb" />
                          ) : (
                            <div className="pos-lookup-thumb">
                              <IconPackage size={18} />
                            </div>
                          )}
                          <div style={{ minWidth: 0 }}>
                            <div className="pos-lookup-name">{item.name}</div>
                            <div className="pos-lookup-meta">
                              <span>Арт: {item.sku}</span>
                              {item.barcode ? <span>ШК: {item.barcode}</span> : null}
                            </div>
                          </div>
                          <div className="pos-lookup-right">
                            <div className="pos-lookup-price">{formatMoney(item.price)} ₴</div>
                            <div className="pos-lookup-stock" data-empty={item.stock <= 0}>
                              Залишок: {formatQty(item.stock)} {item.unit}
                            </div>
                          </div>
                        </button>
                      ))
                    )}
                  </div>
                ) : null}
              </div>
            </section>

            <section className="pos-card">
              <div className="pos-card-head">
                <h2 className="pos-card-title">
                  <IconShoppingCart size={18} />
                  Кошик ({cart.length})
                </h2>
                {cart.length > 0 ? (
                  <Button
                    size="compact-xs"
                    variant="subtle"
                    color="red"
                    leftSection={<IconTrash size={14} />}
                    onClick={() => {
                      setCart([])
                      setSubmitError('')
                      scannerRef.current?.focus()
                    }}
                  >
                    Очистити
                  </Button>
                ) : null}
              </div>

              {cart.length === 0 ? (
                <div className="pos-cart-empty">
                  <IconBarcode size={36} stroke={1.4} />
                  <strong>Кошик порожній</strong>
                  <Text size="sm" c="dimmed" mt={4}>
                    Відскануйте штрихкод товару або оберіть його через пошук вище.
                  </Text>
                </div>
              ) : (
                <>
                  <div className="pos-cart-list">
                    {cart.map((item) => {
                      const lineTotal = roundMoney(item.quantity * item.price)
                      const exceedsStock = item.quantity > item.stock
                      return (
                        <div key={item.productId} className="pos-cart-row">
                          <div style={{ minWidth: 0 }}>
                            <div className="pos-cart-item-title">{item.name}</div>
                            <div className="pos-cart-item-sub">
                              Арт: {item.sku}
                              {item.barcode ? ` · ШК: ${item.barcode}` : ''}
                              {' · '}
                              <span className={exceedsStock ? 'pos-cart-item-warn' : undefined}>
                                Залишок: {formatQty(item.stock)} {item.unit}
                              </span>
                            </div>
                          </div>

                          <div className="pos-qty-stepper">
                            <ActionIcon
                              size="sm"
                              variant="default"
                              aria-label={`Зменшити кількість ${item.name}`}
                              onClick={() =>
                                item.quantity <= 1
                                  ? removeCartItem(item.productId)
                                  : updateCartQty(item.productId, roundQty(item.quantity - 1))
                              }
                            >
                              <IconMinus size={13} />
                            </ActionIcon>
                            <NumberInput
                              size="xs"
                              hideControls
                              min={0.001}
                              decimalScale={3}
                              value={item.quantity}
                              onChange={(val) => {
                                if (typeof val === 'number') updateCartQty(item.productId, val)
                              }}
                              className="pos-qty-input"
                              aria-label={`Кількість ${item.name}`}
                            />
                            <ActionIcon
                              size="sm"
                              variant="default"
                              aria-label={`Збільшити кількість ${item.name}`}
                              onClick={() => updateCartQty(item.productId, roundQty(item.quantity + 1))}
                            >
                              <IconPlus size={13} />
                            </ActionIcon>
                          </div>

                          <NumberInput
                            size="xs"
                            hideControls
                            min={0.01}
                            decimalScale={2}
                            fixedDecimalScale
                            suffix=" ₴"
                            value={item.price}
                            onChange={(val) => {
                              if (typeof val === 'number') updateCartPrice(item.productId, val)
                            }}
                            className="pos-price-input"
                            aria-label={`Ціна ${item.name}`}
                          />

                          <div className="pos-line-sum">{formatMoney(lineTotal)} ₴</div>

                          <ActionIcon
                            size="sm"
                            variant="subtle"
                            color="red"
                            aria-label={`Прибрати ${item.name}`}
                            onClick={() => removeCartItem(item.productId)}
                          >
                            <IconTrash size={15} />
                          </ActionIcon>
                        </div>
                      )
                    })}
                  </div>

                  <div className="pos-cart-footer">
                    <div>
                      <div className="pos-cart-total-label">Разом до сплати</div>
                      <Text size="xs" c="dimmed">
                        Позицій: {cart.length} · Покупець: {context.walkInPartnerTitle}
                      </Text>
                    </div>
                    <div className="pos-cart-total-value">{formatMoney(grandTotal)} ₴</div>
                  </div>
                </>
              )}
            </section>
          </div>

          {/* Right column: Active PRRO + Shift + Payment */}
          <div className="pos-right-col">
            <section className="pos-card">
              <div className="pos-card-head">
                <h2 className="pos-card-title">
                  <IconReceipt size={18} />
                  Активний ПРРО (Checkbox)
                </h2>
                {effectiveRegister ? (
                  <TableChip
                    dot
                    tone={activeRegisters.some((r) => r.id === effectiveRegister.id) ? 'success' : 'warning'}
                    value={activeRegisters.some((r) => r.id === effectiveRegister.id) ? 'Активний' : 'Резерв'}
                  />
                ) : (
                  <TableChip tone="neutral" value="Не обрано" />
                )}
              </div>

              {selectableRegisters.length === 0 ? (
                <Alert color="yellow" variant="light" p="xs">
                  <Text size="xs">
                    Немає активного ПРРО. Увімкніть потрібний ФОП у перемикачі ПРРО у верхній панелі або зніміть прапорець фіскального чека.
                  </Text>
                </Alert>
              ) : (
                <>
                  {selectableRegisters.length > 1 ? (
                    <SegmentedControl
                      fullWidth
                      size="xs"
                      value={effectiveRegister?.id ?? ''}
                      onChange={(value) => setSelectedRegisterId(value)}
                      data={selectableRegisters.map((r) => ({
                        value: r.id,
                        label: r.label,
                      }))}
                    />
                  ) : null}

                  {effectiveRegister ? (
                    <>
                      <div className="pos-prro-meta">
                        <div className="pos-prro-meta-item">
                          <span>ФОП / Організація</span>
                          <strong title={effectiveRegister.organization ?? 'Не прив’язано'}>
                            {effectiveRegister.organization ?? 'Не прив’язано'}
                          </strong>
                        </div>
                        <div className="pos-prro-meta-item">
                          <span>Фіскальний номер</span>
                          <strong>{effectiveRegister.fiscalNumber ?? '—'}</strong>
                        </div>
                        <div className="pos-prro-meta-item">
                          <span>Готівкова каса</span>
                          <strong title={effectiveRegister.cashAccountTitle ?? 'Не налаштовано'}>
                            {effectiveRegister.cashAccountTitle ?? 'Не налаштовано'}
                          </strong>
                        </div>
                        <div className="pos-prro-meta-item">
                          <span>Рахунок (картка)</span>
                          <strong title={effectiveRegister.bankAccountTitle ?? 'Не налаштовано'}>
                            {effectiveRegister.bankAccountTitle ?? 'Не налаштовано'}
                          </strong>
                        </div>
                      </div>

                      <div className="pos-shift-bar">
                        <Group gap={6}>
                          <TableChip dot tone={shiftBadge.tone} value={shiftLoading ? 'Перевірка…' : shiftBadge.text} />
                          <Tooltip label="Оновити стан зміни">
                            <ActionIcon
                              size="sm"
                              variant="subtle"
                              color="gray"
                              loading={shiftLoading}
                              aria-label="Оновити стан зміни"
                              onClick={() => refreshShift()}
                            >
                              <IconRefresh size={14} />
                            </ActionIcon>
                          </Tooltip>
                        </Group>

                        {canManageShift ? (
                          shift?.status === 'OPENED' ? (
                            <Button
                              size="compact-xs"
                              variant="light"
                              color="orange"
                              loading={shiftBusy}
                              onClick={() => setConfirmCloseShift(true)}
                            >
                              Закрити зміну (Z-звіт)
                            </Button>
                          ) : (
                            <Button
                              size="compact-xs"
                              variant="light"
                              color="teal"
                              loading={shiftBusy}
                              onClick={() => void handleOpenShift()}
                            >
                              Відкрити зміну
                            </Button>
                          )
                        ) : null}
                      </div>

                      {shiftError ? (
                        <Alert color="red" variant="light" mt="xs" p="xs">
                          <Text size="xs">{shiftError}</Text>
                        </Alert>
                      ) : null}
                    </>
                  ) : null}
                </>
              )}
            </section>

            <section className="pos-card">
              <div className="pos-card-head">
                <h2 className="pos-card-title">
                  {paymentMode === 'card' ? <IconCreditCard size={18} /> : <IconCash size={18} />}
                  Оплата
                </h2>
                <Text size="sm" fw={700} style={{ fontVariantNumeric: 'tabular-nums' }}>
                  {formatMoney(grandTotal)} ₴
                </Text>
              </div>

              <Stack gap="sm">
                <SegmentedControl
                  fullWidth
                  value={paymentMode}
                  onChange={(value) => {
                    const next = value as PaymentMode
                    setPaymentMode(next)
                    if (next === 'mixed') {
                      setMixedCash(roundMoney(grandTotal / 2))
                    }
                  }}
                  data={[
                    { value: 'cash', label: 'Готівка' },
                    { value: 'card', label: 'Картка' },
                    { value: 'mixed', label: 'Змішана' },
                  ]}
                />

                {paymentMode === 'cash' ? (
                  <div>
                    <NumberInput
                      label="Отримано готівкою"
                      placeholder={formatMoney(grandTotal)}
                      min={0}
                      decimalScale={2}
                      suffix=" ₴"
                      value={cashTendered}
                      onChange={(val) => setCashTendered(typeof val === 'number' ? val : '')}
                    />
                    <div className="pos-quick-bills">
                      <Button size="compact-xs" variant="default" onClick={() => setCashTendered(grandTotal)}>
                        Точно
                      </Button>
                      {[100, 200, 500, 1000].map((bill) => (
                        <Button key={bill} size="compact-xs" variant="default" onClick={() => setCashTendered(bill)}>
                          {bill} ₴
                        </Button>
                      ))}
                    </div>
                    <div className="pos-change-box" data-short={isCashShort}>
                      <span>{isCashShort ? 'Не вистачає' : 'Решта'}</span>
                      <span className="pos-change-value">
                        {formatMoney(Math.abs(changeDue))} ₴
                      </span>
                    </div>
                  </div>
                ) : null}

                {paymentMode === 'mixed' ? (
                  <Group grow align="flex-start">
                    <NumberInput
                      label="Готівка"
                      min={0}
                      max={grandTotal}
                      decimalScale={2}
                      fixedDecimalScale
                      suffix=" ₴"
                      value={cashAmount}
                      onChange={(val) => {
                        const num = val === '' ? 0 : typeof val === 'number' ? val : null
                        if (num !== null) setMixedCash(Math.min(grandTotal, Math.max(0, roundMoney(num))))
                      }}
                    />
                    <NumberInput
                      label="Картка"
                      min={0}
                      max={grandTotal}
                      decimalScale={2}
                      fixedDecimalScale
                      suffix=" ₴"
                      value={cardAmount}
                      onChange={(val) => {
                        const num = val === '' ? 0 : typeof val === 'number' ? val : null
                        if (num !== null) {
                          const nextCard = Math.min(grandTotal, Math.max(0, roundMoney(num)))
                          setMixedCash(roundMoney(Math.max(0, grandTotal - nextCard)))
                        }
                      }}
                    />
                  </Group>
                ) : null}

                {missingCashAccount ? (
                  <Alert color="red" variant="light" p="xs">
                    <Text size="xs">
                      Для ФОП «{effectiveRegister?.organization}» не створено готівкову касу. Додайте її в «Каси й рахунки».
                    </Text>
                  </Alert>
                ) : null}

                {missingBankAccount ? (
                  <Alert color="red" variant="light" p="xs">
                    <Text size="xs">
                      Для ФОП «{effectiveRegister?.organization}» не створено банківський рахунок. Додайте його в «Каси й рахунки».
                    </Text>
                  </Alert>
                ) : null}

                <Switch
                  checked={issueFiscalReceipt}
                  onChange={(e) => setIssueFiscalReceipt(e.currentTarget.checked)}
                  label="Видати фіскальний чек Checkbox"
                  disabled={!effectiveRegister}
                />

                {submitError ? (
                  <Alert color="red" variant="light" p="xs">
                    <Text size="xs">{submitError}</Text>
                  </Alert>
                ) : null}

                {!canSell ? (
                  <Alert color="yellow" variant="light" p="xs">
                    <Text size="xs">
                      У вас немає повних прав на проведення продажів і оплат.
                    </Text>
                  </Alert>
                ) : null}

                <Button
                  fullWidth
                  size="md"
                  className="pos-submit-btn"
                  leftSection={<IconCheck size={18} />}
                  loading={submitting}
                  disabled={!canCheckout}
                  onClick={() => void handleCheckout()}
                >
                  Провести продаж (F9)
                </Button>
              </Stack>
            </section>
          </div>
        </div>
      )}

      {/* Completed Sale Modal */}
      <Modal
        opened={!!completedSale}
        onClose={startNewSale}
        title={
          <Group gap="xs">
            <IconCheck size={18} color="var(--mantine-color-teal-6)" />
            <Text fw={700}>Продаж проведено · {completedSale?.result.number}</Text>
          </Group>
        }
        size="md"
        radius="lg"
        centered
      >
        {completedSale ? (
          <Stack gap="md">
            <div className="pos-receipt-summary">
              <div>
                <span>Сума чека</span>
                <strong>{formatMoney(completedSale.result.total)} ₴</strong>
              </div>
              <div>
                <span>Оплата</span>
                <strong>
                  {completedSale.result.cashAmount > 0 && completedSale.result.cardAmount > 0
                    ? `Готівка ${formatMoney(completedSale.result.cashAmount)} + Картка ${formatMoney(completedSale.result.cardAmount)} ₴`
                    : completedSale.result.cashAmount > 0
                      ? `Готівка ${formatMoney(completedSale.result.cashAmount)} ₴`
                      : `Картка ${formatMoney(completedSale.result.cardAmount)} ₴`}
                </strong>
              </div>
              <div>
                <span>ФОП</span>
                <strong>{completedSale.result.organization}</strong>
              </div>
              <div>
                <span>Склад</span>
                <strong>{completedSale.result.store}</strong>
              </div>
              {completedSale.changeDue > 0 ? (
                <div>
                  <span>Решта клієнту</span>
                  <strong>{formatMoney(completedSale.changeDue)} ₴</strong>
                </div>
              ) : null}
            </div>

            {completedSale.result.fiscalReceipt ? (
              <div className="pos-receipt-ok">
                <Group justify="space-between" align="center">
                  <div>
                    <Text size="xs" c="teal.8" fw={600}>
                      Фіскальний чек Checkbox {completedSale.result.fiscalReceipt.isStub ? '(тестовий режим)' : ''}
                    </Text>
                    <Text size="sm" fw={700} style={{ fontVariantNumeric: 'tabular-nums' }}>
                      Код: {completedSale.result.fiscalReceipt.fiscalCode ?? completedSale.result.fiscalReceipt.providerReceiptId}
                    </Text>
                  </div>
                  {completedSale.result.fiscalReceipt.receiptUrl ? (
                    <Button
                      component="a"
                      href={completedSale.result.fiscalReceipt.receiptUrl}
                      target="_blank"
                      rel="noreferrer"
                      size="xs"
                      variant="light"
                      color="teal"
                      rightSection={<IconExternalLink size={14} />}
                    >
                      check.checkbox.ua
                    </Button>
                  ) : null}
                </Group>
              </div>
            ) : completedSale.result.issueFiscalReceipt || completedSale.result.fiscalError ? (
              <Alert color="orange" variant="light" title="Чек Checkbox ще не видано">
                <Stack gap="xs">
                  <Text size="xs">
                    {completedSale.result.fiscalError || 'Фіскальний чек ще не підтверджено в Checkbox. Натисніть «Повторити чек».'}
                  </Text>
                  <Text size="xs" c="dimmed">
                    Накладна, списання зі складу та оплата в касі вже збережені.
                  </Text>
                  <div>
                    <Button
                      size="xs"
                      color="orange"
                      leftSection={<IconRefresh size={14} />}
                      loading={retryingFiscal}
                      onClick={() => void handleRetryFiscal()}
                    >
                      Повторити чек
                    </Button>
                  </div>
                </Stack>
              </Alert>
            ) : null}

            <Group justify="space-between" mt="xs">
              <Button
                component={DocumentLink}
                id={completedSale.result.documentId}
                variant="light"
                leftSection={<IconFileInvoice size={16} />}
                onClick={startNewSale}
              >
                Відкрити документ / друк
              </Button>
              <Button onClick={startNewSale}>Новий продаж (Enter)</Button>
            </Group>
          </Stack>
        ) : null}
      </Modal>

      <ConfirmDialog
        opened={confirmCloseShift}
        onClose={() => setConfirmCloseShift(false)}
        onConfirm={() => void handleCloseShift()}
        title="Закрити касову зміну (Z-звіт)?"
        message={`Буде сформовано Z-звіт і закрито поточну зміну Checkbox для ПРРО «${effectiveRegister?.label ?? ''}».`}
        confirmLabel="Закрити зміну"
        danger
        busy={shiftBusy}
      />
    </>
  )
}
