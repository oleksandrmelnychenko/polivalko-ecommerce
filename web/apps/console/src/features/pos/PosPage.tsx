import {
  ActionIcon,
  Alert,
  Button,
  CloseButton,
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
import { searchRecords } from '@polivalko/shared/lib/searchEngine'
import {
  IconArrowBackUp,
  IconBarcode,
  IconBuildingWarehouse,
  IconCash,
  IconCheck,
  IconChevronDown,
  IconChevronUp,
  IconCreditCard,
  IconDiscount,
  IconExternalLink,
  IconFileInvoice,
  IconHistory,
  IconLayoutGrid,
  IconLink,
  IconMinus,
  IconPackage,
  IconPlus,
  IconPrinter,
  IconRefresh,
  IconSearch,
  IconShoppingBag,
  IconShoppingCart,
  IconTrash,
  IconVolume,
  IconVolumeOff,
  IconX,
} from '@tabler/icons-react'
import QRCode from 'qrcode'
import { useCallback, useEffect, useMemo, useRef, useState } from 'react'
import { useSearchParams } from 'react-router-dom'
import { usePermissions } from '@/features/auth'
import { withCsrf } from '@/shared/api/csrf'
import { fieldErrors, problemMessage } from '@/shared/api/problem'
import { useApiQuery } from '@/shared/api/useApiQuery'
import { PermissionKeys } from '@/shared/auth/permissionKeys'
import { printHtmlDocument } from '@/shared/lib/barcodes'
import { ConfirmDialog } from '@/shared/ui/ConfirmDialog'
import { DocumentLink } from '@/shared/ui/DocumentLink'
import { LeaveGuard } from '@/shared/ui/LeaveGuard'
import { PageHeader } from '@/shared/ui/PageHeader'
import { PageState } from '@/shared/ui/PageState'
import { TableChip } from '@/shared/ui/TableChip'
import { notifyError, notifySuccess } from '@/shared/ui/notify'
import {
  FISCAL_REGISTERS_CHANGED_EVENT,
  bindPosProductBarcode,
  closePosShift,
  createPosReturn,
  createPosSale,
  getPosCatalog,
  getPosCategories,
  getPosContext,
  getPosPickupOrder,
  getPosShift,
  lookupPosProducts,
  openPosShift,
  retryPosFiscalize,
  retryPosReturnFiscalize,
  type PosCategory,
  type PosFiscalReceipt,
  type PosLookupItem,
  type PosPickupOrder,
  type PosRecentReturn,
  type PosRecentSale,
  type PosRegisterContext,
  type PosReturnLine,
  type PosReturnResult,
  type PosSaleResult,
  type PosShiftStatus,
} from './posApi'
import { parseBarcodeScan } from './barcodeScanner'
import { playScanError, playScanSuccess } from './posSound'
import { PosCatalogGrid } from './PosCatalogGrid'
import { PosCategoriesSidebar } from './PosCategoriesSidebar'
import { PosTerminalCard, type PosTerminalHandle } from './PosTerminalCard'
import { useBarcodeScanner, useSearchInputScanner } from './useBarcodeScanner'
import './pos.css'

type PaymentMode = 'cash' | 'card' | 'mixed'
type ThermalWidth = '58mm' | '80mm'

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

type ThermalReceiptPayload = {
  isReturn: boolean
  number: string
  day: string
  createdAt: string | null
  organization: string
  organizationTaxId: string | null
  store: string
  lines: PosReturnLine[]
  subtotal: number
  discountPercent: number
  discountAmount: number
  total: number
  cashAmount: number
  cardAmount: number
  changeDue?: number
  orderNumber?: string | null
  saleNumber?: string | null
  reason?: string | null
  fiscalReceipt: PosFiscalReceipt | null
}

function roundMoney(value: number): number {
  return Math.round((value + Number.EPSILON) * 100) / 100
}

function roundQty(value: number): number {
  return Math.round((value + Number.EPSILON) * 1000) / 1000
}

/** Exact integer kopeck/bp arithmetic matching C# MidpointRounding.AwayFromZero. */
function discountedUnitPrice(price: number, discountPercent: number): number {
  if (!Number.isFinite(price) || price <= 0) return 0
  if (!Number.isFinite(discountPercent) || discountPercent <= 0) return roundMoney(price)
  const priceKop = Math.round(price * 100)
  const discBp = Math.round(discountPercent * 100)
  return Math.floor((priceKop * (10000 - discBp) + 5000) / 10000) / 100
}

/** Exact integer milli-qty * kopeck arithmetic matching C# MidpointRounding.AwayFromZero. */
function computeLineTotal(quantity: number, unitPrice: number): number {
  const qtyMilli = Math.round(quantity * 1000)
  const priceKop = Math.round(unitPrice * 100)
  return Math.floor((qtyMilli * priceKop + 500) / 1000) / 100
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

function formatReceiptDateTime(day: string, createdAt: string | null): string {
  if (createdAt) {
    const parsed = new Date(createdAt)
    if (!Number.isNaN(parsed.getTime())) {
      return new Intl.DateTimeFormat('uk-UA', {
        timeZone: 'Europe/Kyiv',
        day: '2-digit',
        month: '2-digit',
        year: 'numeric',
        hour: '2-digit',
        minute: '2-digit',
      }).format(parsed)
    }
  }
  const parts = day.split('-')
  return parts.length === 3 ? `${parts[2]}.${parts[1]}.${parts[0]}` : day
}

function newOperationId(): string {
  return crypto.randomUUID()
}

function escapeHtml(text: string): string {
  return text
    .replace(/&/g, '&amp;')
    .replace(/</g, '&lt;')
    .replace(/>/g, '&gt;')
    .replace(/"/g, '&quot;')
    .replace(/'/g, '&#39;')
}

function safeHttpUrl(raw: string | null | undefined): string | null {
  if (!raw) return null
  try {
    const parsed = new URL(raw)
    if (parsed.protocol === 'https:' || parsed.protocol === 'http:') {
      return parsed.toString()
    }
  } catch {
    // Ignore malformed URLs.
  }
  return null
}

async function printThermalReceipt(payload: ThermalReceiptPayload, width: ThermalWidth): Promise<void> {
  const paperWidthMm = width === '58mm' ? 58 : 80
  const contentWidthMm = width === '58mm' ? 52 : 72
  const fontSizePx = width === '58mm' ? 10 : 11.5
  const qrSizeMm = width === '58mm' ? 28 : 34

  const qrUrl = safeHttpUrl(payload.fiscalReceipt?.receiptUrl)
  let qrSvg = ''
  if (qrUrl) {
    try {
      qrSvg = await QRCode.toString(qrUrl, { type: 'svg', margin: 1, errorCorrectionLevel: 'M' })
    } catch {
      qrSvg = ''
    }
  }

  const title = payload.isReturn
    ? payload.fiscalReceipt
      ? 'ФІСКАЛЬНИЙ ЧЕК ПОВЕРНЕННЯ'
      : 'ЧЕК ПОВЕРНЕННЯ'
    : payload.fiscalReceipt
      ? 'ФІСКАЛЬНИЙ ЧЕК'
      : 'ТОВАРНИЙ ЧЕК'

  const linesHtml = payload.lines
    .map(
      (line) => `
      <div class="item">
        <div class="item-name">${escapeHtml(line.name)}</div>
        <div class="item-calc">
          <span>${escapeHtml(formatQty(line.quantity))} × ${escapeHtml(formatMoney(line.price))}</span>
          <strong>${escapeHtml(formatMoney(line.total))} ₴</strong>
        </div>
      </div>`,
    )
    .join('')

  const discountHtml =
    !payload.isReturn && payload.discountPercent > 0 && payload.discountAmount > 0
      ? `
      <div class="row">
        <span>Сума без знижки</span>
        <span>${escapeHtml(formatMoney(payload.subtotal))} ₴</span>
      </div>
      <div class="row">
        <span>Знижка ${escapeHtml(String(payload.discountPercent))}%</span>
        <span>−${escapeHtml(formatMoney(payload.discountAmount))} ₴</span>
      </div>`
      : ''

  const paymentRows: string[] = []
  if (payload.cashAmount > 0) {
    paymentRows.push(
      `<div class="row"><span>Готівка</span><span>${escapeHtml(formatMoney(payload.cashAmount))} ₴</span></div>`,
    )
  }
  if (payload.cardAmount > 0) {
    paymentRows.push(
      `<div class="row"><span>Картка</span><span>${escapeHtml(formatMoney(payload.cardAmount))} ₴</span></div>`,
    )
  }
  if (payload.changeDue && payload.changeDue > 0) {
    paymentRows.push(
      `<div class="row"><span>Решта</span><span>${escapeHtml(formatMoney(payload.changeDue))} ₴</span></div>`,
    )
  }

  const fiscalHtml = payload.fiscalReceipt
    ? `
      <div class="sep"></div>
      <div class="fiscal">
        <div class="center bold">ПРРО Checkbox${payload.fiscalReceipt.isStub ? ' (ТЕСТ)' : ''}</div>
        ${
          payload.fiscalReceipt.fiscalNumber
            ? `<div class="center muted">ФН ПРРО: ${escapeHtml(payload.fiscalReceipt.fiscalNumber)}</div>`
            : ''
        }
        <div class="center">Фіскальний код: <strong>${escapeHtml(
          payload.fiscalReceipt.fiscalCode ?? payload.fiscalReceipt.providerReceiptId,
        )}</strong></div>
        ${qrSvg ? `<div class="qr">${qrSvg}</div>` : ''}
        ${qrUrl ? `<div class="center muted small">${escapeHtml(qrUrl)}</div>` : ''}
      </div>`
    : ''

  const html = `<!doctype html>
<html lang="uk">
<head>
  <meta charset="utf-8" />
  <title>${escapeHtml(payload.number)}</title>
  <style>
    @page {
      size: ${paperWidthMm}mm auto;
      margin: 0;
    }
    * { box-sizing: border-box; }
    html, body {
      margin: 0;
      padding: 0;
      background: #fff;
      color: #000;
      font-family: 'JetBrains Mono', ui-monospace, SFMono-Regular, Menlo, Consolas, monospace;
      font-size: ${fontSizePx}px;
      line-height: 1.32;
      -webkit-print-color-adjust: exact;
      print-color-adjust: exact;
    }
    .receipt {
      width: ${contentWidthMm}mm;
      margin: 0 auto;
      padding: 3mm 1mm 6mm;
    }
    .center { text-align: center; }
    .bold { font-weight: 700; }
    .muted { color: #333; }
    .small { font-size: ${Math.max(8, fontSizePx - 1.5)}px; word-break: break-all; }
    .title {
      font-size: ${fontSizePx + 1.5}px;
      font-weight: 700;
      margin: 4px 0 2px;
      letter-spacing: 0.02em;
    }
    .sep {
      border-top: 1px dashed #000;
      margin: 5px 0;
    }
    .item {
      margin-bottom: 4px;
    }
    .item-name {
      word-break: break-word;
    }
    .item-calc {
      display: flex;
      justify-content: space-between;
      gap: 6px;
      font-variant-numeric: tabular-nums;
    }
    .row {
      display: flex;
      justify-content: space-between;
      gap: 6px;
      font-variant-numeric: tabular-nums;
    }
    .total {
      display: flex;
      justify-content: space-between;
      gap: 6px;
      font-size: ${fontSizePx + 2.5}px;
      font-weight: 700;
      margin: 4px 0;
      font-variant-numeric: tabular-nums;
    }
    .qr {
      width: ${qrSizeMm}mm;
      height: ${qrSizeMm}mm;
      margin: 5px auto 3px;
    }
    .qr svg {
      width: 100%;
      height: 100%;
      display: block;
    }
    .footer {
      margin-top: 6px;
      text-align: center;
      font-size: ${Math.max(8.5, fontSizePx - 1)}px;
    }
  </style>
</head>
<body>
  <div class="receipt">
    <div class="center bold">${escapeHtml(payload.organization)}</div>
    ${payload.organizationTaxId ? `<div class="center">ІПН / ЄДРПОУ: ${escapeHtml(payload.organizationTaxId)}</div>` : ''}
    ${payload.store ? `<div class="center muted">${escapeHtml(payload.store)}</div>` : ''}
    <div class="sep"></div>
    <div class="center title">${escapeHtml(title)}</div>
    <div class="row"><span>Чек №</span><strong>${escapeHtml(payload.number)}</strong></div>
    <div class="row"><span>Дата</span><span>${escapeHtml(formatReceiptDateTime(payload.day, payload.createdAt))}</span></div>
    ${payload.orderNumber ? `<div class="row"><span>Самовивіз</span><span>#${escapeHtml(payload.orderNumber)}</span></div>` : ''}
    ${payload.saleNumber ? `<div class="row"><span>До чека</span><span>${escapeHtml(payload.saleNumber)}</span></div>` : ''}
    ${payload.reason ? `<div class="small muted">Причина: ${escapeHtml(payload.reason)}</div>` : ''}
    <div class="sep"></div>
    ${linesHtml}
    <div class="sep"></div>
    ${discountHtml}
    <div class="total">
      <span>${payload.isReturn ? 'ДО ПОВЕРНЕННЯ' : 'ДО СПЛАТИ'}</span>
      <span>${escapeHtml(formatMoney(payload.total))} ₴</span>
    </div>
    ${paymentRows.join('')}
    ${fiscalHtml}
    <div class="sep"></div>
    <div class="footer">${payload.isReturn ? 'Повернення оформлено' : 'Дякуємо за покупку!'}</div>
  </div>
</body>
</html>`

  printHtmlDocument(html)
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

function paymentSummaryText(cashAmount: number, cardAmount: number): string {
  if (cashAmount > 0 && cardAmount > 0) {
    return `Готівка ${formatMoney(cashAmount)} + Картка ${formatMoney(cardAmount)} ₴`
  }
  if (cashAmount > 0) return `Готівка ${formatMoney(cashAmount)} ₴`
  return `Картка ${formatMoney(cardAmount)} ₴`
}

function pickupOrderBlockReason(order: PosPickupOrder): string | null {
  const st = order.status.toLowerCase()
  const pay = order.paymentStatus.toLowerCase()
  if (st === 'cancelled') return 'Це замовлення скасовано і не може бути видане через касу.'
  if (st === 'completed') return 'Це замовлення вже завершено.'
  if (st === 'shipped') return 'Це замовлення вже відвантажено зі складу — завершіть його у картці замовлення.'
  if (pay === 'succeeded' || pay === 'partiallyrefunded' || pay === 'refunded') {
    return 'Замовлення вже оплачене онлайн — завершіть видачу у картці замовлення, щоб уникнути подвійної оплати.'
  }
  return null
}

export function PosPage() {
  const { can } = usePermissions()
  const canSell =
    can(PermissionKeys.Accounting.Edit) &&
    can(PermissionKeys.Accounting.Post) &&
    can(PermissionKeys.Accounting.Pay)
  const canManageShift = can(PermissionKeys.Accounting.Pay)
  const canBindBarcode = can(PermissionKeys.Catalog.EditProducts)

  const [searchParams, setSearchParams] = useSearchParams()
  const orderIdParam = searchParams.get('orderId')?.trim() || ''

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
  const [saleId, setSaleId] = useState<string>(() => newOperationId())
  const [discountPercent, setDiscountPercent] = useState<number>(0)
  const [paymentMode, setPaymentMode] = useState<PaymentMode>('cash')
  const [cashTendered, setCashTendered] = useState<number | ''>('')
  const [mixedCash, setMixedCash] = useState<number>(0)
  const [issueFiscalReceipt, setIssueFiscalReceipt] = useState(true)
  const [submitting, setSubmitting] = useState(false)
  const [submitError, setSubmitError] = useState('')

  // Online pickup handoff state (?orderId=...)
  const [pickupOrder, setPickupOrder] = useState<PosPickupOrder | null>(null)
  const [pickupError, setPickupError] = useState('')
  const [pickupLoading, setPickupLoading] = useState(false)
  const loadedOrderRef = useRef<string>('')
  const activePickupControllerRef = useRef<AbortController | null>(null)
  const pickupLookupContextRef = useRef<{ storeId: string | null; orgId: string | null }>({
    storeId: null,
    orgId: null,
  })

  const [completedSale, setCompletedSale] = useState<{ result: PosSaleResult; changeDue: number } | null>(null)
  const [retryingFiscal, setRetryingFiscal] = useState(false)
  const [retryingRecentId, setRetryingRecentId] = useState<string | null>(null)

  // Return modal & completed return modal state
  const [returnTarget, setReturnTarget] = useState<PosRecentSale | null>(null)
  const [returnId, setReturnId] = useState<string>(() => newOperationId())
  const [returnQtyMap, setReturnQtyMap] = useState<Record<string, number>>({})
  const [returnPayMode, setReturnPayMode] = useState<PaymentMode>('cash')
  const [returnMixedCash, setReturnMixedCash] = useState<number>(0)
  const [returnReason, setReturnReason] = useState('')
  const [returnFiscal, setReturnFiscal] = useState(true)
  const [returnSubmitting, setReturnSubmitting] = useState(false)
  const [returnError, setReturnError] = useState('')
  const [completedReturn, setCompletedReturn] = useState<PosReturnResult | null>(null)
  const [retryingReturnFiscal, setRetryingReturnFiscal] = useState(false)

  // Cashier catalog & categories state
  const [selectedCategoryId, setSelectedCategoryId] = useState<string | null>(null)
  const [inStockOnly, setInStockOnly] = useState(false)
  const [centerTab, setCenterTab] = useState<'catalog' | 'recent'>('catalog')
  const [catalogItems, setCatalogItems] = useState<PosLookupItem[]>([])
  const [catalogTotal, setCatalogTotal] = useState(0)
  const [catalogPage, setCatalogPage] = useState(1)
  const [catalogLoading, setCatalogLoading] = useState(true)
  const [catalogLoadingMore, setCatalogLoadingMore] = useState(false)
  const [catalogRefreshNonce, setCatalogRefreshNonce] = useState(0)
  const [soundEnabled, setSoundEnabled] = useState<boolean>(() => {
    if (typeof window === 'undefined') return true
    try {
      return window.localStorage.getItem('polivalko.pos.sound') !== 'off'
    } catch {
      return true
    }
  })
  const [scanFeedback, setScanFeedback] = useState<{
    id: number
    tone: 'ok' | 'err'
    text: string
    code: string
  } | null>(null)
  const scanFeedbackTimerRef = useRef<number | null>(null)
  const [unmatchedBarcode, setUnmatchedBarcode] = useState<{ code: string; formatTag: string } | null>(null)
  const [bindModalOpen, setBindModalOpen] = useState(false)
  const [bindQuery, setBindQuery] = useState('')
  const [bindResults, setBindResults] = useState<PosLookupItem[]>([])
  const [bindLoading, setBindLoading] = useState(false)
  const [bindBusyId, setBindBusyId] = useState<string | null>(null)
  const [bindError, setBindError] = useState('')
  const [prroPanelOpen, setPrroPanelOpen] = useState(false)

  const showScanFeedback = useCallback((tone: 'ok' | 'err', text: string, code: string) => {
    setScanFeedback({ id: Date.now(), tone, text, code })
    if (scanFeedbackTimerRef.current !== null) {
      window.clearTimeout(scanFeedbackTimerRef.current)
    }
    scanFeedbackTimerRef.current = window.setTimeout(() => {
      setScanFeedback(null)
      scanFeedbackTimerRef.current = null
    }, 3400)
  }, [])

  useEffect(() => {
    return () => {
      if (scanFeedbackTimerRef.current !== null) {
        window.clearTimeout(scanFeedbackTimerRef.current)
      }
    }
  }, [])

  const toggleSound = useCallback(() => {
    setSoundEnabled((prev) => {
      const next = !prev
      try {
        window.localStorage.setItem('polivalko.pos.sound', next ? 'on' : 'off')
      } catch {
        // Ignore storage restrictions.
      }
      if (next) playScanSuccess()
      return next
    })
  }, [])

  const categoriesQuery = useApiQuery('pos:categories', () => getPosCategories())
  const categories = useMemo<PosCategory[]>(() => categoriesQuery.data ?? [], [categoriesQuery.data])

  const scannerRef = useRef<HTMLInputElement>(null)
  const scannerWrapRef = useRef<HTMLDivElement>(null)
  const catalogGenRef = useRef(0)
  const loadMoreControllerRef = useRef<AbortController | null>(null)
  const [recentSearch, setRecentSearch] = useState('')
  const [recentFilter, setRecentFilter] = useState<'all' | 'cash' | 'card' | 'returned' | 'no_fiscal'>('all')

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

  const refreshPosData = useCallback(() => {
    reloadContext()
    setCatalogRefreshNonce((n) => n + 1)
  }, [reloadContext])

  const categoryPath = useMemo<PosCategory[]>(() => {
    if (!selectedCategoryId) return []
    const byId = new Map(categories.map((c) => [c.id, c]))
    const path: PosCategory[] = []
    let cur: string | null = selectedCategoryId
    let guard = 0
    while (cur && guard < 16) {
      const node = byId.get(cur)
      if (!node) break
      path.unshift(node)
      cur = node.parentId
      guard++
    }
    return path
  }, [categories, selectedCategoryId])

  const cartQtyByProductId = useMemo<Record<string, number>>(() => {
    const map: Record<string, number> = {}
    for (const item of cart) {
      map[item.productId] = roundQty((map[item.productId] ?? 0) + item.quantity)
    }
    return map
  }, [cart])

  // Load visual product catalog for selected category / search / warehouse.
  useEffect(() => {
    if (contextQuery.status !== 'ready') return
    const gen = ++catalogGenRef.current
    loadMoreControllerRef.current?.abort()
    loadMoreControllerRef.current = null

    const controller = new AbortController()
    const trimmed = query.trim()
    const timer = window.setTimeout(async () => {
      setCatalogLoadingMore(false)
      setCatalogLoading(true)
      try {
        const res = await getPosCatalog(
          {
            categoryId: selectedCategoryId,
            q: trimmed || undefined,
            storeId: effectiveStoreId,
            orgId: effectiveRegister?.orgId ?? null,
            inStockOnly,
            page: 1,
            pageSize: 36,
          },
          controller.signal,
        )
        if (!controller.signal.aborted && gen === catalogGenRef.current && res.data) {
          setCatalogItems(res.data.items)
          setCatalogTotal(res.data.total)
          setCatalogPage(1)
        }
      } catch {
        // Ignore aborted catalog requests.
      } finally {
        if (!controller.signal.aborted && gen === catalogGenRef.current) setCatalogLoading(false)
      }
    }, trimmed ? 160 : 0)

    return () => {
      window.clearTimeout(timer)
      controller.abort()
    }
  }, [
    contextQuery.status,
    selectedCategoryId,
    query,
    effectiveStoreId,
    effectiveRegister?.orgId,
    inStockOnly,
    catalogRefreshNonce,
  ])

  const handleLoadMoreCatalog = async () => {
    if (catalogLoadingMore || catalogItems.length >= catalogTotal) return
    const gen = catalogGenRef.current
    loadMoreControllerRef.current?.abort()
    const controller = new AbortController()
    loadMoreControllerRef.current = controller
    setCatalogLoadingMore(true)
    try {
      const nextPage = catalogPage + 1
      const res = await getPosCatalog(
        {
          categoryId: selectedCategoryId,
          q: query.trim() || undefined,
          storeId: effectiveStoreId,
          orgId: effectiveRegister?.orgId ?? null,
          inStockOnly,
          page: nextPage,
          pageSize: 36,
        },
        controller.signal,
      )
      if (!controller.signal.aborted && gen === catalogGenRef.current && res.data) {
        setCatalogItems((prev) => {
          const seen = new Set(prev.map((x) => x.id))
          const fresh = res.data!.items.filter((x) => !seen.has(x.id))
          return [...prev, ...fresh]
        })
        setCatalogTotal(res.data.total)
        setCatalogPage(nextPage)
      }
    } catch {
      // Ignore aborted load-more requests.
    } finally {
      if (loadMoreControllerRef.current === controller) {
        loadMoreControllerRef.current = null
      }
      if (!controller.signal.aborted && gen === catalogGenRef.current) {
        setCatalogLoadingMore(false)
      }
    }
  }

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

  useEffect(() => {
    pickupLookupContextRef.current = {
      storeId: effectiveStoreId,
      orgId: effectiveRegister?.orgId ?? null,
    }
  }, [effectiveStoreId, effectiveRegister?.orgId])

  // Load online pickup order when ?orderId= is present.
  useEffect(() => {
    if (!orderIdParam || contextQuery.status !== 'ready') return
    if (loadedOrderRef.current === orderIdParam) return

    const controller = new AbortController()
    activePickupControllerRef.current = controller
    let cancelled = false

    const loadPickup = async () => {
      setPickupLoading(true)
      setPickupError('')
      try {
        const res = await getPosPickupOrder(orderIdParam, controller.signal)
        if (cancelled) return
        loadedOrderRef.current = orderIdParam
        if (!res.data) {
          const msg =
            res.response.status === 403
              ? 'Немає прав на перегляд онлайн-замовлення.'
              : res.response.status === 404
                ? `Замовлення #${orderIdParam} не знайдено.`
                : problemMessage(res.error, `Не вдалося завантажити замовлення #${orderIdParam}.`)
          setPickupError(msg)
          setPickupOrder(null)
          notifyError(msg)
          return
        }

        const order = res.data
        setPickupOrder(order)
        setSaleId(newOperationId())
        setDiscountPercent(0)
        setSubmitError('')

        const baseItems: CartItem[] = order.items.map((item) => {
          const unitPrice = Number.parseFloat(item.unitPrice.value)
          return {
            productId: item.productId,
            name: item.name,
            sku: item.sku,
            barcode: null,
            unit: 'шт',
            price: Number.isFinite(unitPrice) && unitPrice > 0 ? roundMoney(unitPrice) : 0,
            quantity: roundQty(item.quantity),
            stock: item.quantity,
            imageUrl: item.imageUrl,
          }
        })
        setCart(baseItems)

        // Enrich barcode/unit/live stock in background without overwriting order price/quantity.
        const { storeId: lookupStoreId, orgId: lookupOrgId } = pickupLookupContextRef.current
        const enrichedEntries = await Promise.all(
          order.items.map(async (item) => {
            if (!item.sku) return null
            try {
              const lookup = await lookupPosProducts(item.sku, lookupStoreId, lookupOrgId, controller.signal)
              const match = lookup.data?.find((x) => x.id === item.productId)
              return match ? ([item.productId, match] as const) : null
            } catch {
              return null
            }
          }),
        )
        if (cancelled) return
        const enrichedById = new Map<string, PosLookupItem>()
        for (const entry of enrichedEntries) {
          if (entry) enrichedById.set(entry[0], entry[1])
        }
        if (enrichedById.size > 0) {
          setCart((prev) =>
            prev.map((row) => {
              const meta = enrichedById.get(row.productId)
              if (!meta) return row
              return {
                ...row,
                barcode: meta.barcode,
                unit: meta.unit || row.unit,
                stock: roundQty(meta.stock + row.quantity),
                imageUrl: meta.imageUrl ?? row.imageUrl,
              }
            }),
          )
        }
      } catch {
        if (!cancelled) {
          setPickupError(`Не вдалося завантажити замовлення #${orderIdParam}.`)
        }
      } finally {
        if (activePickupControllerRef.current === controller) {
          activePickupControllerRef.current = null
          setPickupLoading(false)
        }
      }
    }

    void loadPickup()
    return () => {
      cancelled = true
      controller.abort()
    }
  }, [orderIdParam, contextQuery.status])

  const clearPickupOrder = useCallback(
    (clearCartToo = false) => {
      activePickupControllerRef.current?.abort()
      activePickupControllerRef.current = null
      loadedOrderRef.current = ''
      setPickupLoading(false)
      setPickupOrder(null)
      setPickupError('')
      if (clearCartToo) setCart([])
      if (searchParams.has('orderId')) {
        const next = new URLSearchParams(searchParams)
        next.delete('orderId')
        setSearchParams(next, { replace: true })
      }
    },
    [searchParams, setSearchParams],
  )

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

  const addItemToCart = useCallback(
    (item: PosLookupItem, options?: { keepSearch?: boolean; quantity?: number }) => {
      const addQty = options?.quantity && Number.isFinite(options.quantity) && options.quantity > 0 ? roundQty(options.quantity) : 1
      setSubmitError('')
      setCart((prev) => {
        const idx = prev.findIndex((c) => c.productId === item.id)
        if (idx >= 0) {
          const next = [...prev]
          next[idx] = { ...next[idx], quantity: roundQty(next[idx].quantity + addQty), stock: item.stock }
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
            quantity: addQty,
            stock: item.stock,
            imageUrl: item.imageUrl,
          },
        ]
      })
      if (!options?.keepSearch) {
        setQuery('')
        setLookupResults([])
        scannerRef.current?.focus()
      }
      setLookupOpen(false)
    },
    [],
  )

  const resolveBarcodeMatch = useCallback(
    async (rawCode: string, fromHardwareScanner: boolean) => {
      const parsed = parseBarcodeScan(rawCode)
      if (!parsed.code) return

      const displayCode = parsed.code
      const formatTag = parsed.format !== 'SKU' ? `${parsed.format} · ` : ''

      // Clear glued stale prefix like "газоно611698159668" immediately so the next scan starts clean.
      if (parsed.rescuedFromPrefix) {
        setQuery('')
        setLookupResults([])
        setLookupOpen(false)
      }

      if (!fromHardwareScanner && !parsed.rescuedFromPrefix) {
        const exactLocal = lookupResults.find((item) => item.exactMatch)
        if (exactLocal) {
          addItemToCart(exactLocal)
          if (soundEnabled) playScanSuccess()
          showScanFeedback('ok', `+1 ${exactLocal.name}`, `${formatTag}${exactLocal.barcode ?? exactLocal.sku}`)
          return
        }
      }

      setLookupLoading(true)
      try {
        // Backend PosSearchParser handles UPC-A/EAN-13 leading-zero variants, GS1, layout flip, compact SKU, and stems.
        let res = await lookupPosProducts(displayCode, effectiveStoreId, effectiveRegister?.orgId ?? null)
        let items = res.data ?? []
        let matchedQty = 1

        // Fallback for weighted EAN-13 scale labels (20..29): look up by PLU and apply parsed weight.
        if (items.length === 0 && parsed.format === 'SCALE' && parsed.scalePlu) {
          res = await lookupPosProducts(parsed.scalePlu, effectiveStoreId, effectiveRegister?.orgId ?? null)
          items = res.data ?? []
          if (items.length > 0 && parsed.scaleWeightKg && parsed.scaleWeightKg > 0) {
            matchedQty = parsed.scaleWeightKg
          }
        }

        const qtyBadge = matchedQty === 1 ? '+1' : `+${formatQty(matchedQty)}`

        const exact = items.find((item) => item.exactMatch)
        if (exact) {
          setUnmatchedBarcode(null)
          addItemToCart(exact, { keepSearch: fromHardwareScanner && !parsed.rescuedFromPrefix, quantity: matchedQty })
          if (soundEnabled) playScanSuccess()
          showScanFeedback('ok', `${qtyBadge} ${exact.name}`, `${formatTag}${exact.barcode ?? exact.sku}`)
          return
        }
        if (items.length === 1) {
          setUnmatchedBarcode(null)
          addItemToCart(items[0], { keepSearch: fromHardwareScanner && !parsed.rescuedFromPrefix, quantity: matchedQty })
          if (soundEnabled) playScanSuccess()
          showScanFeedback('ok', `${qtyBadge} ${items[0].name}`, `${formatTag}${items[0].barcode ?? items[0].sku}`)
          return
        }
        if (!fromHardwareScanner && items.length > 0 && lookupOpen && highlightedIdx < items.length) {
          const chosen = items[highlightedIdx]
          setUnmatchedBarcode(null)
          addItemToCart(chosen)
          if (soundEnabled) playScanSuccess()
          showScanFeedback('ok', `+1 ${chosen.name}`, `${formatTag}${chosen.barcode ?? chosen.sku}`)
          return
        }

        if (fromHardwareScanner && items.length > 1) {
          setUnmatchedBarcode(null)
          setQuery(displayCode)
          setCenterTab('catalog')
          setLookupResults(items)
          setHighlightedIdx(0)
          setLookupOpen(true)
          scannerRef.current?.focus()
          if (soundEnabled) playScanError()
          showScanFeedback('err', `Знайдено кілька товарів (${items.length}) — оберіть зі списку`, `${formatTag}${displayCode}`)
          return
        }

        setLookupResults(items)
        setLookupOpen(items.length > 0)
        if (items.length === 0) {
          const looksBindable = parsed.format !== 'SKU' || /^\d{6,15}$/.test(displayCode)
          setUnmatchedBarcode(looksBindable ? { code: displayCode, formatTag } : null)
          if (soundEnabled) playScanError()
          showScanFeedback('err', `Товар за кодом «${displayCode}» не знайдено`, `${formatTag}${displayCode}`)
          notifyError(`Товар за кодом «${displayCode}» не знайдено.`)
        }
      } finally {
        setLookupLoading(false)
      }
    },
    [
      addItemToCart,
      effectiveRegister?.orgId,
      effectiveStoreId,
      highlightedIdx,
      lookupOpen,
      lookupResults,
      showScanFeedback,
      soundEnabled,
    ],
  )

  const handleScannerEnter = () => resolveBarcodeMatch(query, false)

  const handleHardwareBarcodeScan = useCallback(
    (code: string) => {
      void resolveBarcodeMatch(code, true)
    },
    [resolveBarcodeMatch],
  )

  const clearScannerInputForBurst = useCallback(() => {
    setQuery('')
    setLookupResults([])
    setLookupOpen(false)
  }, [])

  const { handleInputKeyDown: handleScannerInputBurstKeyDown } = useSearchInputScanner({
    onHardwareScan: handleHardwareBarcodeScan,
    onStripBurstFromInput: clearScannerInputForBurst,
  })

  useBarcodeScanner({
    enabled: contextQuery.status === 'ready' && !completedSale && !returnTarget && !completedReturn && !bindModalOpen,
    onScan: handleHardwareBarcodeScan,
  })

  // Debounced product search inside the quick barcode-binding modal.
  useEffect(() => {
    if (!bindModalOpen) return
    const trimmed = bindQuery.trim()
    if (trimmed.length < 2) return

    const controller = new AbortController()
    const timer = window.setTimeout(async () => {
      setBindLoading(true)
      try {
        const res = await lookupPosProducts(trimmed, effectiveStoreId, effectiveRegister?.orgId ?? null, controller.signal)
        if (!controller.signal.aborted && res.data) {
          setBindResults(res.data)
        }
      } catch {
        // Ignore aborted requests.
      } finally {
        if (!controller.signal.aborted) setBindLoading(false)
      }
    }, 150)

    return () => {
      window.clearTimeout(timer)
      controller.abort()
    }
  }, [bindModalOpen, bindQuery, effectiveRegister?.orgId, effectiveStoreId])

  const openBindBarcodeModal = useCallback(() => {
    setBindQuery('')
    setBindResults([])
    setBindError('')
    setBindModalOpen(true)
  }, [])

  const handleBindBarcodeToProduct = useCallback(
    async (item: PosLookupItem) => {
      if (!unmatchedBarcode || bindBusyId) return
      setBindBusyId(item.id)
      setBindError('')
      try {
        const res = await withCsrf((headers) => bindPosProductBarcode(headers, item.id, unmatchedBarcode.code))
        if (!res.data) {
          setBindError(problemMessage(res.error, 'Не вдалося прив’язати штрихкод до товару.'))
          return
        }
        const boundCode = res.data.barcode
        addItemToCart({ ...item, barcode: boundCode })
        if (soundEnabled) playScanSuccess()
        showScanFeedback('ok', `Прив’язано й додано: ${item.name}`, `${unmatchedBarcode.formatTag}${boundCode}`)
        notifySuccess(`Штрихкод ${boundCode} прив’язано до товару «${item.name}».`)
        setUnmatchedBarcode(null)
        setBindModalOpen(false)
        setCatalogRefreshNonce((n) => n + 1)
      } finally {
        setBindBusyId(null)
      }
    },
    [addItemToCart, bindBusyId, showScanFeedback, soundEnabled, unmatchedBarcode],
  )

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

  const normalizedDiscount = useMemo(
    () => (Number.isFinite(discountPercent) ? Math.min(50, Math.max(0, roundMoney(discountPercent))) : 0),
    [discountPercent],
  )

  const subtotal = useMemo(
    () => roundMoney(cart.reduce((sum, item) => sum + computeLineTotal(item.quantity, item.price), 0)),
    [cart],
  )

  const grandTotal = useMemo(
    () =>
      roundMoney(
        cart.reduce(
          (sum, item) => sum + computeLineTotal(item.quantity, discountedUnitPrice(item.price, normalizedDiscount)),
          0,
        ),
      ),
    [cart, normalizedDiscount],
  )

  const discountAmount = useMemo(() => roundMoney(Math.max(0, subtotal - grandTotal)), [subtotal, grandTotal])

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

  const pickupBlockedReason = pickupOrder ? pickupOrderBlockReason(pickupOrder) : null
  const missingCashAccount = cashAmount > 0 && !!effectiveRegister && !effectiveRegister.cashAccountId
  const missingBankAccount = cardAmount > 0 && !!effectiveRegister && !effectiveRegister.bankAccountId
  const effectiveFiscal = issueFiscalReceipt && !!effectiveRegister
  const canCheckout =
    canSell &&
    cart.length > 0 &&
    cart.every((item) => discountedUnitPrice(item.price, normalizedDiscount) > 0 && item.quantity > 0) &&
    grandTotal > 0 &&
    !!effectiveStoreId &&
    !isCashShort &&
    !missingCashAccount &&
    !missingBankAccount &&
    !pickupBlockedReason &&
    !submitting

  const terminalRef = useRef<PosTerminalHandle | null>(null)

  const handleCheckout = useCallback(async (skipTerminal = false) => {
    if (!canCheckout || !effectiveStoreId) return
    if (!skipTerminal && cardAmount > 0 && terminalRef.current) {
      const ok = await terminalRef.current.ensureChargedForCheckout(cardAmount)
      if (!ok) return
    }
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
          discountPercent: normalizedDiscount,
          orderNumber: pickupOrder?.number ?? null,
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
      refreshPosData()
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
    normalizedDiscount,
    pickupOrder?.number,
    paymentMode,
    changeDue,
    refreshPosData,
    refreshShift,
  ])

  const startNewSale = useCallback(() => {
    setCompletedSale(null)
    setCart([])
    setSaleId(newOperationId())
    setDiscountPercent(0)
    setCashTendered('')
    setMixedCash(0)
    setSubmitError('')
    setQuery('')
    clearPickupOrder(false)
    window.setTimeout(() => scannerRef.current?.focus(), 40)
  }, [clearPickupOrder])

  // Keyboard shortcuts: F9 to checkout, Enter on completed modal for new sale.
  useEffect(() => {
    const onKeyDown = (event: KeyboardEvent) => {
      if (returnTarget || completedReturn) return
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
  }, [completedSale, canCheckout, handleCheckout, retryingFiscal, startNewSale, returnTarget, completedReturn])

  const handleRetryFiscal = async () => {
    if (!completedSale || retryingFiscal) return
    setRetryingFiscal(true)
    try {
      const res = await withCsrf((headers) => retryPosFiscalize(headers, completedSale.result.documentId))
      if (res.data) {
        setCompletedSale({ ...completedSale, result: res.data })
        reloadContext()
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

  const handleRetryRecentSaleFiscal = async (saleDocId: string) => {
    if (retryingRecentId) return
    setRetryingRecentId(saleDocId)
    try {
      const res = await withCsrf((headers) => retryPosFiscalize(headers, saleDocId))
      if (res.data) {
        reloadContext()
        if (res.data.fiscalReceipt?.fiscalCode) {
          notifySuccess(`Фіскальний чек видано: ${res.data.fiscalReceipt.fiscalCode}`)
        } else if (res.data.fiscalError) {
          notifyError(res.data.fiscalError)
        }
      } else {
        notifyError(problemMessage(res.error, 'Не вдалося повторити фіскалізацію.'))
      }
    } finally {
      setRetryingRecentId(null)
    }
  }

  const handleRetryRecentReturnFiscal = async (returnDocId: string) => {
    if (retryingRecentId) return
    setRetryingRecentId(returnDocId)
    try {
      const res = await withCsrf((headers) => retryPosReturnFiscalize(headers, returnDocId))
      if (res.data) {
        reloadContext()
        if (res.data.fiscalReceipt?.fiscalCode) {
          notifySuccess(`Фіскальний чек повернення видано: ${res.data.fiscalReceipt.fiscalCode}`)
        } else if (res.data.fiscalError) {
          notifyError(res.data.fiscalError)
        }
      } else {
        notifyError(problemMessage(res.error, 'Не вдалося повторити фіскалізацію повернення.'))
      }
    } finally {
      setRetryingRecentId(null)
    }
  }

  // Open Return modal for a recent sale.
  const openReturnModal = (sale: PosRecentSale) => {
    const initialQtys: Record<string, number> = {}
    for (const line of sale.lines) {
      if (line.remainingQuantity > 0) {
        initialQtys[line.productId] = line.remainingQuantity
      }
    }
    const defaultMode: PaymentMode =
      sale.cashAmount > 0 && sale.cardAmount === 0
        ? 'cash'
        : sale.cardAmount > 0 && sale.cashAmount === 0
          ? 'card'
          : sale.cashAmount > 0 && sale.cardAmount > 0
            ? 'mixed'
            : 'cash'
    const initialReturnTotal = roundMoney(
      sale.lines.reduce((acc, line) => acc + computeLineTotal(line.remainingQuantity, line.price), 0),
    )

    setReturnTarget(sale)
    setReturnId(newOperationId())
    setReturnQtyMap(initialQtys)
    setReturnPayMode(defaultMode)
    setReturnMixedCash(defaultMode === 'mixed' ? roundMoney(Math.min(initialReturnTotal, sale.cashAmount)) : 0)
    setReturnReason('')
    setReturnFiscal(sale.issueFiscalReceipt && (!!sale.registerId || selectableRegisters.length > 0))
    setReturnError('')
  }

  const returnSelectedLines = useMemo(() => {
    if (!returnTarget) return []
    return returnTarget.lines
      .filter((line) => line.remainingQuantity > 0)
      .map((line) => {
        const raw = returnQtyMap[line.productId] ?? 0
        const qty = Number.isFinite(raw) ? Math.min(line.remainingQuantity, Math.max(0, roundQty(raw))) : 0
        return {
          ...line,
          returnQty: qty,
          returnLineTotal: computeLineTotal(qty, line.price),
        }
      })
  }, [returnTarget, returnQtyMap])

  const returnTotal = useMemo(
    () => roundMoney(returnSelectedLines.reduce((sum, l) => sum + l.returnLineTotal, 0)),
    [returnSelectedLines],
  )

  const returnCashAmount = useMemo(() => {
    if (returnPayMode === 'cash') return returnTotal
    if (returnPayMode === 'card') return 0
    return Math.min(returnTotal, Math.max(0, roundMoney(returnMixedCash)))
  }, [returnPayMode, returnTotal, returnMixedCash])

  const returnCardAmount = useMemo(() => {
    if (returnPayMode === 'card') return returnTotal
    if (returnPayMode === 'cash') return 0
    return roundMoney(Math.max(0, returnTotal - returnCashAmount))
  }, [returnPayMode, returnTotal, returnCashAmount])

  const canSubmitReturn =
    canSell &&
    !!returnTarget &&
    returnTotal > 0 &&
    returnSelectedLines.some((l) => l.returnQty > 0) &&
    !returnSubmitting

  const handleSubmitReturn = async () => {
    if (!returnTarget || !canSubmitReturn) return
    setReturnSubmitting(true)
    setReturnError('')
    try {
      const linesToReturn = returnSelectedLines
        .filter((l) => l.returnQty > 0)
        .map((l) => ({ productId: l.productId, quantity: l.returnQty }))

      const res = await withCsrf((headers) =>
        createPosReturn(headers, returnTarget.documentId, {
          id: returnId,
          lines: linesToReturn,
          cashAmount: returnCashAmount,
          cardAmount: returnCardAmount,
          issueFiscalReceipt: returnFiscal,
          reason: returnReason.trim() || null,
        }),
      )

      if (!res.data) {
        const msg =
          Object.values(fieldErrors(res.error)).join(' ') ||
          problemMessage(res.error, 'Не вдалося оформити повернення.')
        setReturnError(msg)
        notifyError(msg)
        return
      }

      const ret = res.data
      setReturnTarget(null)
      setCompletedReturn(ret)
      refreshPosData()
      if (ret.fiscalReceipt?.fiscalCode) {
        notifySuccess(`Повернення ${ret.number} проведено · Чек ${ret.fiscalReceipt.fiscalCode}`)
      } else if (ret.fiscalError) {
        notifyError(`Повернення ${ret.number} збережено, але Checkbox повернув помилку.`)
      } else {
        notifySuccess(`Повернення ${ret.number} проведено.`)
      }
      if (effectiveRegister && ret.fiscalReceipt) {
        refreshShift()
      }
    } catch {
      const msg = 'Немає зв’язку із сервером. Спробуйте повторити — повернення захищено від дублювання.'
      setReturnError(msg)
      notifyError(msg)
    } finally {
      setReturnSubmitting(false)
    }
  }

  const handleRetryReturnFiscalModal = async () => {
    if (!completedReturn || retryingReturnFiscal) return
    setRetryingReturnFiscal(true)
    try {
      const res = await withCsrf((headers) => retryPosReturnFiscalize(headers, completedReturn.documentId))
      if (res.data) {
        setCompletedReturn(res.data)
        reloadContext()
        if (res.data.fiscalReceipt?.fiscalCode) {
          notifySuccess(`Фіскальний чек повернення видано: ${res.data.fiscalReceipt.fiscalCode}`)
        } else if (res.data.fiscalError) {
          notifyError(res.data.fiscalError)
        }
      } else {
        notifyError(problemMessage(res.error, 'Не вдалося повторити фіскалізацію повернення.'))
      }
    } finally {
      setRetryingReturnFiscal(false)
    }
  }

  const handlePrintSaleResult = (sale: PosSaleResult, change: number, width: ThermalWidth) => {
    void printThermalReceipt(
      {
        isReturn: false,
        number: sale.number,
        day: sale.day,
        createdAt: sale.createdAt,
        organization: sale.organization,
        organizationTaxId: sale.organizationTaxId,
        store: sale.store,
        lines: sale.lines ?? [],
        subtotal: sale.subtotal || sale.total,
        discountPercent: sale.discountPercent,
        discountAmount: sale.discountAmount,
        total: sale.total,
        cashAmount: sale.cashAmount,
        cardAmount: sale.cardAmount,
        changeDue: change,
        orderNumber: sale.orderNumber,
        fiscalReceipt: sale.fiscalReceipt,
      },
      width,
    )
  }

  const handlePrintRecentSale = (sale: PosRecentSale, width: ThermalWidth) => {
    void printThermalReceipt(
      {
        isReturn: false,
        number: sale.number,
        day: sale.day,
        createdAt: sale.createdAt,
        organization: sale.organization,
        organizationTaxId: sale.organizationTaxId,
        store: sale.store,
        lines: sale.lines.map((l) => ({
          productId: l.productId,
          name: l.name,
          sku: l.sku,
          quantity: l.quantity,
          price: l.price,
          total: l.total,
        })),
        subtotal: sale.subtotal || sale.total,
        discountPercent: sale.discountPercent,
        discountAmount: sale.discountAmount,
        total: sale.total,
        cashAmount: sale.cashAmount,
        cardAmount: sale.cardAmount,
        orderNumber: sale.orderNumber,
        fiscalReceipt: sale.fiscalReceipt,
      },
      width,
    )
  }

  const handlePrintReturnResult = (ret: PosReturnResult, width: ThermalWidth) => {
    void printThermalReceipt(
      {
        isReturn: true,
        number: ret.number,
        day: ret.day,
        createdAt: ret.createdAt,
        organization: ret.organization,
        organizationTaxId: ret.organizationTaxId,
        store: ret.store,
        lines: ret.lines,
        subtotal: ret.total,
        discountPercent: 0,
        discountAmount: 0,
        total: ret.total,
        cashAmount: ret.cashAmount,
        cardAmount: ret.cardAmount,
        saleNumber: ret.saleNumber,
        reason: ret.reason,
        fiscalReceipt: ret.fiscalReceipt,
      },
      width,
    )
  }

  const handlePrintRecentReturn = (sale: PosRecentSale, ret: PosRecentReturn, width: ThermalWidth) => {
    void printThermalReceipt(
      {
        isReturn: true,
        number: ret.number,
        day: ret.day,
        createdAt: ret.createdAt,
        organization: sale.organization,
        organizationTaxId: sale.organizationTaxId,
        store: sale.store,
        lines: ret.lines,
        subtotal: ret.total,
        discountPercent: 0,
        discountAmount: 0,
        total: ret.total,
        cashAmount: ret.cashAmount,
        cardAmount: ret.cardAmount,
        saleNumber: sale.number,
        reason: ret.reason,
        fiscalReceipt: ret.fiscalReceipt,
      },
      width,
    )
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
  const recentSales = useMemo(() => context?.recentSales ?? [], [context?.recentSales])
  const filteredRecentSales = useMemo(() => {
    const byFilter = recentSales.filter((sale) => {
      if (recentFilter === 'cash') return sale.cashAmount > 0
      if (recentFilter === 'card') return sale.cardAmount > 0
      if (recentFilter === 'returned') return sale.returns.length > 0
      if (recentFilter === 'no_fiscal') return !sale.fiscalReceipt?.fiscalCode && (sale.issueFiscalReceipt || Boolean(sale.fiscalError))
      return true
    })
    const q = recentSearch.trim()
    if (!q) return byFilter
    return searchRecords(byFilter, q, {
      fields: [
        { name: 'number', weight: 10, isCode: true, value: (s) => [s.number, s.orderNumber, s.fiscalReceipt?.fiscalCode] },
        { name: 'items', weight: 7, value: (s) => s.lines.flatMap((l) => [l.name, l.sku]) },
        { name: 'org', weight: 4, value: (s) => [s.organization, s.store] },
      ],
    }).map((hit) => hit.item)
  }, [recentFilter, recentSales, recentSearch])

  return (
    <>
      <PageHeader
        title="Каса (POS)"
        actions={
          context && context.stores.length > 0 ? (
            <Select
              size="xs"
              radius="xl"
              w={195}
              aria-label="Склад відвантаження"
              leftSection={<IconBuildingWarehouse size={15} />}
              value={effectiveStoreId}
              onChange={(value) => setSelectedStoreId(value)}
              data={context.stores.map((s) => ({ value: s.id, label: s.title }))}
              allowDeselect={false}
            />
          ) : null
        }
      />

      {contextQuery.status !== 'ready' || !context ? (
        <PageState kind={contextQuery.status === 'ready' ? 'empty' : contextQuery.status} onRetry={reloadContext} />
      ) : (
        <div className="pos-workspace">
          {/* Left column: Product Categories Tree */}
          <PosCategoriesSidebar
            categories={categories}
            loading={categoriesQuery.status === 'loading'}
            selectedCategoryId={selectedCategoryId}
            onSelectCategory={(nextId) => {
              setSelectedCategoryId(nextId)
              setCenterTab('catalog')
            }}
          />

          {/* Center column: Pickup Banner + Scanner/Search + Visual Product Grid / Recent Sales */}
          <div className="pos-center-col">
            {pickupLoading && orderIdParam ? (
              <Alert color="blue" variant="light" p="xs">
                <Text size="xs">Завантаження замовлення #{orderIdParam} для самовивозу…</Text>
              </Alert>
            ) : null}

            {pickupError ? (
              <Alert
                color="red"
                variant="light"
                p="xs"
                withCloseButton
                onClose={() => clearPickupOrder(false)}
              >
                <Text size="xs">{pickupError}</Text>
              </Alert>
            ) : null}

            {pickupOrder ? (
              <div className="pos-pickup-banner">
                <div style={{ minWidth: 0 }}>
                  <div className="pos-pickup-banner-title">
                    <IconShoppingBag size={16} />
                    Самовивіз · Замовлення #{pickupOrder.number}
                  </div>
                  <div className="pos-pickup-banner-sub">
                    {pickupOrder.customerName} · {pickupOrder.phone}
                    {pickupOrder.pickupAddress ? ` · ${pickupOrder.pickupAddress}` : ''}
                  </div>
                  {pickupBlockedReason ? (
                    <Text size="xs" c="red.7" fw={600} mt={4}>
                      {pickupBlockedReason}
                    </Text>
                  ) : null}
                </div>
                <Button
                  size="compact-xs"
                  variant="subtle"
                  color="gray"
                  leftSection={<IconX size={14} />}
                  onClick={() => clearPickupOrder(true)}
                >
                  Відв’язати
                </Button>
              </div>
            ) : null}

            <section className="pos-card pos-search-strip">
              <div className="pos-search-strip-row">
                <div className="pos-scanner-box" ref={scannerWrapRef}>
                  <TextInput
                    ref={scannerRef}
                    size="sm"
                    placeholder="Скануйте штрихкод (працює завжди) або введіть назву / артикул…"
                    leftSection={<IconBarcode size={17} />}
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
                      setCenterTab('catalog')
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
                      if (handleScannerInputBurstKeyDown(e)) return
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

                <Tooltip
                  label={
                    soundEnabled
                      ? 'Звук сканера увімкнено (натисніть, щоб вимкнути)'
                      : 'Звук сканера вимкнено (натисніть, щоб увімкнути)'
                  }
                >
                  <ActionIcon
                    size="md"
                    variant="subtle"
                    color={soundEnabled ? 'green' : 'gray'}
                    aria-label={soundEnabled ? 'Вимкнути звук сканера' : 'Увімкнути звук сканера'}
                    onClick={toggleSound}
                  >
                    {soundEnabled ? <IconVolume size={17} /> : <IconVolumeOff size={17} />}
                  </ActionIcon>
                </Tooltip>

                <SegmentedControl
                  size="xs"
                  value={centerTab}
                  onChange={(value) => setCenterTab(value as 'catalog' | 'recent')}
                  data={[
                    {
                      value: 'catalog',
                      label: (
                        <Group gap={5} wrap="nowrap">
                          <IconLayoutGrid size={14} />
                          <span>Товари</span>
                        </Group>
                      ),
                    },
                    {
                      value: 'recent',
                      label: (
                        <Group gap={5} wrap="nowrap">
                          <IconHistory size={14} />
                          <span>Чеки ({recentSales.length})</span>
                        </Group>
                      ),
                    },
                  ]}
                />
              </div>

              {scanFeedback ? (
                <div
                  key={scanFeedback.id}
                  className="pos-scan-feedback"
                  data-tone={scanFeedback.tone}
                  role="status"
                  aria-live="polite"
                >
                  <span className="pos-scan-feedback-dot" aria-hidden="true" />
                  <span className="pos-scan-feedback-text">{scanFeedback.text}</span>
                  <span className="pos-scan-feedback-code">{scanFeedback.code}</span>
                </div>
              ) : null}

              {unmatchedBarcode && canBindBarcode ? (
                <Alert color="orange" variant="light" py={8} px="sm" mt={6}>
                  <Group justify="space-between" align="center" gap="xs" wrap="wrap">
                    <Text size="xs">
                      Штрихкод <b>{unmatchedBarcode.code}</b> не знайдено в базі — його можна одразу прив’язати до товару.
                    </Text>
                    <Group gap={6}>
                      <Button
                        size="compact-xs"
                        variant="filled"
                        leftSection={<IconLink size={13} />}
                        onClick={openBindBarcodeModal}
                      >
                        Прив’язати до товару
                      </Button>
                      <ActionIcon
                        size="sm"
                        variant="subtle"
                        color="gray"
                        aria-label="Сховати підказку"
                        onClick={() => setUnmatchedBarcode(null)}
                      >
                        <IconX size={14} />
                      </ActionIcon>
                    </Group>
                  </Group>
                </Alert>
              ) : null}
            </section>

            {centerTab === 'catalog' ? (
              <section className="pos-card pos-catalog-card">
                <PosCatalogGrid
                  items={catalogItems}
                  total={catalogTotal}
                  loading={catalogLoading}
                  loadingMore={catalogLoadingMore}
                  hasMore={catalogItems.length < catalogTotal}
                  inStockOnly={inStockOnly}
                  onToggleInStockOnly={() => setInStockOnly((v) => !v)}
                  categoryPath={categoryPath}
                  onSelectCategory={setSelectedCategoryId}
                  searchQuery={query}
                  cartQtyByProductId={cartQtyByProductId}
                  onAddProduct={(item) => addItemToCart(item, { keepSearch: true })}
                  onLoadMore={() => void handleLoadMoreCatalog()}
                />
              </section>
            ) : (
            <section className="pos-card pos-recent-card">
              <div className="pos-card-head">
                <h2 className="pos-card-title">
                  <IconHistory size={18} />
                  Останні касові продажі ({recentSales.length})
                </h2>
                <Tooltip label="Оновити список">
                  <ActionIcon
                    size="sm"
                    variant="subtle"
                    color="gray"
                    aria-label="Оновити останні продажі"
                    onClick={() => refreshPosData()}
                  >
                    <IconRefresh size={14} />
                  </ActionIcon>
                </Tooltip>
              </div>

              {recentSales.length === 0 ? (
                <Text size="xs" c="dimmed">
                  Проведених касових продажів поки немає.
                </Text>
              ) : (
                <>
                  <Group gap="xs" mb="xs" wrap="wrap">
                    <TextInput
                      size="xs"
                      style={{ flex: '1 1 200px' }}
                      placeholder="Пошук чека за номером, кодом Checkbox, товаром або SKU…"
                      leftSection={<IconSearch size={14} />}
                      rightSection={
                        recentSearch ? (
                          <CloseButton size="xs" aria-label="Очистити пошук чеків" onClick={() => setRecentSearch('')} />
                        ) : null
                      }
                      value={recentSearch}
                      onChange={(e) => setRecentSearch(e.currentTarget.value)}
                    />
                    <SegmentedControl
                      size="xs"
                      value={recentFilter}
                      onChange={(v) => setRecentFilter(v as 'all' | 'cash' | 'card' | 'returned' | 'no_fiscal')}
                      data={[
                        { value: 'all', label: 'Усі' },
                        { value: 'cash', label: 'Готівка' },
                        { value: 'card', label: 'Картка' },
                        { value: 'returned', label: 'Повернення' },
                        { value: 'no_fiscal', label: 'Без чека' },
                      ]}
                    />
                  </Group>
                  {filteredRecentSales.length === 0 ? (
                    <Text size="xs" c="dimmed">
                      За цими умовами чеків не знайдено.
                    </Text>
                  ) : (
                <div className="pos-recent-list">
                  {filteredRecentSales.map((sale) => {
                    const remainingTotalQty = sale.lines.reduce((acc, l) => acc + l.remainingQuantity, 0)
                    const hasReturns = sale.returns.length > 0
                    const fullyReturned = remainingTotalQty <= 0 && sale.lines.length > 0
                    return (
                      <div key={sale.documentId} className="pos-recent-sale">
                        <div className="pos-recent-head">
                          <div style={{ minWidth: 0 }}>
                            <Group gap={6} wrap="wrap">
                              <DocumentLink id={sale.documentId} className="pos-recent-num">
                                {sale.number}
                              </DocumentLink>
                              {sale.fiscalReceipt?.fiscalCode ? (
                                <TableChip
                                  tone="success"
                                  value={`Чек ${sale.fiscalReceipt.fiscalCode}`}
                                />
                              ) : sale.issueFiscalReceipt || sale.fiscalError ? (
                                <TableChip tone="warning" value="Чек не видано" />
                              ) : (
                                <TableChip tone="neutral" value="Без ПРРО" />
                              )}
                              {sale.discountPercent > 0 ? (
                                <TableChip tone="source" value={`Знижка ${sale.discountPercent}%`} />
                              ) : null}
                              {sale.orderNumber ? (
                                <TableChip tone="document" value={`Самовивіз #${sale.orderNumber}`} />
                              ) : null}
                              {fullyReturned ? (
                                <TableChip tone="danger" value="Повернено повністю" />
                              ) : hasReturns ? (
                                <TableChip tone="warning" value="Часткове повернення" />
                              ) : null}
                            </Group>
                            <div className="pos-recent-meta">
                              <span>{formatReceiptDateTime(sale.day, sale.createdAt)}</span>
                              <span>· {sale.organization}</span>
                              <span>· {paymentSummaryText(sale.cashAmount, sale.cardAmount)}</span>
                            </div>
                          </div>
                          <div className="pos-recent-sum">{formatMoney(sale.total)} ₴</div>
                        </div>

                        {sale.lines.length > 0 ? (
                          <div className="pos-recent-items">
                            {sale.lines.map((line) => (
                              <div key={`${sale.documentId}-${line.productId}`} className="pos-recent-item-line">
                                <span>
                                  {line.name} ({formatQty(line.quantity)} × {formatMoney(line.price)} ₴)
                                  {line.returnedQuantity > 0
                                    ? ` · повернено ${formatQty(line.returnedQuantity)}`
                                    : ''}
                                </span>
                                <span>{formatMoney(line.total)} ₴</span>
                              </div>
                            ))}
                          </div>
                        ) : null}

                        <div className="pos-recent-actions">
                          <Group gap={6} wrap="wrap">
                            <Button
                              size="compact-xs"
                              variant="default"
                              leftSection={<IconPrinter size={13} />}
                              onClick={() => handlePrintRecentSale(sale, '58mm')}
                            >
                              58 мм
                            </Button>
                            <Button
                              size="compact-xs"
                              variant="default"
                              leftSection={<IconPrinter size={13} />}
                              onClick={() => handlePrintRecentSale(sale, '80mm')}
                            >
                              80 мм
                            </Button>
                            {sale.fiscalReceipt?.receiptUrl ? (
                              <Button
                                component="a"
                                href={sale.fiscalReceipt.receiptUrl}
                                target="_blank"
                                rel="noreferrer"
                                size="compact-xs"
                                variant="subtle"
                                color="teal"
                                rightSection={<IconExternalLink size={12} />}
                              >
                                Checkbox
                              </Button>
                            ) : !sale.fiscalReceipt?.fiscalCode && (sale.issueFiscalReceipt || sale.fiscalError) && canSell ? (
                              <Button
                                size="compact-xs"
                                variant="light"
                                color="orange"
                                leftSection={<IconRefresh size={13} />}
                                loading={retryingRecentId === sale.documentId}
                                onClick={() => void handleRetryRecentSaleFiscal(sale.documentId)}
                              >
                                Повторити чек
                              </Button>
                            ) : null}
                          </Group>

                          {canSell && !fullyReturned ? (
                            <Button
                              size="compact-xs"
                              variant="light"
                              color="orange"
                              leftSection={<IconArrowBackUp size={13} />}
                              onClick={() => openReturnModal(sale)}
                            >
                              Повернення
                            </Button>
                          ) : null}
                        </div>

                        {sale.returns.map((ret) => (
                          <div key={ret.documentId} className="pos-recent-return">
                            <div className="pos-recent-return-head">
                              <Group gap={6} wrap="wrap">
                                <DocumentLink id={ret.documentId} className="pos-recent-num">
                                  ↩ {ret.number}
                                </DocumentLink>
                                <Text size="xs" c="dimmed">
                                  {formatReceiptDateTime(ret.day, ret.createdAt)} ·{' '}
                                  {paymentSummaryText(ret.cashAmount, ret.cardAmount)}
                                </Text>
                                {ret.fiscalReceipt?.fiscalCode ? (
                                  <TableChip tone="success" value={`Чек ${ret.fiscalReceipt.fiscalCode}`} />
                                ) : ret.issueFiscalReceipt || ret.fiscalError ? (
                                  <TableChip tone="warning" value="Чек повернення не видано" />
                                ) : null}
                              </Group>
                              <Group gap={6} wrap="wrap">
                                <Text size="xs" fw={700} c="orange.9" style={{ fontVariantNumeric: 'tabular-nums' }}>
                                  −{formatMoney(ret.total)} ₴
                                </Text>
                                <Button
                                  size="compact-xs"
                                  variant="default"
                                  leftSection={<IconPrinter size={12} />}
                                  onClick={() => handlePrintRecentReturn(sale, ret, '58mm')}
                                >
                                  58 мм
                                </Button>
                                <Button
                                  size="compact-xs"
                                  variant="default"
                                  leftSection={<IconPrinter size={12} />}
                                  onClick={() => handlePrintRecentReturn(sale, ret, '80mm')}
                                >
                                  80 мм
                                </Button>
                                {!ret.fiscalReceipt?.fiscalCode && (ret.issueFiscalReceipt || ret.fiscalError) && canSell ? (
                                  <Button
                                    size="compact-xs"
                                    variant="light"
                                    color="orange"
                                    leftSection={<IconRefresh size={12} />}
                                    loading={retryingRecentId === ret.documentId}
                                    onClick={() => void handleRetryRecentReturnFiscal(ret.documentId)}
                                  >
                                    Повторити чек
                                  </Button>
                                ) : null}
                              </Group>
                            </div>
                          </div>
                        ))}
                      </div>
                    )
                  })}
                </div>
                  )}
                </>
              )}
            </section>
            )}
          </div>

          {/* Right column: Cart + Discount + Payment (PRRO switch lives in Header) */}
          <div className="pos-right-col">
            {/* Cart in Right Checkout Column */}
            <section className="pos-card pos-cart-card">
              <div className="pos-card-head pos-card-head-tight">
                <h2 className="pos-card-title">
                  <IconShoppingCart size={16} />
                  Чек ({cart.length})
                </h2>
                {cart.length > 0 ? (
                  <Button
                    size="compact-xs"
                    variant="subtle"
                    color="red"
                    leftSection={<IconTrash size={13} />}
                    onClick={() => {
                      setCart([])
                      setDiscountPercent(0)
                      setCashTendered('')
                      setMixedCash(0)
                      setSaleId(newOperationId())
                      setSubmitError('')
                      clearPickupOrder(false)
                      scannerRef.current?.focus()
                    }}
                  >
                    Очистити
                  </Button>
                ) : null}
              </div>

              {cart.length === 0 ? (
                <div className="pos-cart-empty pos-cart-empty-compact">
                  <IconShoppingCart size={24} stroke={1.5} />
                  <Text size="xs" c="dimmed" mt={4}>
                    Натисніть на товар у вітрині або відскануйте штрихкод
                  </Text>
                </div>
              ) : (
                <>
                  <div className="pos-cart-list pos-cart-list-scroll">
                    {cart.map((item) => {
                      const netPrice = discountedUnitPrice(item.price, normalizedDiscount)
                      const lineTotal = computeLineTotal(item.quantity, netPrice)
                      const exceedsStock = item.quantity > item.stock
                      return (
                        <div key={item.productId} className="pos-cart-row pos-cart-row-compact">
                          <div className="pos-cart-compact-top">
                            <div style={{ minWidth: 0 }}>
                              <div className="pos-cart-item-title">{item.name}</div>
                              <div className="pos-cart-item-sub">
                                {item.sku}
                                {' · '}
                                <span className={exceedsStock ? 'pos-cart-item-warn' : undefined}>
                                  Зал: {formatQty(item.stock)} {item.unit}
                                </span>
                                {normalizedDiscount > 0 ? ` · −${normalizedDiscount}%` : ''}
                              </div>
                            </div>
                            <ActionIcon
                              size="xs"
                              variant="subtle"
                              color="red"
                              aria-label={`Прибрати ${item.name}`}
                              onClick={() => removeCartItem(item.productId)}
                            >
                              <IconTrash size={14} />
                            </ActionIcon>
                          </div>

                          <div className="pos-cart-compact-bottom">
                            <div className="pos-qty-stepper">
                              <ActionIcon
                                size="xs"
                                variant="default"
                                aria-label={`Зменшити кількість ${item.name}`}
                                onClick={() =>
                                  item.quantity <= 1
                                    ? removeCartItem(item.productId)
                                    : updateCartQty(item.productId, roundQty(item.quantity - 1))
                                }
                              >
                                <IconMinus size={12} />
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
                                size="xs"
                                variant="default"
                                aria-label={`Збільшити кількість ${item.name}`}
                                onClick={() => updateCartQty(item.productId, roundQty(item.quantity + 1))}
                              >
                                <IconPlus size={12} />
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
                              className="pos-price-input pos-price-input-compact"
                              aria-label={`Ціна ${item.name}`}
                            />

                            <div className="pos-line-sum">{formatMoney(lineTotal)} ₴</div>
                          </div>
                        </div>
                      )
                    })}
                  </div>

                  <div className="pos-cart-footer pos-cart-footer-compact">
                    <div>
                      <div className="pos-cart-total-label">Разом до сплати</div>
                      <Text size="xs" c="dimmed">
                        {pickupOrder ? `${pickupOrder.customerName} (#${pickupOrder.number})` : context.walkInPartnerTitle}
                      </Text>
                      {discountAmount > 0 ? (
                        <div className="pos-discount-saving">
                          Знижка {normalizedDiscount}%: −{formatMoney(discountAmount)} ₴
                        </div>
                      ) : null}
                    </div>
                    <div style={{ textAlign: 'right' }}>
                      {discountAmount > 0 ? (
                        <span className="pos-subtotal-strike">{formatMoney(subtotal)} ₴</span>
                      ) : null}
                      <span className="pos-cart-total-value">{formatMoney(grandTotal)} ₴</span>
                    </div>
                  </div>
                </>
              )}
            </section>

            <section className="pos-card pos-payment-card">
              <div className="pos-card-head pos-card-head-tight">
                <h2 className="pos-card-title">
                  {paymentMode === 'card' ? <IconCreditCard size={17} /> : <IconCash size={17} />}
                  Оплата
                </h2>
                <Text size="sm" fw={700} style={{ fontVariantNumeric: 'tabular-nums' }}>
                  {formatMoney(grandTotal)} ₴
                </Text>
              </div>

              <div className="pos-payment-body">
                <Stack gap={6}>
                  {/* POS Discount control */}
                  <div className="pos-discount-box">
                    <div className="pos-discount-row">
                      <Group gap={5}>
                        <IconDiscount size={14} />
                        <Text size="xs" fw={600}>
                          Знижка %
                        </Text>
                      </Group>
                      <div className="pos-discount-pills">
                        {[0, 5, 10].map((pct) => (
                          <Button
                            key={pct}
                            size="compact-xs"
                            variant={normalizedDiscount === pct ? 'filled' : 'default'}
                            color={pct === 0 ? 'gray' : 'teal'}
                            onClick={() => setDiscountPercent(pct)}
                          >
                            {pct}%
                          </Button>
                        ))}
                        <NumberInput
                          size="xs"
                          w={68}
                          hideControls
                          min={0}
                          max={50}
                          decimalScale={2}
                          suffix="%"
                          aria-label="Знижка у відсотках"
                          value={discountPercent}
                          onChange={(val) => {
                            if (val === '') {
                              setDiscountPercent(0)
                            } else if (typeof val === 'number' && Number.isFinite(val)) {
                              setDiscountPercent(Math.min(50, Math.max(0, roundMoney(val))))
                            }
                          }}
                        />
                      </div>
                    </div>
                    {discountAmount > 0 ? (
                      <Text size="xs" c="teal.7" fw={600} mt={4} style={{ fontVariantNumeric: 'tabular-nums' }}>
                        Економія: −{formatMoney(discountAmount)} ₴ (було {formatMoney(subtotal)} ₴)
                      </Text>
                    ) : null}
                  </div>

                  <SegmentedControl
                    size="xs"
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
                    <div className="pos-cash-block">
                      <div className="pos-cash-input-row">
                        <NumberInput
                          size="xs"
                          label="Отримано готівкою"
                          placeholder={formatMoney(grandTotal)}
                          min={0}
                          decimalScale={2}
                          suffix=" ₴"
                          value={cashTendered}
                          onChange={(val) => setCashTendered(typeof val === 'number' ? val : '')}
                        />
                        <div className="pos-change-box" data-short={isCashShort}>
                          <span className="pos-change-label">{isCashShort ? 'Не вистачає' : 'Решта'}</span>
                          <span className="pos-change-value">
                            {formatMoney(Math.abs(changeDue))} ₴
                          </span>
                        </div>
                      </div>
                      <div className="pos-quick-bills">
                        <Button size="compact-xs" variant="default" onClick={() => setCashTendered(grandTotal)}>
                          Точно
                        </Button>
                        {Array.from(
                          new Set(
                            [50, 100, 200, 500, 1000]
                              .map((step) => Math.ceil(grandTotal / step) * step)
                              .filter((val) => val > grandTotal),
                          ),
                        )
                          .sort((a, b) => a - b)
                          .slice(0, 4)
                          .map((bill) => (
                            <Button key={bill} size="compact-xs" variant="default" onClick={() => setCashTendered(bill)}>
                              {bill} ₴
                            </Button>
                          ))}
                      </div>
                    </div>
                  ) : null}

                  {paymentMode === 'mixed' ? (
                    <Group grow align="flex-start" gap="xs">
                      <NumberInput
                        size="xs"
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
                        size="xs"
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

                  {cardAmount > 0 ? (
                    <PosTerminalCard
                      ref={terminalRef}
                      saleId={saleId}
                      orgId={effectiveRegister?.orgId ?? context?.defaultStockOrgId ?? null}
                      cardAmount={cardAmount}
                      disabled={submitting}
                      onManualCheckout={() => void handleCheckout(true)}
                    />
                  ) : null}

                  {(() => {
                    const hasPrroIssue = Boolean(
                      missingCashAccount || missingBankAccount || (effectiveRegister && shiftError),
                    )
                    const prroTone = hasPrroIssue
                      ? 'danger'
                      : !effectiveRegister || !effectiveFiscal
                        ? 'neutral'
                        : shift?.status === 'OPENED'
                          ? 'success'
                          : 'warning'
                    return (
                      <div className="pos-prro-accordion" data-open={prroPanelOpen || undefined} data-tone={prroTone}>
                        <button
                          type="button"
                          className="pos-prro-summary"
                          aria-expanded={prroPanelOpen}
                          onClick={() => setPrroPanelOpen((prev) => !prev)}
                        >
                          <span className="pos-prro-summary-left">
                            <span className="pos-prro-dot" data-tone={prroTone} aria-hidden="true" />
                            <span className="pos-prro-reg-name">
                              {effectiveRegister ? effectiveRegister.label : 'Каса не налаштована'}
                            </span>
                          </span>
                          <span className="pos-prro-summary-right">
                            <span className="pos-prro-pill" data-active={effectiveFiscal || undefined}>
                              {effectiveFiscal ? 'ПРРО' : 'Без ПРРО'}
                            </span>
                            {effectiveRegister ? (
                              <span className="pos-prro-shift-pill" data-tone={shiftBadge.tone}>
                                {shiftLoading ? '…' : shift?.status === 'OPENED' ? 'Зміна відкр.' : shiftBadge.text}
                              </span>
                            ) : null}
                            {prroPanelOpen ? (
                              <IconChevronUp size={14} aria-hidden="true" />
                            ) : (
                              <IconChevronDown size={14} aria-hidden="true" />
                            )}
                          </span>
                        </button>

                        {prroPanelOpen ? (
                          <div className="pos-prro-body">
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

                            <Switch
                              size="xs"
                              checked={effectiveFiscal}
                              onChange={(e) => setIssueFiscalReceipt(e.currentTarget.checked)}
                              label="Видати фіскальний чек Checkbox"
                              disabled={!effectiveRegister}
                            />

                            {effectiveRegister ? (
                              <div className="pos-shift-bar pos-shift-bar-compact">
                                <Group gap={6}>
                                  <TableChip
                                    dot
                                    tone={shiftBadge.tone}
                                    value={shiftLoading ? 'Перевірка…' : shiftBadge.text}
                                  />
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
                            ) : null}
                          </div>
                        ) : null}
                      </div>
                    )
                  })()}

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

                  {effectiveRegister && shiftError ? (
                    <Alert color="red" variant="light" p="xs">
                      <Text size="xs">{shiftError}</Text>
                    </Alert>
                  ) : null}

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
                </Stack>
              </div>

              <div className="pos-payment-footer">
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
              </div>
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
                <strong>{paymentSummaryText(completedSale.result.cashAmount, completedSale.result.cardAmount)}</strong>
              </div>
              <div>
                <span>ФОП</span>
                <strong>{completedSale.result.organization}</strong>
              </div>
              <div>
                <span>Склад</span>
                <strong>{completedSale.result.store}</strong>
              </div>
              {completedSale.result.discountPercent > 0 ? (
                <div>
                  <span>Знижка</span>
                  <strong>
                    {completedSale.result.discountPercent}% (−{formatMoney(completedSale.result.discountAmount)} ₴)
                  </strong>
                </div>
              ) : null}
              {completedSale.result.orderNumber ? (
                <div>
                  <span>Самовивіз</span>
                  <strong>Замовлення #{completedSale.result.orderNumber}</strong>
                </div>
              ) : null}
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

            <Group gap="xs" wrap="wrap">
              <Button
                variant="default"
                size="sm"
                leftSection={<IconPrinter size={15} />}
                onClick={() => handlePrintSaleResult(completedSale.result, completedSale.changeDue, '58mm')}
              >
                Друк чека (58 мм)
              </Button>
              <Button
                variant="default"
                size="sm"
                leftSection={<IconPrinter size={15} />}
                onClick={() => handlePrintSaleResult(completedSale.result, completedSale.changeDue, '80mm')}
              >
                80 мм
              </Button>
            </Group>

            <Group justify="space-between" mt="xs">
              <Button
                component={DocumentLink}
                id={completedSale.result.documentId}
                variant="light"
                leftSection={<IconFileInvoice size={16} />}
                onClick={startNewSale}
              >
                Відкрити документ
              </Button>
              <Button onClick={startNewSale}>Новий продаж (Enter)</Button>
            </Group>
          </Stack>
        ) : null}
      </Modal>

      {/* POS Return Modal */}
      <Modal
        opened={!!returnTarget}
        onClose={() => !returnSubmitting && setReturnTarget(null)}
        title={
          <Group gap="xs">
            <IconArrowBackUp size={18} color="var(--mantine-color-orange-6)" />
            <Text fw={700}>Повернення за чеком {returnTarget?.number}</Text>
          </Group>
        }
        size="lg"
        radius="lg"
        centered
      >
        {returnTarget ? (
          <Stack gap="md">
            <Text size="xs" c="dimmed">
              ФОП: <strong>{returnTarget.organization}</strong> · Склад: <strong>{returnTarget.store}</strong> ·
              Оплата продажу: {paymentSummaryText(returnTarget.cashAmount, returnTarget.cardAmount)}
            </Text>

            <div className="pos-return-lines">
              {returnSelectedLines.map((line) => (
                <div key={line.productId} className="pos-return-row">
                  <div style={{ minWidth: 0 }}>
                    <div className="pos-cart-item-title">{line.name}</div>
                    <div className="pos-cart-item-sub">
                      Арт: {line.sku} · Ціна: {formatMoney(line.price)} ₴ · Доступно:{' '}
                      <strong>{formatQty(line.remainingQuantity)}</strong> з {formatQty(line.quantity)}
                    </div>
                  </div>

                  <NumberInput
                    size="xs"
                    min={0}
                    max={line.remainingQuantity}
                    decimalScale={3}
                    value={returnQtyMap[line.productId] ?? 0}
                    onChange={(val) => {
                      const num = val === '' ? 0 : typeof val === 'number' ? val : 0
                      setReturnQtyMap((prev) => ({
                        ...prev,
                        [line.productId]: Math.min(line.remainingQuantity, Math.max(0, roundQty(num))),
                      }))
                    }}
                    aria-label={`Кількість повернення ${line.name}`}
                  />

                  <div className="pos-line-sum">{formatMoney(line.returnLineTotal)} ₴</div>
                </div>
              ))}
            </div>

            <div className="pos-return-total-bar">
              <span>Сума до повернення</span>
              <strong>{formatMoney(returnTotal)} ₴</strong>
            </div>

            <Stack gap="xs">
              <Text size="xs" fw={600}>
                Спосіб повернення коштів
              </Text>
              <SegmentedControl
                fullWidth
                value={returnPayMode}
                onChange={(val) => {
                  const next = val as PaymentMode
                  setReturnPayMode(next)
                  if (next === 'mixed') setReturnMixedCash(roundMoney(returnTotal / 2))
                }}
                data={[
                  { value: 'cash', label: 'Готівка' },
                  { value: 'card', label: 'Картка' },
                  { value: 'mixed', label: 'Змішана' },
                ]}
              />

              {returnPayMode === 'mixed' ? (
                <Group grow align="flex-start">
                  <NumberInput
                    label="Готівка"
                    min={0}
                    max={returnTotal}
                    decimalScale={2}
                    fixedDecimalScale
                    suffix=" ₴"
                    value={returnCashAmount}
                    onChange={(val) => {
                      const num = val === '' ? 0 : typeof val === 'number' ? val : null
                      if (num !== null) setReturnMixedCash(Math.min(returnTotal, Math.max(0, roundMoney(num))))
                    }}
                  />
                  <NumberInput
                    label="Картка"
                    min={0}
                    max={returnTotal}
                    decimalScale={2}
                    fixedDecimalScale
                    suffix=" ₴"
                    value={returnCardAmount}
                    onChange={(val) => {
                      const num = val === '' ? 0 : typeof val === 'number' ? val : null
                      if (num !== null) {
                        const nextCard = Math.min(returnTotal, Math.max(0, roundMoney(num)))
                        setReturnMixedCash(roundMoney(Math.max(0, returnTotal - nextCard)))
                      }
                    }}
                  />
                </Group>
              ) : null}

              <TextInput
                label="Причина повернення (необов’язково)"
                placeholder="Наприклад: не підійшов розмір, обмін товару…"
                value={returnReason}
                onChange={(e) => setReturnReason(e.currentTarget.value)}
                maxLength={500}
              />

              <Switch
                checked={returnFiscal && (!!returnTarget.registerId || selectableRegisters.length > 0)}
                disabled={!returnTarget.registerId && selectableRegisters.length === 0}
                onChange={(e) => setReturnFiscal(e.currentTarget.checked)}
                label="Видати фіскальний чек повернення Checkbox"
              />
            </Stack>

            {returnError ? (
              <Alert color="red" variant="light" p="xs">
                <Text size="xs">{returnError}</Text>
              </Alert>
            ) : null}

            <Group justify="flex-end" gap="xs">
              <Button variant="default" disabled={returnSubmitting} onClick={() => setReturnTarget(null)}>
                Скасувати
              </Button>
              <Button
                color="orange"
                leftSection={<IconArrowBackUp size={16} />}
                loading={returnSubmitting}
                disabled={!canSubmitReturn}
                onClick={() => void handleSubmitReturn()}
              >
                Оформити повернення ({formatMoney(returnTotal)} ₴)
              </Button>
            </Group>
          </Stack>
        ) : null}
      </Modal>

      {/* Completed Return Modal */}
      <Modal
        opened={!!completedReturn}
        onClose={() => setCompletedReturn(null)}
        title={
          <Group gap="xs">
            <IconArrowBackUp size={18} color="var(--mantine-color-orange-6)" />
            <Text fw={700}>Повернення проведено · {completedReturn?.number}</Text>
          </Group>
        }
        size="md"
        radius="lg"
        centered
      >
        {completedReturn ? (
          <Stack gap="md">
            <div className="pos-receipt-summary">
              <div>
                <span>Сума повернення</span>
                <strong>{formatMoney(completedReturn.total)} ₴</strong>
              </div>
              <div>
                <span>Повернуто коштів</span>
                <strong>{paymentSummaryText(completedReturn.cashAmount, completedReturn.cardAmount)}</strong>
              </div>
              <div>
                <span>ФОП</span>
                <strong>{completedReturn.organization}</strong>
              </div>
              <div>
                <span>До продажу</span>
                <strong>{completedReturn.saleNumber}</strong>
              </div>
            </div>

            {completedReturn.fiscalReceipt ? (
              <div className="pos-receipt-ok">
                <Group justify="space-between" align="center">
                  <div>
                    <Text size="xs" c="teal.8" fw={600}>
                      Чек повернення Checkbox {completedReturn.fiscalReceipt.isStub ? '(тестовий режим)' : ''}
                    </Text>
                    <Text size="sm" fw={700} style={{ fontVariantNumeric: 'tabular-nums' }}>
                      Код: {completedReturn.fiscalReceipt.fiscalCode ?? completedReturn.fiscalReceipt.providerReceiptId}
                    </Text>
                  </div>
                  {completedReturn.fiscalReceipt.receiptUrl ? (
                    <Button
                      component="a"
                      href={completedReturn.fiscalReceipt.receiptUrl}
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
            ) : completedReturn.issueFiscalReceipt || completedReturn.fiscalError ? (
              <Alert color="orange" variant="light" title="Чек повернення Checkbox ще не видано">
                <Stack gap="xs">
                  <Text size="xs">
                    {completedReturn.fiscalError || 'Фіскальний чек повернення ще не підтверджено в Checkbox.'}
                  </Text>
                  <Text size="xs" c="dimmed">
                    Залишки на складі відновлено, повернення коштів у касі/банку проведено.
                  </Text>
                  <div>
                    <Button
                      size="xs"
                      color="orange"
                      leftSection={<IconRefresh size={14} />}
                      loading={retryingReturnFiscal}
                      onClick={() => void handleRetryReturnFiscalModal()}
                    >
                      Повторити чек
                    </Button>
                  </div>
                </Stack>
              </Alert>
            ) : null}

            <Group gap="xs" wrap="wrap">
              <Button
                variant="default"
                size="sm"
                leftSection={<IconPrinter size={15} />}
                onClick={() => handlePrintReturnResult(completedReturn, '58mm')}
              >
                Друк чека (58 мм)
              </Button>
              <Button
                variant="default"
                size="sm"
                leftSection={<IconPrinter size={15} />}
                onClick={() => handlePrintReturnResult(completedReturn, '80mm')}
              >
                80 мм
              </Button>
            </Group>

            <Group justify="space-between" mt="xs">
              <Button
                component={DocumentLink}
                id={completedReturn.documentId}
                variant="light"
                leftSection={<IconFileInvoice size={16} />}
                onClick={() => setCompletedReturn(null)}
              >
                Відкрити документ
              </Button>
              <Button onClick={() => setCompletedReturn(null)}>Готово</Button>
            </Group>
          </Stack>
        ) : null}
      </Modal>

      <Modal
        opened={bindModalOpen && Boolean(unmatchedBarcode)}
        onClose={() => {
          if (!bindBusyId) setBindModalOpen(false)
        }}
        title="Прив’язати штрихкод до товару"
        size="md"
        centered
      >
        {unmatchedBarcode ? (
          <Stack gap="sm">
            <Text size="sm" c="dimmed">
              Штрихкод{' '}
              <Text span fw={700} ff="monospace" c="dark">
                {unmatchedBarcode.code}
              </Text>{' '}
              збережеться в картці обраного товару, і позиція одразу додасться в кошик.
            </Text>

            <TextInput
              placeholder="Введіть назву, бренд або артикул товару…"
              leftSection={<IconBarcode size={16} />}
              rightSection={
                bindQuery ? (
                  <CloseButton
                    size="sm"
                    aria-label="Очистити пошук товару"
                    onClick={() => {
                      setBindQuery('')
                      setBindResults([])
                      setBindLoading(false)
                      setBindError('')
                    }}
                  />
                ) : null
              }
              value={bindQuery}
              onChange={(e) => {
                const next = e.currentTarget.value
                setBindQuery(next)
                setBindError('')
                if (next.trim().length < 2) {
                  setBindResults([])
                  setBindLoading(false)
                }
              }}
              data-autofocus
            />

            {bindError ? (
              <Alert color="red" variant="light" py={8}>
                <Text size="xs">{bindError}</Text>
              </Alert>
            ) : null}

            {bindLoading ? (
              <Text size="xs" c="dimmed">
                Пошук товарів…
              </Text>
            ) : bindQuery.trim().length >= 2 && bindResults.length === 0 ? (
              <Text size="xs" c="dimmed">
                Нічого не знайдено. Спробуйте іншу частину назви або артикул.
              </Text>
            ) : bindResults.length > 0 ? (
              <Stack gap={6} mah={320} style={{ overflowY: 'auto' }}>
                {bindResults.map((item) => (
                  <button
                    key={item.id}
                    type="button"
                    className="pos-lookup-row"
                    disabled={Boolean(bindBusyId)}
                    onClick={() => void handleBindBarcodeToProduct(item)}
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
                        {item.barcode ? <span>Поточний ШК: {item.barcode}</span> : null}
                      </div>
                    </div>
                    <div className="pos-lookup-right">
                      <div className="pos-lookup-price">{formatMoney(item.price)} ₴</div>
                      <div className="pos-lookup-stock" data-empty={item.stock <= 0}>
                        {bindBusyId === item.id ? 'Збереження…' : `Залишок: ${formatQty(item.stock)} ${item.unit}`}
                      </div>
                    </div>
                  </button>
                ))}
              </Stack>
            ) : null}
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

      <LeaveGuard
        when={cart.length > 0 && !completedSale}
        message="У кошику каси є неоформлені товари. Піти зі сторінки та очистити кошик?"
      />
    </>
  )
}
