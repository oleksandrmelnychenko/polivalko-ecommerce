import { ProductCode, ProductMeta } from '@/shared/ui/ProductCode'
import {
  ActionIcon,
  Alert,
  Button,
  CloseButton,
  Drawer,
  Group,
  Modal,
  NumberInput,
  type NumberInputProps,
  SegmentedControl,
  Select,
  Stack,
  Switch,
  Text,
  TextInput,
  Tooltip,
} from '@mantine/core'
import { useMediaQuery } from '@mantine/hooks'
import {
  IconArrowBackUp,
  IconArrowsExchange,
  IconBarcode,
  IconBell,
  IconBellRinging,
  IconBuildingWarehouse,
  IconCash,
  IconCheck,
  IconChevronDown,
  IconChevronLeft,
  IconChevronRight,
  IconChevronUp,
  IconCreditCard,
  IconDiscount,
  IconDots,
  IconExternalLink,
  IconFileInvoice,
  IconGift,
  IconHistory,
  IconLayoutGrid,
  IconLink,
  IconLock,
  IconLockOpen,
  IconMinus,
  IconPackage,
  IconPlus,
  IconPrinter,
  IconReceiptOff,
  IconRefresh,
  IconReportMoney,
  IconSearch,
  IconShieldCheck,
  IconShoppingBag,
  IconShoppingCart,
  IconTrash,
  IconVolume,
  IconVolumeOff,
  IconWallet,
  IconX,
} from '@tabler/icons-react'
import { type ReactNode, lazy, memo, Suspense, useCallback, useEffect, useEffectEvent, useMemo, useRef, useState } from 'react'
import { useSearchParams } from 'react-router-dom'
import { usePermissions } from '@/features/auth'
import { withCsrf } from '@/shared/api/csrf'
import { fieldErrors, problemMessage } from '@/shared/api/problem'
import { useApiQuery } from '@/shared/api/useApiQuery'
import { PermissionKeys } from '@/shared/auth/permissionKeys'
import { AppDateInput } from '@/shared/ui/AppDateInput'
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
  getPosStoreShift,
  listPosDebtors,
  listPosReminders,
  lookupPosCertificate,
  lookupPosProducts,
  openPosShift,
  retryPosFiscalize,
  retryPosReturnFiscalize,
  searchPosSales,
  type PosCategory,
  type PosClient,
  type PosGiftCertificate,
  type PosLookupItem,
  type PosPickupOrder,
  type PosRecentReturn,
  type PosRecentSale,
  type PosRegisterContext,
  type PosReturnResult,
  type PosSaleResult,
  type PosSalesSearchPage,
  type PosShiftStatus,
  type PosStoreShiftState,
} from './posApi'
import { usePosScans } from './usePosScans'
import {
  formatPosDateTime,
  formatPosMoney,
  formatPosQty,
  printThermalReceipt,
  resolveFiscalReceiptLinks,
  type ThermalWidth,
} from './posPrint'
import { parsePosNumberInput, toPosDiscount, toPosMoney } from './posNumberInput'
import { playScanError, playScanSuccess } from './posSound'
import { PosCatalogGrid } from './PosCatalogGrid'
import { PosCategoriesSidebar } from './PosCategoriesSidebar'
import { PosClientPhoneCard } from './PosClientPhoneCard'
import type { ReminderDraftSeed } from './PosRemindersPanel'
import type { ShiftModalTab } from './PosShiftAndCashModal'
import { PosTerminalCard, type PosTerminalHandle } from './PosTerminalCard'
import { manualCatalogMatch } from './barcodeScanner'
import { useBarcodeScanner, useSearchInputScanner } from './useBarcodeScanner'
import './pos.css'

const PosDebtRepaymentModal = lazy(() =>
  import('./PosDebtRepaymentModal').then((m) => ({ default: m.PosDebtRepaymentModal })),
)
const PosGiftCertificatesModal = lazy(() =>
  import('./PosGiftCertificatesModal').then((m) => ({ default: m.PosGiftCertificatesModal })),
)
const PosReminderEditorModal = lazy(() =>
  import('./PosRemindersPanel').then((m) => ({ default: m.PosReminderEditorModal })),
)
const PosRemindersPanel = lazy(() =>
  import('./PosRemindersPanel').then((m) => ({ default: m.PosRemindersPanel })),
)
const PosShiftAndCashModal = lazy(() =>
  import('./PosShiftAndCashModal').then((m) => ({ default: m.PosShiftAndCashModal })),
)

type PaymentMode = 'cash' | 'card' | 'mixed' | 'debt'
type ReturnPayMode = 'cash' | 'card' | 'mixed'
type CenterTab = 'catalog' | 'recent' | 'reminders'
type SalesFilter = 'all' | 'cash' | 'card' | 'debt' | 'certificate' | 'returned' | 'fiscal' | 'non_fiscal'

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

const formatMoney = formatPosMoney
const formatQty = formatPosQty
const formatReceiptDateTime = formatPosDateTime

function newOperationId(): string {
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
      return { text: 'Немає даних', tone: 'neutral' }
  }
}

function ukCount(n: number, one: string, few: string, many: string): string {
  const mod100 = Math.abs(n) % 100
  const mod10 = mod100 % 10
  if (mod100 >= 11 && mod100 <= 19) return `${n} ${many}`
  if (mod10 === 1) return `${n} ${one}`
  if (mod10 >= 2 && mod10 <= 4) return `${n} ${few}`
  return `${n} ${many}`
}

function parseMoneyFieldValue(val: string | number): number | '' | null {
  if (val === '') return ''
  if (typeof val === 'number') return Number.isFinite(val) ? val : null
  const normalized = val.replace(/\s+/g, '').replace(',', '.').trim()
  if (!normalized) return ''
  const parsed = Number(normalized)
  return Number.isFinite(parsed) ? parsed : null
}

function paymentSummaryText(
  cashAmount: number,
  cardAmount: number,
  debtAmount = 0,
  giftCertificateAmount = 0,
  giftCertificateCode?: string | null,
): string {
  const parts: string[] = []
  if (cashAmount > 0) parts.push(`Готівка ${formatMoney(cashAmount)} ₴`)
  if (cardAmount > 0) parts.push(`Картка ${formatMoney(cardAmount)} ₴`)
  if (giftCertificateAmount > 0) {
    parts.push(`Сертифікат${giftCertificateCode ? ` ${giftCertificateCode}` : ''} ${formatMoney(giftCertificateAmount)} ₴`)
  }
  if (debtAmount > 0) parts.push(`У борг ${formatMoney(debtAmount)} ₴`)
  return parts.length > 0 ? parts.join(' + ') : '0,00 ₴'
}

function returnPaymentSummaryText(cashAmount: number, cardAmount: number, debtOffsetAmount = 0): string {
  const parts: string[] = []
  if (cashAmount > 0) parts.push(`Готівка ${formatMoney(cashAmount)} ₴`)
  if (cardAmount > 0) parts.push(`Картка ${formatMoney(cardAmount)} ₴`)
  if (debtOffsetAmount > 0) parts.push(`У рахунок боргу ${formatMoney(debtOffsetAmount)} ₴`)
  return parts.length > 0 ? parts.join(' + ') : '0,00 ₴'
}

function pickupOrderBlockReason(order: PosPickupOrder): string | null {
  const st = order.status.toLowerCase()
  const pay = order.paymentStatus.toLowerCase()
  if (st === 'cancelled') return 'Це замовлення скасовано і не може бути видане через касу.'
  if (st === 'completed') return 'Це замовлення вже завершено.'
  if (st === 'shipped') return 'Це замовлення вже видали зі складу — завершіть його на сторінці замовлення.'
  if (pay === 'succeeded' || pay === 'partiallyrefunded' || pay === 'refunded') {
    return 'Замовлення вже оплачене онлайн — позначте видачу на сторінці замовлення, щоб не взяти гроші двічі.'
  }
  return null
}

// Restore the pre-scan value if the scanner landed in a quantity, discount or payment field.
function SaleNumberInput({ onScan, ...props }: NumberInputProps & { onScan: (code: string) => void }) {
  const before = useRef(props.value)
  const { handleInputKeyDown, finishBurst } = useSearchInputScanner({
    onBurstStart: () => { before.current = props.value },
    onHardwareScan: code => {
      props.onChange?.(before.current ?? '')
      onScan(code)
    },
  })
  return (
    <NumberInput
      {...props}
      onKeyDown={handleInputKeyDown}
      onBlur={event => { finishBurst(); props.onBlur?.(event) }}
    />
  )
}

const PosCartRow = memo(function PosCartRow({ item, normalizedDiscount, updateCartQty, updateCartPrice, removeCartItem, onScan }: {
  onScan: (code: string) => void
  item: CartItem
  normalizedDiscount: number
  updateCartQty: (productId: string, quantity: number) => void
  updateCartPrice: (productId: string, price: number) => void
  removeCartItem: (productId: string) => void
}) {
  const netPrice = discountedUnitPrice(item.price, normalizedDiscount)
  const lineTotal = computeLineTotal(item.quantity, netPrice)
  const exceedsStock = item.quantity > item.stock
  return (
    <div className="pos-cart-row pos-cart-row-compact">
      <div className="pos-cart-compact-top">
        <div style={{ minWidth: 0 }}>
          <div className="pos-cart-item-title">{item.name}</div>
          <div className="pos-cart-item-sub">
            <ProductMeta id={item.productId} sku={item.sku} />
            <span className={exceedsStock ? 'pos-cart-item-warn' : undefined}>
              На складі: {formatQty(item.stock)} {item.unit}
            </span>
            {normalizedDiscount > 0 ? (
              <span className="pos-cart-item-discount">−{normalizedDiscount}%</span>
            ) : null}
          </div>
        </div>
        <button
          type="button"
          className="pos-cart-remove-btn"
          aria-label={`Прибрати ${item.name}`}
          title="Прибрати з чека"
          onClick={() => removeCartItem(item.productId)}
        >
          <IconTrash size={14} />
        </button>
      </div>

      <div className="pos-cart-compact-bottom">
        <div className="pos-qty-stepper">
          <button
            type="button"
            className="pos-qty-btn"
            aria-label={`Зменшити кількість ${item.name}`}
            onClick={() =>
              item.quantity <= 1
                ? removeCartItem(item.productId)
                : updateCartQty(item.productId, roundQty(item.quantity - 1))
            }
          >
            <IconMinus size={12} stroke={2.1} />
          </button>
          <SaleNumberInput
            onScan={onScan}
            size="xs"
            hideControls
            min={0.001}
            decimalScale={3}
            value={item.quantity}
            onChange={(val) => {
              const parsed = parsePosNumberInput(val)
              if (typeof parsed === 'number' && parsed > 0) updateCartQty(item.productId, parsed)
            }}
            className="pos-qty-input"
            aria-label={`Кількість ${item.name}`}
          />
          <button
            type="button"
            className="pos-qty-btn"
            aria-label={`Збільшити кількість ${item.name}`}
            onClick={() => updateCartQty(item.productId, roundQty(item.quantity + 1))}
          >
            <IconPlus size={12} stroke={2.1} />
          </button>
        </div>

        <div className="pos-cart-price-wrap">
          <span className="pos-cart-times" aria-hidden="true">×</span>
          <SaleNumberInput
            onScan={onScan}
            size="xs"
            hideControls
            min={0.01}
            decimalScale={2}
            suffix=" ₴"
            value={item.price}
            onChange={(val) => {
              const parsed = parsePosNumberInput(val)
              if (typeof parsed === 'number' && parsed > 0) updateCartPrice(item.productId, parsed)
            }}
            className="pos-price-input pos-price-input-compact"
            aria-label={`Ціна ${item.name}`}
          />
        </div>

        <div className="pos-line-sum">{formatMoney(lineTotal)} ₴</div>
      </div>
    </div>
  )
})

function PosToolPanel({ compact, opened, title, onClose, children }: {
  compact: boolean
  opened: boolean
  title: string
  onClose: () => void
  children: ReactNode
}) {
  if (!compact) return children
  return (
    <Drawer
      position="bottom"
      size="fit-content"
      radius="lg"
      opened={opened}
      title={title}
      onClose={onClose}
      closeButtonProps={{ 'aria-label': 'Закрити' }}
      classNames={{ content: 'pos-mobile-sheet', body: 'pos-sheet-body' }}
    >
      {children}
    </Drawer>
  )
}

export function PosPage() {
  const { can, isSuperuser } = usePermissions()
  const canSell =
    can(PermissionKeys.Accounting.Edit) &&
    can(PermissionKeys.Accounting.Post) &&
    (can(PermissionKeys.Accounting.Pay) || can(PermissionKeys.Accounting.PosSales))
  const canManageCash = can(PermissionKeys.Accounting.Pay)
  const canManageShift = canManageCash || can(PermissionKeys.Accounting.PosSales)
  const canBindBarcode = can(PermissionKeys.Catalog.EditProducts)

  const [searchParams, setSearchParams] = useSearchParams()
  const orderIdParam = searchParams.get('orderId')?.trim() || ''

  const contextQuery = useApiQuery(isSuperuser ? 'pos-context:admin' : 'pos-context:staff', () => getPosContext(), { staleTime: 30_000 })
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
  const [keyboardIndex, setKeyboardIndex] = useState<number | null>(null)
  const catalogRef = useRef<HTMLElement>(null)

  const [mobilePanel, setMobilePanel] = useState<'products' | 'cart' | 'payment'>('products')
  const compact = useMediaQuery('(max-width: 820px)') ?? false
  const [mobileSheet, setMobileSheet] = useState<'categories' | 'operations' | null>(null)
  if (!compact && mobileSheet !== null) setMobileSheet(null)
  const sheetOpen = compact && mobileSheet !== null
  const closeSheet = useCallback(() => setMobileSheet(null), [])
  const mobileNav = useRef<HTMLDivElement>(null)
  useEffect(() => {
    const nav = mobileNav.current
    if (nav?.offsetHeight && nav.parentElement) nav.parentElement.scrollTop = 0
  }, [mobilePanel])
  const [cart, setCart] = useState<CartItem[]>([])
  const [saleId, setSaleId] = useState<string>(() => newOperationId())
  const [selectedClient, setSelectedClient] = useState<PosClient | null>(null)
  const [forceClientSearchNonce, setForceClientSearchNonce] = useState(0)
  const [discountPercent, setDiscountPercent] = useState<number>(0)
  const [paymentMode, setPaymentMode] = useState<PaymentMode>('cash')
  const [cashTendered, setCashTendered] = useState<number | ''>('')
  const [mixedCash, setMixedCash] = useState<number>(0)
  const [mixedDraft, setMixedDraft] = useState<{ field: 'cash' | 'card'; value: number | '' } | null>(null)
  const [debtPrepayCash, setDebtPrepayCash] = useState<number>(0)
  const [debtPrepayCard, setDebtPrepayCard] = useState<number>(0)
  const [certPanelOpen, setCertPanelOpen] = useState(false)
  const [certCodeInput, setCertCodeInput] = useState('')
  const [certLookupLoading, setCertLookupLoading] = useState(false)
  const [certLookupError, setCertLookupError] = useState('')
  const [appliedCert, setAppliedCert] = useState<PosGiftCertificate | null>(null)
  const [issueFiscalReceipt, setIssueFiscalReceipt] = useState(true)
  const [submitting, setSubmitting] = useState(false)
  const [submitError, setSubmitError] = useState('')

  // POS Operations & Modals state
  const [debtModalOpen, setDebtModalOpen] = useState(false)
  const [debtModalPartnerId, setDebtModalPartnerId] = useState<string | null>(null)
  const [shiftModalOpen, setShiftModalOpen] = useState(false)
  const [shiftModalTab, setShiftModalTab] = useState<ShiftModalTab>('shift')
  const [certModalOpen, setCertModalOpen] = useState(false)
  const [reminderModalOpen, setReminderModalOpen] = useState(false)
  const [reminderModalSeed, setReminderModalSeed] = useState<ReminderDraftSeed | null>(null)
  const [remindersFilterQuery, setRemindersFilterQuery] = useState('')
  const [remindersRefreshNonce, setRemindersRefreshNonce] = useState(0)
  const [dueRemindersCount, setDueRemindersCount] = useState(0)
  const [reminderBannerDismissed, setReminderBannerDismissed] = useState(false)
  const [debtorsCount, setDebtorsCount] = useState(0)
  const [storeShiftState, setStoreShiftState] = useState<PosStoreShiftState | null>(null)
  const [opsRefreshNonce, setOpsRefreshNonce] = useState(0)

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
  const [returnPayMode, setReturnPayMode] = useState<ReturnPayMode>('cash')
  const [returnMixedCash, setReturnMixedCash] = useState<number>(0)
  const [returnMixedDraft, setReturnMixedDraft] = useState<{ field: 'cash' | 'card'; value: number | '' } | null>(null)
  const [returnReason, setReturnReason] = useState('')
  const [returnFiscal, setReturnFiscal] = useState(true)
  const [returnSubmitting, setReturnSubmitting] = useState(false)
  const [returnError, setReturnError] = useState('')
  const [completedReturn, setCompletedReturn] = useState<PosReturnResult | null>(null)
  const [retryingReturnFiscal, setRetryingReturnFiscal] = useState(false)

  // Cashier catalog & categories state
  const [selectedCategoryId, setSelectedCategoryId] = useState<string | null>(null)
  const [inStockOnly, setInStockOnly] = useState(false)
  const [centerTab, selectTab] = useState<CenterTab>('catalog')
  const [receiptDraft, setReceiptDraft] = useState('')
  const [receiptNumber, setReceiptNumber] = useState('')
  const setCenterTab = useCallback((tab: CenterTab) => {
    if (tab !== 'recent') {
      setReceiptDraft('')
      setReceiptNumber('')
    }
    selectTab(tab)
  }, [])
  const [catalogItems, setCatalogItems] = useState<PosLookupItem[]>([])
  const [catalogTotal, setCatalogTotal] = useState(0)
  const [catalogPage, setCatalogPage] = useState(1)
  const [pendingEnter, setPendingEnter] = useState<string | null>(null)
  const [catalogResultKey, setCatalogResultKey] = useState<string | null>(null)
  const [catalogError, setCatalogError] = useState(false)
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

  const categoriesQuery = useApiQuery('pos:categories', () => getPosCategories(), { staleTime: 180_000 })
  const categories = useMemo<PosCategory[]>(() => categoriesQuery.data ?? [], [categoriesQuery.data])

  const scannerRef = useRef<HTMLInputElement>(null)
  const focusScanner = useCallback(() => {
    // Keep the touch keyboard closed until the cashier taps the search input.
    if (!window.matchMedia('(pointer: coarse)').matches) scannerRef.current?.focus({ preventScroll: true })
  }, [])
  const catalogGenRef = useRef(0)
  const loadMoreControllerRef = useRef<AbortController | null>(null)
  const [recentSearch, setRecentSearch] = useState('')
  const [recentFilter, setRecentFilter] = useState<SalesFilter>('all')
  const [recentFrom, setRecentFrom] = useState('')
  const [recentTo, setRecentTo] = useState('')
  const [recentPage, setRecentPage] = useState(1)
  const [salesPage, setSalesPage] = useState<PosSalesSearchPage | null>(null)
  const [salesLoading, setSalesLoading] = useState(false)
  const [salesRefreshNonce, setSalesRefreshNonce] = useState(0)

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

  const posEligibleRegisters = useMemo<PosRegisterContext[]>(
    () => (context?.registers ?? []).filter((r) => r.enabled && (!r.isEcommerce || r.activeInPos)),
    [context?.registers],
  )

  const selectableRegisters = activeRegisters

  const canFiscalizeForOrg = useCallback(
    (targetOrgId: string | null | undefined, preferredRegisterId?: string | null): boolean => {
      const regs = context?.registers ?? []
      if (preferredRegisterId) {
        const exact = regs.find((r) => r.id === preferredRegisterId)
        if (exact) {
          return exact.enabled && (!targetOrgId || exact.orgId === targetOrgId)
        }
      }
      if (!targetOrgId) return false
      return regs.some((r) => r.orgId === targetOrgId && r.enabled && (!r.isEcommerce || r.activeInPos))
    },
    [context?.registers],
  )

  // Sync selected register with active POS registers from Header.
  const effectiveRegister = useMemo<PosRegisterContext | null>(() => {
    if (selectableRegisters.length === 0) return null
    if (selectedRegisterId) {
      const found = selectableRegisters.find((r) => r.id === selectedRegisterId)
      if (found) return found
    }
    return selectableRegisters[0]
  }, [selectableRegisters, selectedRegisterId])

  const effectiveOrgId = effectiveRegister?.orgId ?? context?.defaultStockOrgId ?? null
  const effectiveStoreId = selectedStoreId ?? context?.defaultStoreId ?? context?.stores[0]?.id ?? null

  const refreshPosData = useCallback(() => {
    reloadContext()
    setCatalogRefreshNonce((n) => n + 1)
    setOpsRefreshNonce((n) => n + 1)
    setSalesRefreshNonce((n) => n + 1)
    setRemindersRefreshNonce((n) => n + 1)
  }, [reloadContext])

  // Fetch global POS top-bar badges (due reminders & debtors) immediately in parallel with contextQuery.
  useEffect(() => {
    const controller = new AbortController()
    void listPosReminders({ scope: 'due' }, controller.signal)
      .then((res) => {
        if (!controller.signal.aborted && res.data) {
          setDueRemindersCount(res.data.overdueCount + res.data.todayCount)
        }
      })
      .catch(() => {})
    if (isSuperuser) {
      void listPosDebtors(undefined, undefined, controller.signal)
        .then((res) => {
          if (!controller.signal.aborted && res.data) {
            setDebtorsCount(res.data.length)
          }
        })
        .catch(() => {})
    }
    return () => controller.abort()
  }, [opsRefreshNonce, isSuperuser])

  // Fetch store-scoped shift state once org/store/register are known.
  useEffect(() => {
    if (contextQuery.status !== 'ready' || !effectiveOrgId || !effectiveStoreId) return
    const controller = new AbortController()
    void getPosStoreShift(effectiveOrgId, effectiveStoreId, effectiveRegister?.id ?? null, controller.signal)
      .then((res) => {
        if (!controller.signal.aborted && res.data) {
          setStoreShiftState(res.data)
        }
      })
      .catch(() => {})
    return () => controller.abort()
  }, [contextQuery.status, effectiveOrgId, effectiveStoreId, effectiveRegister?.id, opsRefreshNonce])

  // A staff lookup starts only on submit. Keep its results separate from the admin history.
  const lookupActive = !isSuperuser && centerTab === 'recent' && Boolean(receiptNumber)
  const receiptQuery = useApiQuery(
    `pos:receipt:${salesRefreshNonce}:${receiptNumber}`,
    (signal) => searchPosSales({ q: receiptNumber }, signal),
    { enabled: lookupActive && contextQuery.status === 'ready' },
  )

  useEffect(() => {
    if (!isSuperuser || contextQuery.status !== 'ready' || centerTab !== 'recent') return
    const controller = new AbortController()
    const timer = window.setTimeout(async () => {
      setSalesLoading(true)
      try {
        const res = await searchPosSales(
          {
            q: recentSearch,
            from: recentFrom || undefined,
            to: recentTo || undefined,
            filter: recentFilter,
            page: recentPage,
            pageSize: 20,
          },
          controller.signal,
        )
        if (!controller.signal.aborted && res.data) {
          setSalesPage(res.data)
        }
      } catch {
        // Ignore aborted searches.
      } finally {
        if (!controller.signal.aborted) setSalesLoading(false)
      }
    }, recentSearch.trim() ? 180 : 0)

    return () => {
      window.clearTimeout(timer)
      controller.abort()
    }
  }, [
    contextQuery.status,
    centerTab,
    isSuperuser,
    recentSearch,
    recentFrom,
    recentTo,
    recentFilter,
    recentPage,
    salesRefreshNonce,
  ])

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

  // Only results for the current search, filters and warehouse are selectable.
  const searchTerm = query.trim()
  const catalogKey = JSON.stringify([searchTerm, selectedCategoryId, effectiveStoreId, effectiveOrgId, inStockOnly, catalogRefreshNonce])
  const catalogLoading = catalogResultKey !== catalogKey

  useEffect(() => () => loadMoreControllerRef.current?.abort(), [])

  const handleLoadMoreCatalog = useCallback(async () => {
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
          orgId: effectiveOrgId,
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
        setCatalogLoadingMore(false)
      }
    }
  }, [
    catalogItems.length,
    catalogLoadingMore,
    catalogPage,
    catalogTotal,
    effectiveOrgId,
    effectiveStoreId,
    inStockOnly,
    query,
    selectedCategoryId,
  ])

  const handleToggleInStockOnly = useCallback(() => {
    setKeyboardIndex(null)
    setInStockOnly((v) => !v)
  }, [])

  const handleLoadMoreCatalogClick = useCallback(() => {
    void handleLoadMoreCatalog()
  }, [handleLoadMoreCatalog])

  // Fetch Checkbox shift status whenever selected register changes.
  const activeShiftRegisterId = effectiveRegister?.enabled ? effectiveRegister.id : null

  const refreshShift = useCallback(() => {
    setShiftReloadNonce((n) => n + 1)
  }, [])

  useEffect(() => {
    if (!activeShiftRegisterId) return
    const controller = new AbortController()
    const registerId = activeShiftRegisterId
    void getPosShift(registerId, controller.signal)
      .then((res) => {
        if (controller.signal.aborted) return
        if (res.data) {
          setShiftState({ registerId, data: res.data, error: '' })
        } else {
          setShiftState({
            registerId,
            data: null,
            error: problemMessage(res.error, 'Не вдалося перевірити стан касової зміни.'),
          })
        }
      })
      .catch(() => {
        if (controller.signal.aborted) return
        setShiftState({ registerId, data: null, error: 'Немає зв’язку із сервісом чеків.' })
      })
    return () => {
      controller.abort()
    }
  }, [activeShiftRegisterId, shiftReloadNonce])

  useEffect(() => {
    pickupLookupContextRef.current = {
      storeId: effectiveStoreId,
      orgId: effectiveOrgId,
    }
  }, [effectiveStoreId, effectiveOrgId])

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
        setPaymentMode('cash')
        setMixedDraft(null)
        setIssueFiscalReceipt(true)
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
        setMobilePanel('cart')

        // Enrich barcode/unit/live stock in background without overwriting order price/quantity.
        // Deduplicate SKUs and cap concurrency to avoid request storms on large orders.
        const { storeId: lookupStoreId, orgId: lookupOrgId } = pickupLookupContextRef.current
        const itemsBySku = new Map<string, string[]>()
        for (const item of order.items) {
          if (!item.sku) continue
          const existing = itemsBySku.get(item.sku)
          if (existing) existing.push(item.productId)
          else itemsBySku.set(item.sku, [item.productId])
        }
        const skuEntries = [...itemsBySku.entries()]
        const enrichedById = new Map<string, PosLookupItem>()
        const ENRICH_CONCURRENCY = 4
        for (let i = 0; i < skuEntries.length && !cancelled; i += ENRICH_CONCURRENCY) {
          const batch = skuEntries.slice(i, i + ENRICH_CONCURRENCY)
          await Promise.all(
            batch.map(async ([sku, productIds]) => {
              try {
                const lookup = await lookupPosProducts(sku, lookupStoreId, lookupOrgId, controller.signal)
                if (!lookup.data) return
                for (const pid of productIds) {
                  const match = lookup.data.find((x) => x.id === pid)
                  if (match) enrichedById.set(pid, match)
                }
              } catch {
                // Best-effort enrichment.
              }
            }),
          )
        }
        if (cancelled) return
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
      if (clearCartToo) {
        setCart([])
        setSaleId(newOperationId())
        setScanFeedback(null)
      }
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
    if (contextQuery.status === 'ready') focusScanner()
  }, [contextQuery.status, focusScanner])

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
        setKeyboardIndex(null)
        focusScanner()
      }
    },
    [focusScanner],
  )

  const addScannedItem = useCallback((item: PosLookupItem, quantity: number, code: string) => {
    addItemToCart(item, { keepSearch: true, quantity })
    if (soundEnabled) playScanSuccess()
    showScanFeedback('ok', '+' + formatQty(quantity) + ' ' + item.name, code)
  }, [addItemToCart, soundEnabled, showScanFeedback])

  const requestScanReview = useCallback(() => {
    setScanFeedback(null)
    setKeyboardIndex(null)
    setMobilePanel('products')
    setCenterTab('catalog')
    if (soundEnabled) playScanError()
  }, [setCenterTab, soundEnabled])

  const { scan, pending, review, reviewCount, dismiss } = usePosScans({
    saleId,
    storeId: effectiveStoreId,
    orgId: effectiveOrgId,
    registerId: effectiveRegister?.id ?? null,
    onAdd: addScannedItem,
    onReview: requestScanReview,
  })
  const unmatchedBarcode = review?.bindable ? review : null
  const choices = review?.kind === 'choose' && !searchTerm ? review : null
  const visibleItems = choices?.items ?? (catalogLoading || catalogError ? [] : catalogItems)
  const selecting = centerTab === 'catalog' && Boolean(choices || searchTerm)
  const selectedItem = selecting && keyboardIndex !== null ? visibleItems[keyboardIndex] : undefined
  const scannerEnabled = contextQuery.status === 'ready' && !submitting && !pickupLoading &&
    !completedSale && !returnTarget && !completedReturn && !bindModalOpen && !debtModalOpen &&
    !shiftModalOpen && !certModalOpen && !reminderModalOpen && !confirmCloseShift && !sheetOpen

  useEffect(() => {
    if (catalogRef.current) catalogRef.current.scrollTop = 0
  }, [catalogKey, choices])

  if (pendingEnter !== null && (pendingEnter !== catalogKey || !scannerEnabled || centerTab !== 'catalog' || choices)) {
    setPendingEnter(null)
  }

  const changeSearch = useCallback((value: string) => {
    setKeyboardIndex(null)
    setPendingEnter(null)
    setQuery(value)
    setCenterTab('catalog')
  }, [setCenterTab])

  const handleCatalogAddProduct = useCallback((item: PosLookupItem) => {
    if (submitting) return
    if (choices) {
      dismiss()
      setKeyboardIndex(null)
      addScannedItem(item, choices.quantity, choices.code)
    } else {
      addItemToCart(item, { keepSearch: true })
    }
    focusScanner()
  }, [addItemToCart, addScannedItem, choices, dismiss, focusScanner, submitting])

  const handleHardwareBarcodeScan = useCallback((code: string) => {
    if (sheetOpen) {
      notifyError('Закрийте меню каси й відскануйте товар ще раз.')
      return
    }
    if (!scannerEnabled) return
    setMobilePanel('products')
    changeSearch('')
    setScanFeedback(null)
    focusScanner()
    void scan(code)
  }, [changeSearch, focusScanner, scan, scannerEnabled, sheetOpen])

  const { handleInputKeyDown: handleScannerInputBurstKeyDown, resetBurst, finishBurst } = useSearchInputScanner({
    onHardwareScan: handleHardwareBarcodeScan,
  })
  // Consume the scanner suffix even in the menu so Enter cannot activate the focused action.
  useBarcodeScanner({ enabled: scannerEnabled || sheetOpen, onScan: handleHardwareBarcodeScan })

  const commitCatalogEnter = (items: PosLookupItem[]) => {
    if (!items.length) return
    const match = manualCatalogMatch(items, searchTerm)
    if (match) {
      handleCatalogAddProduct(match)
      changeSearch('')
    } else {
      setKeyboardIndex(0)
    }
  }

  const handleScannerEnter = () => {
    if (selectedItem) {
      handleCatalogAddProduct(selectedItem)
      return
    }
    if (choices && !selectedItem) {
      setKeyboardIndex(0)
      return
    }
    if (!searchTerm) return
    if (catalogLoading) {
      setPendingEnter(catalogKey)
      return
    }
    if (!catalogError) commitCatalogEnter(visibleItems)
  }

  // Consume the queued Enter in the matching catalog request, never in a later search.
  const finishCatalogEnter = useEffectEvent((key: string, items: PosLookupItem[]) => {
    if (pendingEnter !== key) return
    setPendingEnter(null)
    if (catalogKey === key && scannerEnabled && centerTab === 'catalog' && !choices &&
        scannerRef.current === document.activeElement) {
      commitCatalogEnter(items)
    }
  })

  useEffect(() => {
    if (contextQuery.status !== 'ready' || centerTab !== 'catalog' || !catalogLoading) return
    const gen = ++catalogGenRef.current
    loadMoreControllerRef.current?.abort()
    const controller = new AbortController()
    const timer = window.setTimeout(async () => {
      try {
        const res = await getPosCatalog({
          categoryId: selectedCategoryId,
          q: searchTerm || undefined,
          storeId: effectiveStoreId,
          orgId: effectiveOrgId,
          inStockOnly,
          page: 1,
          pageSize: 36,
        }, controller.signal)
        if (controller.signal.aborted || gen !== catalogGenRef.current) return
        setCatalogItems(res.data?.items ?? [])
        setCatalogTotal(res.data?.total ?? 0)
        setCatalogPage(1)
        setCatalogError(!res.data)
        finishCatalogEnter(catalogKey, res.data?.items ?? [])
      } catch {
        if (!controller.signal.aborted && gen === catalogGenRef.current) {
          setCatalogError(true)
          setPendingEnter(null)
        }
      } finally {
        if (!controller.signal.aborted && gen === catalogGenRef.current) {
          setCatalogResultKey(catalogKey)
          setCatalogLoadingMore(false)
        }
      }
    }, searchTerm ? 180 : 0)
    return () => {
      window.clearTimeout(timer)
      controller.abort()
    }
  }, [catalogKey, catalogLoading, contextQuery.status, centerTab, selectedCategoryId, searchTerm, effectiveStoreId, effectiveOrgId, inStockOnly])

  // Debounced product search inside the quick barcode-binding modal.
  useEffect(() => {
    if (!bindModalOpen) return
    const trimmed = bindQuery.trim()
    if (trimmed.length < 2) return

    const controller = new AbortController()
    const timer = window.setTimeout(async () => {
      setBindLoading(true)
      try {
        const res = await lookupPosProducts(trimmed, effectiveStoreId, effectiveOrgId, controller.signal)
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
  }, [bindModalOpen, bindQuery, effectiveOrgId, effectiveStoreId])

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
          setBindError(problemMessage(res.error, 'Не вдалося зберегти штрихкод для товару.'))
          return
        }
        const boundCode = res.data.barcode
        addItemToCart({ ...item, barcode: boundCode }, { quantity: unmatchedBarcode.quantity })
        if (soundEnabled) playScanSuccess()
        showScanFeedback('ok', `Збережено й додано: ${item.name}`, boundCode)
        notifySuccess(`Штрихкод ${boundCode} збережено для товару «${item.name}».`)
        dismiss()
        setBindModalOpen(false)
        setCatalogRefreshNonce((n) => n + 1)
      } finally {
        setBindBusyId(null)
      }
    },
    [addItemToCart, bindBusyId, dismiss, showScanFeedback, soundEnabled, unmatchedBarcode],
  )

  const updateCartQty = useCallback((productId: string, nextQty: number) => {
    if (!Number.isFinite(nextQty) || nextQty <= 0) return
    setCart((prev) =>
      prev.map((item) => (item.productId === productId ? { ...item, quantity: roundQty(nextQty) } : item)),
    )
  }, [])

  const updateCartPrice = useCallback((productId: string, nextPrice: number) => {
    if (!Number.isFinite(nextPrice) || nextPrice < 0) return
    setCart((prev) =>
      prev.map((item) => (item.productId === productId ? { ...item, price: roundMoney(nextPrice) } : item)),
    )
  }, [])

  const removeCartItem = useCallback((productId: string) => {
    setCart((prev) => prev.filter((item) => item.productId !== productId))
  }, [])

  const handleSelectClient = useCallback(
    (client: PosClient | null) => {
      setSelectedClient(client)
      setSubmitError('')
      if (client) {
        setDiscountPercent(client.discountPercent)
      } else {
        setDiscountPercent(0)
        if (paymentMode === 'debt') {
          setPaymentMode('cash')
          setDebtPrepayCash(0)
          setDebtPrepayCard(0)
          setIssueFiscalReceipt(true)
        }
      }
    },
    [paymentMode],
  )

  const openDebtModal = useCallback((partnerId?: string | null) => {
    setDebtModalPartnerId(partnerId ?? null)
    setDebtModalOpen(true)
  }, [])

  const handleSelectSidebarCategory = useCallback((nextId: string | null) => {
    setKeyboardIndex(null)
    setMobileSheet(null)
    setSelectedCategoryId(nextId)
    setCenterTab('catalog')
  }, [setCenterTab])

  const handleOpenClientReminders = useCallback((client: PosClient) => {
    setRemindersFilterQuery(client.phone || client.title)
    setCenterTab('reminders')
  }, [setCenterTab])

  const openShiftModal = useCallback((initial: ShiftModalTab) => {
    setShiftModalTab(initial)
    setShiftModalOpen(true)
  }, [])

  const openReminderForSale = useCallback((sale: Pick<PosRecentSale, 'documentId' | 'number' | 'partnerId' | 'partnerTitle' | 'partnerPhone'> & { lines: { name: string }[] | null }) => {
    const isWalkIn = !sale.partnerId || sale.partnerId === context?.walkInPartnerId
    const topItems = (sale.lines ?? []).slice(0, 3).map((l) => l.name).join(', ')
    setReminderModalSeed({
      partnerId: isWalkIn ? null : sale.partnerId,
      clientName: isWalkIn ? '' : sale.partnerTitle,
      phone: sale.partnerPhone ?? '',
      title: 'Повторне внесення / обробка',
      note: topItems ? `Покупка за чеком ${sale.number}: ${topItems}` : `Покупка за чеком ${sale.number}`,
      saleDocumentId: sale.documentId,
      saleNumber: sale.number,
    })
    setReminderModalOpen(true)
  }, [context?.walkInPartnerId])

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

  const applyCertificateToCart = useCallback(
    (cert: PosGiftCertificate) => {
      setAppliedCert(cert)
      setCertCodeInput(cert.code)
      setCertPanelOpen(false)
      setCertLookupError('')
      if (paymentMode === 'debt' && grandTotal > 0 && cert.remainingAmount >= grandTotal) {
        setPaymentMode('cash')
        setDebtPrepayCash(0)
        setDebtPrepayCard(0)
        setIssueFiscalReceipt(true)
      }
    },
    [paymentMode, grandTotal],
  )

  const handleLookupCertificate = useCallback(async () => {
    const code = certCodeInput.trim()
    if (!code || certLookupLoading) return
    setCertLookupLoading(true)
    setCertLookupError('')
    try {
      const res = await lookupPosCertificate(code)
      if (!res.data) {
        setCertLookupError(problemMessage(res.error, 'Сертифікат із таким кодом не знайдено.'))
        return
      }
      if (!res.data.usable) {
        setCertLookupError(res.data.blockReason || 'Сертифікат недійсний або вже використаний.')
        return
      }
      applyCertificateToCart(res.data.certificate)
      notifySuccess(
        `Сертифікат ${res.data.certificate.code} застосовано (доступно ${formatMoney(res.data.certificate.remainingAmount)} ₴).`,
      )
    } finally {
      setCertLookupLoading(false)
    }
  }, [certCodeInput, certLookupLoading, applyCertificateToCart])

  const discountAmount = useMemo(() => roundMoney(Math.max(0, subtotal - grandTotal)), [subtotal, grandTotal])

  const giftCertificateAmount = useMemo(() => {
    if (!appliedCert || grandTotal <= 0) return 0
    return roundMoney(Math.min(grandTotal, Math.max(0, appliedCert.remainingAmount)))
  }, [appliedCert, grandTotal])

  const remainingAfterCert = useMemo(
    () => roundMoney(Math.max(0, grandTotal - giftCertificateAmount)),
    [grandTotal, giftCertificateAmount],
  )

  const cashAmount = useMemo(() => {
    if (remainingAfterCert <= 0) return 0
    if (paymentMode === 'cash') return remainingAfterCert
    if (paymentMode === 'card') return 0
    if (paymentMode === 'mixed') return Math.min(remainingAfterCert, Math.max(0, roundMoney(mixedCash)))
    return Math.min(remainingAfterCert, Math.max(0, roundMoney(debtPrepayCash)))
  }, [paymentMode, remainingAfterCert, mixedCash, debtPrepayCash])

  const cardAmount = useMemo(() => {
    if (remainingAfterCert <= 0) return 0
    if (paymentMode === 'card') return remainingAfterCert
    if (paymentMode === 'cash') return 0
    if (paymentMode === 'mixed') return roundMoney(Math.max(0, remainingAfterCert - cashAmount))
    const maxCard = roundMoney(Math.max(0, remainingAfterCert - cashAmount))
    return Math.min(maxCard, Math.max(0, roundMoney(debtPrepayCard)))
  }, [paymentMode, remainingAfterCert, cashAmount, debtPrepayCard])

  const debtAmount = useMemo(() => {
    if (paymentMode !== 'debt' || remainingAfterCert <= 0) return 0
    return roundMoney(Math.max(0, remainingAfterCert - cashAmount - cardAmount))
  }, [paymentMode, remainingAfterCert, cashAmount, cardAmount])

  const tenderedNumeric =
    typeof cashTendered === 'number' && Number.isFinite(cashTendered) ? cashTendered : remainingAfterCert
  const changeDue =
    paymentMode === 'cash' && remainingAfterCert > 0 ? roundMoney(tenderedNumeric - remainingAfterCert) : 0
  const isCashShort =
    paymentMode === 'cash' && remainingAfterCert > 0 && cashTendered !== '' && tenderedNumeric < remainingAfterCert

  const debtNeedsClient = debtAmount > 0 && !selectedClient
  const pickupBlockedReason = pickupOrder ? pickupOrderBlockReason(pickupOrder) : null
  const missingCashAccount = canManageCash && cashAmount > 0 && !!effectiveRegister?.orgId && !effectiveRegister.cashAccountId
  const missingBankAccount = canManageCash && cardAmount > 0 && !!effectiveRegister?.orgId && !effectiveRegister.bankAccountId
  const effectiveFiscal = issueFiscalReceipt && !!effectiveRegister
  const canCheckout =
    canSell &&
    cart.length > 0 &&
    cart.every((item) => discountedUnitPrice(item.price, normalizedDiscount) > 0 && item.quantity > 0) &&
    grandTotal > 0 &&
    !!effectiveStoreId &&
    !isCashShort &&
    !debtNeedsClient &&
    !missingCashAccount &&
    !missingBankAccount &&
    !pickupBlockedReason &&
    !pickupLoading &&
    pending === 0 &&
    pendingEnter === null &&
    !review &&
    !submitting

  const terminalRef = useRef<PosTerminalHandle | null>(null)

  const handleCheckout = useCallback(async (skipTerminal = false) => {
    if (!canCheckout || !effectiveStoreId) return
    setSubmitting(true)
    setSubmitError('')
    try {
      if (!skipTerminal && cardAmount > 0 && terminalRef.current) {
        const ok = await terminalRef.current.ensureChargedForCheckout(cardAmount)
        if (!ok) return
      }
      const result = await withCsrf((headers) =>
        createPosSale(headers, {
          id: saleId,
          registerId: effectiveRegister?.id ?? null,
          orgId: effectiveOrgId,
          storeId: effectiveStoreId,
          partnerId: selectedClient?.id ?? null,
          lines: cart.map((item) => ({
            productId: item.productId,
            quantity: item.quantity,
            price: item.price,
          })),
          cashAmount,
          cardAmount,
          debtAmount,
          giftCertificateCode: giftCertificateAmount > 0 ? appliedCert?.code ?? null : null,
          giftCertificateAmount,
          shiftId: storeShiftState?.currentShift?.id ?? null,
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
          problemMessage(result.error, 'Не вдалося оформити продаж.')
        setSubmitError(msg)
        notifyError(msg)
        return
      }

      const sale = result.data
      setCompletedSale({
        result: sale,
        changeDue: paymentMode === 'cash' && remainingAfterCert > 0 ? Math.max(0, changeDue) : 0,
      })
      refreshPosData()
      if (sale.fiscalReceipt?.fiscalCode) {
        notifySuccess(`Продаж ${sale.number} оформлено · ДПС ${sale.fiscalReceipt.fiscalCode}`)
      } else if (sale.fiscalError) {
        notifyError(`Продаж ${sale.number} збережено, але не вдалося передати чек у ДПС.`)
      } else if (sale.debtAmount > 0) {
        notifySuccess(`Продаж ${sale.number} оформлено в борг (${formatMoney(sale.debtAmount)} ₴).`)
      } else {
        notifySuccess(`Продаж ${sale.number} оформлено (нефіскальний чек).`)
      }
      if (effectiveRegister && sale.fiscalReceipt) {
        refreshShift()
      }
    } catch {
      const msg = 'Зник зв’язок. Спробуйте ще раз — продаж не задвоїться.'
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
    effectiveOrgId,
    selectedClient?.id,
    cart,
    cashAmount,
    cardAmount,
    debtAmount,
    giftCertificateAmount,
    appliedCert?.code,
    storeShiftState?.currentShift?.id,
    issueFiscalReceipt,
    normalizedDiscount,
    pickupOrder?.number,
    paymentMode,
    remainingAfterCert,
    changeDue,
    refreshPosData,
    refreshShift,
  ])

  const startNewSale = useCallback(() => {
    setCompletedSale(null)
    setCart([])
    setMobilePanel('products')
    setSaleId(newOperationId())
    setSelectedClient(null)
    setDiscountPercent(0)
    setPaymentMode('cash')
    setCashTendered('')
    setMixedCash(0)
    setMixedDraft(null)
    setDebtPrepayCash(0)
    setDebtPrepayCard(0)
    setAppliedCert(null)
    setCertCodeInput('')
    setCertLookupError('')
    setCertPanelOpen(false)
    setIssueFiscalReceipt(true)
    setSubmitError('')
    changeSearch('')
    setScanFeedback(null)
    resetBurst()
    clearPickupOrder(false)
    window.setTimeout(focusScanner, 40)
  }, [changeSearch, clearPickupOrder, focusScanner, resetBurst])

  // Keyboard shortcuts: F9 to checkout, Enter on completed modal for new sale.
  useEffect(() => {
    const onKeyDown = (event: KeyboardEvent) => {
      if (
        sheetOpen ||
        returnTarget ||
        completedReturn ||
        debtModalOpen ||
        shiftModalOpen ||
        certModalOpen ||
        reminderModalOpen ||
        bindModalOpen
      ) {
        return
      }
      if (event.key === 'F9') {
        event.preventDefault()
        if (mobileNav.current?.offsetHeight && mobilePanel !== 'payment') {
          setMobilePanel('payment')
          return
        }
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
  }, [
    completedSale,
    sheetOpen,
    mobilePanel,
    canCheckout,
    handleCheckout,
    retryingFiscal,
    startNewSale,
    returnTarget,
    completedReturn,
    debtModalOpen,
    shiftModalOpen,
    certModalOpen,
    reminderModalOpen,
    bindModalOpen,
  ])

  const handleRetryFiscal = async () => {
    if (!completedSale || retryingFiscal || !canSell) return
    setRetryingFiscal(true)
    try {
      const res = await withCsrf((headers) => retryPosFiscalize(headers, completedSale.result.documentId))
      if (res.data) {
        setCompletedSale({ ...completedSale, result: res.data })
        reloadContext()
        setSalesRefreshNonce((n) => n + 1)
        if (effectiveRegister && res.data.fiscalReceipt) refreshShift()
        if (res.data.fiscalReceipt?.fiscalCode) {
          notifySuccess(`Чек фіскалізовано в ДПС: ${res.data.fiscalReceipt.fiscalCode}`)
        } else if (res.data.fiscalError) {
          notifyError(res.data.fiscalError)
        }
      } else {
        notifyError(problemMessage(res.error, 'Не вдалося передати чек у ДПС.'))
      }
    } finally {
      setRetryingFiscal(false)
    }
  }

  const handleRetryRecentSaleFiscal = async (saleDocId: string) => {
    if (retryingRecentId || !canSell) return
    setRetryingRecentId(saleDocId)
    try {
      const res = await withCsrf((headers) => retryPosFiscalize(headers, saleDocId))
      if (res.data) {
        reloadContext()
        setSalesRefreshNonce((n) => n + 1)
        if (effectiveRegister && res.data.fiscalReceipt) refreshShift()
        if (res.data.fiscalReceipt?.fiscalCode) {
          notifySuccess(`Чек фіскалізовано в ДПС: ${res.data.fiscalReceipt.fiscalCode}`)
        } else if (res.data.fiscalError) {
          notifyError(res.data.fiscalError)
        }
      } else {
        notifyError(problemMessage(res.error, 'Не вдалося передати чек у ДПС.'))
      }
    } finally {
      setRetryingRecentId(null)
    }
  }

  const handleRetryRecentReturnFiscal = async (returnDocId: string) => {
    if (retryingRecentId || !canSell) return
    setRetryingRecentId(returnDocId)
    try {
      const res = await withCsrf((headers) => retryPosReturnFiscalize(headers, returnDocId))
      if (res.data) {
        reloadContext()
        setSalesRefreshNonce((n) => n + 1)
        if (effectiveRegister && res.data.fiscalReceipt) refreshShift()
        if (res.data.fiscalReceipt?.fiscalCode) {
          notifySuccess(`Чек повернення фіскалізовано в ДПС: ${res.data.fiscalReceipt.fiscalCode}`)
        } else if (res.data.fiscalError) {
          notifyError(res.data.fiscalError)
        }
      } else {
        notifyError(problemMessage(res.error, 'Не вдалося видати чек повернення.'))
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
    const defaultMode: ReturnPayMode =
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
    const initialDebtOffset = roundMoney(Math.min(initialReturnTotal, Math.max(0, sale.currentDue ?? 0)))
    const initialMoneyRefund = roundMoney(Math.max(0, initialReturnTotal - initialDebtOffset))

    setReturnTarget(sale)
    setReturnId(newOperationId())
    setReturnQtyMap(initialQtys)
    setReturnPayMode(defaultMode)
    setReturnMixedCash(defaultMode === 'mixed' ? roundMoney(Math.min(initialMoneyRefund, sale.cashAmount)) : 0)
    setReturnMixedDraft(null)
    setReturnReason('')
    setReturnFiscal(
      initialMoneyRefund > 0 &&
        Boolean(sale.fiscalReceipt?.fiscalCode) &&
        canFiscalizeForOrg(sale.orgId, sale.registerId),
    )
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

  const returnDebtOffsetAmount = useMemo(() => {
    const due = Math.max(0, returnTarget?.currentDue ?? 0)
    return roundMoney(Math.min(returnTotal, due))
  }, [returnTarget?.currentDue, returnTotal])

  const returnMoneyRefundTotal = useMemo(
    () => roundMoney(Math.max(0, returnTotal - returnDebtOffsetAmount)),
    [returnTotal, returnDebtOffsetAmount],
  )

  const returnCashAmount = useMemo(() => {
    if (returnMoneyRefundTotal <= 0) return 0
    if (returnPayMode === 'cash') return returnMoneyRefundTotal
    if (returnPayMode === 'card') return 0
    return Math.min(returnMoneyRefundTotal, Math.max(0, roundMoney(returnMixedCash)))
  }, [returnPayMode, returnMoneyRefundTotal, returnMixedCash])

  const returnCardAmount = useMemo(() => {
    if (returnMoneyRefundTotal <= 0) return 0
    if (returnPayMode === 'card') return returnMoneyRefundTotal
    if (returnPayMode === 'cash') return 0
    return roundMoney(Math.max(0, returnMoneyRefundTotal - returnCashAmount))
  }, [returnPayMode, returnMoneyRefundTotal, returnCashAmount])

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
          debtOffsetAmount: returnDebtOffsetAmount,
          issueFiscalReceipt:
            returnFiscal &&
            returnMoneyRefundTotal > 0 &&
            canFiscalizeForOrg(returnTarget.orgId, returnTarget.registerId),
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
        notifySuccess(`Повернення ${ret.number} оформлено · Чек ${ret.fiscalReceipt.fiscalCode}`)
      } else if (ret.fiscalError) {
        notifyError(`Повернення ${ret.number} збережено, але не вдалося видати чек повернення.`)
      } else {
        notifySuccess(`Повернення ${ret.number} оформлено.`)
      }
      if (effectiveRegister && ret.fiscalReceipt) {
        refreshShift()
      }
    } catch {
      const msg = 'Зник зв’язок. Спробуйте ще раз — повернення не задвоїться.'
      setReturnError(msg)
      notifyError(msg)
    } finally {
      setReturnSubmitting(false)
    }
  }

  const handleRetryReturnFiscalModal = async () => {
    if (!completedReturn || retryingReturnFiscal || !canSell) return
    setRetryingReturnFiscal(true)
    try {
      const res = await withCsrf((headers) => retryPosReturnFiscalize(headers, completedReturn.documentId))
      if (res.data) {
        setCompletedReturn(res.data)
        reloadContext()
        setSalesRefreshNonce((n) => n + 1)
        if (effectiveRegister && res.data.fiscalReceipt) refreshShift()
        if (res.data.fiscalReceipt?.fiscalCode) {
          notifySuccess(`Фіскальний чек повернення видано: ${res.data.fiscalReceipt.fiscalCode}`)
        } else if (res.data.fiscalError) {
          notifyError(res.data.fiscalError)
        }
      } else {
        notifyError(problemMessage(res.error, 'Не вдалося видати чек повернення.'))
      }
    } finally {
      setRetryingReturnFiscal(false)
    }
  }

  const handlePrintSaleResult = (sale: PosSaleResult, change: number, width: ThermalWidth) => {
    const isWalkIn = sale.partnerId === context?.walkInPartnerId
    void printThermalReceipt(
      {
        isReturn: false,
        number: sale.number,
        day: sale.day,
        createdAt: sale.createdAt,
        organization: sale.organization,
        organizationTaxId: sale.organizationTaxId,
        store: sale.store,
        partnerTitle: isWalkIn ? null : sale.partnerTitle,
        partnerPhone: sale.partnerPhone,
        lines: sale.lines ?? [],
        subtotal: sale.subtotal || sale.total,
        discountPercent: sale.discountPercent,
        discountAmount: sale.discountAmount,
        total: sale.total,
        cashAmount: sale.cashAmount,
        cardAmount: sale.cardAmount,
        debtAmount: sale.debtAmount,
        giftCertificateCode: sale.giftCertificateCode,
        giftCertificateAmount: sale.giftCertificateAmount,
        changeDue: change,
        orderNumber: sale.orderNumber,
        fiscalReceipt: sale.fiscalReceipt,
      },
      width,
    )
  }

  const handlePrintRecentSale = (sale: PosRecentSale, width: ThermalWidth) => {
    const isWalkIn = !sale.partnerId || sale.partnerId === context?.walkInPartnerId
    void printThermalReceipt(
      {
        isReturn: false,
        number: sale.number,
        day: sale.day,
        createdAt: sale.createdAt,
        organization: sale.organization,
        organizationTaxId: sale.organizationTaxId,
        store: sale.store,
        partnerTitle: isWalkIn ? null : sale.partnerTitle,
        partnerPhone: sale.partnerPhone,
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
        debtAmount: sale.debtAmount,
        giftCertificateCode: sale.giftCertificateCode,
        giftCertificateAmount: sale.giftCertificateAmount,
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
        debtAmount: ret.debtOffsetAmount ?? 0,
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
        debtAmount: ret.debtOffsetAmount ?? 0,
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
        const msg = problemMessage(res.error, 'Не вдалося відкрити зміну.')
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
        notifySuccess(`Зміну закрито, підсумковий звіт сформовано (${effectiveRegister.label}).`)
      } else {
        const msg = problemMessage(res.error, 'Не вдалося закрити зміну.')
        setShiftState((prev) => ({ registerId: effectiveRegister.id, data: prev.data, error: msg }))
        notifyError(msg)
      }
    } finally {
      setShiftBusy(false)
    }
  }

  const storeOptions = useMemo(
    () => (context?.stores ?? []).map((s) => ({ value: s.id, label: s.title })),
    [context?.stores],
  )
  const quickBills = useMemo(
    () =>
      Array.from(
        new Set(
          [50, 100, 200, 500, 1000]
            .map((step) => Math.ceil(remainingAfterCert / step) * step)
            .filter((val) => val > remainingAfterCert),
        ),
      )
        .sort((a, b) => a - b)
        .slice(0, 4),
    [remainingAfterCert],
  )
  const shiftBadge = shiftLabel(shift?.status)
  const recentSales = useMemo(() => context?.recentSales ?? [], [context?.recentSales])
  const displayedSales = isSuperuser
    ? salesPage?.items ?? recentSales
    : lookupActive && receiptQuery.status === 'ready' ? receiptQuery.data?.items ?? [] : []
  const displayedSalesTotal = salesPage?.total ?? recentSales.length
  const receiptsTitle = isSuperuser ? `Історія чеків (${displayedSalesTotal})` : 'Пошук чека'
  const totalSalesPages = Math.max(1, Math.ceil(displayedSalesTotal / 20))
  const currentStoreShift = storeShiftState?.currentShift ?? null
  const expectedDrawerCash = isSuperuser ? storeShiftState?.liveReport?.expectedCashInDrawer ?? null : null

  return (
    <>
      <PageHeader
        title="Каса"
        actions={
          context && context.stores.length > 0 ? (
            <div className="pos-header-actions">
              <Select
                size="xs"
                radius="xl"
                w={180}
                aria-label="Склад"
                leftSection={<IconBuildingWarehouse size={15} />}
                value={effectiveStoreId}
                disabled={submitting || pending > 0 || !!review}
                onChange={(value) => { setKeyboardIndex(null); setSelectedStoreId(value) }}
                data={storeOptions}
                allowDeselect={false}
              />
            </div>
          ) : null
        }
      />

      {contextQuery.status !== 'ready' || !context ? (
        <PageState kind={contextQuery.status === 'ready' ? 'empty' : contextQuery.status} onRetry={reloadContext} />
      ) : (
        <>
          <div className="pos-mobile-nav" role="group" aria-label="Етап продажу" ref={mobileNav}>
            {(['products', 'cart', 'payment'] as const).map(panel => (
              <button
                key={panel}
                type="button"
                aria-pressed={mobilePanel === panel}
                onClick={() => {
                  if (panel === 'products') setCenterTab('catalog')
                  setMobilePanel(panel)
                }}
              >
                {panel === 'products' ? 'Товари' : panel === 'cart' ? 'Чек (' + cart.length + ')' : 'Оплата'}
              </button>
            ))}
          </div>
        <div className="pos-workspace" data-panel={mobilePanel}>
          {/* Left column: Product Categories Tree */}
          <PosToolPanel compact={compact} opened={mobileSheet === 'categories'} title="Категорії" onClose={closeSheet}>
            <PosCategoriesSidebar
              categories={categories}
              loading={categoriesQuery.status === 'loading'}
              selectedCategoryId={selectedCategoryId}
              onSelectCategory={handleSelectSidebarCategory}
            />
          </PosToolPanel>

          {/* Center column: POS Operations Bar + Pickup Banner + Scanner/Search + Visual Product Grid / Recent Sales */}
          <div className="pos-center-col">
            <PosToolPanel compact={compact} opened={mobileSheet === 'operations'} title="Операції каси" onClose={closeSheet}>
              <div className="pos-ops-bar" role="toolbar" aria-label="Операції каси">
                {compact && (
                  <>
                    <button type="button" className="pos-toolbar-pill" onClick={() => { closeSheet(); setCenterTab('recent') }}>
                      <IconHistory size={16} /> {receiptsTitle}
                    </button>
                    <button type="button" className="pos-toolbar-pill" onClick={() => { closeSheet(); setCenterTab('reminders') }}>
                      <IconBell size={16} /> Нагадування
                      {dueRemindersCount > 0 && <span className="pos-reminders-badge">{dueRemindersCount}</span>}
                    </button>
                  </>
                )}
                <Tooltip
                  label={
                    currentStoreShift
                      ? expectedDrawerCash == null ? 'Зміна відкрита' : `Зміна відкрита · у касі має бути ${formatMoney(expectedDrawerCash)} ₴`
                      : 'Відкрити зміну і вказати готівку в касі'
                  }
                >
                  <button
                    type="button"
                    className={`pos-toolbar-pill ${currentStoreShift ? 'is-shift-open' : 'is-shift-closed'}`}
                    onClick={() => { closeSheet(); openShiftModal('shift') }}
                  >
                    {currentStoreShift ? <IconLockOpen size={14} /> : <IconLock size={14} />}
                    <span>
                      {currentStoreShift
                        ? expectedDrawerCash == null ? 'Зміна відкрита' : `Зміна · ${formatMoney(expectedDrawerCash)} ₴`
                        : 'Відкрити зміну'}
                    </span>
                  </button>
                </Tooltip>

                {isSuperuser && <Tooltip label="Проміжний звіт за зміну (готівка та картка)">
                  <button
                    type="button"
                    className="pos-toolbar-pill"
                    onClick={() => { closeSheet(); openShiftModal('xreport') }}
                  >
                    <IconReportMoney size={14} />
                    <span>Звіт за зміну</span>
                  </button>
                </Tooltip>}

                {canManageCash && <Tooltip label="Покласти або забрати готівку з каси">
                  <button
                    type="button"
                    className="pos-toolbar-pill"
                    onClick={() => { closeSheet(); openShiftModal('cash') }}
                  >
                    <IconArrowsExchange size={13} />
                    <span>Готівка</span>
                  </button>
                </Tooltip>}

                <Tooltip label="Борги клієнтів та оплата боргу">
                  <button
                    type="button"
                    className={`pos-toolbar-pill${isSuperuser && debtorsCount > 0 ? ' is-warn' : ''}`}
                    onClick={() => { closeSheet(); openDebtModal(selectedClient?.id ?? null) }}
                  >
                    <IconWallet size={14} />
                    <span>Борги</span>
                    {isSuperuser && debtorsCount > 0 ? <span className="pos-toolbar-badge">{debtorsCount}</span> : null}
                  </button>
                </Tooltip>

                <Tooltip label="Продаж та список подарункових сертифікатів">
                  <button
                    type="button"
                    className="pos-toolbar-pill"
                    onClick={() => { closeSheet(); setCertModalOpen(true) }}
                  >
                    <IconGift size={14} />
                    <span>Сертифікати</span>
                  </button>
                </Tooltip>

                <div
                  className="pos-toolbar-fiscal"
                  role="group"
                  aria-label="Режим фіскалізації чека (ДПС)"
                  data-fiscal={effectiveFiscal || undefined}
                >
                  <Tooltip
                    label={
                      effectiveRegister
                        ? `Передавати чек у ДПС через ПРРО (${effectiveRegister.label})`
                        : 'Увімкніть ПРРО у шапці, щоб фіскалізувати чеки в ДПС'
                    }
                  >
                    <span className="pos-toolbar-fiscal-tip">
                      <button
                        type="button"
                        className="pos-toolbar-fiscal-opt"
                        aria-pressed={effectiveFiscal}
                        disabled={!effectiveRegister}
                        onClick={() => setIssueFiscalReceipt(true)}
                      >
                        <IconShieldCheck size={14} />
                        <span>Фіскальний (ДПС)</span>
                      </button>
                    </span>
                  </Tooltip>
                  <Tooltip
                    label={
                      effectiveRegister
                        ? 'Провести чек без передачі в ДПС (товарний чек)'
                        : 'ПРРО вимкнено — чеки зараз проводяться як нефіскальні'
                    }
                  >
                    <span className="pos-toolbar-fiscal-tip">
                      <button
                        type="button"
                        className="pos-toolbar-fiscal-opt"
                        aria-pressed={!effectiveFiscal}
                        disabled={!effectiveRegister}
                        onClick={() => setIssueFiscalReceipt(false)}
                      >
                        <IconReceiptOff size={14} />
                        <span>Нефіскальний</span>
                      </button>
                    </span>
                  </Tooltip>
                </div>
              </div>
            </PosToolPanel>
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
                  Прибрати
                </Button>
              </div>
            ) : null}

            <section className="pos-card pos-search-strip">
              <div className="pos-search-strip-row">
                <div className="pos-scanner-box">
                  <TextInput
                    ref={scannerRef}
                    size="sm"
                    placeholder={compact ? 'Назва або код…' : 'Штрихкод, назва або артикул товару…'}
                    leftSection={<IconBarcode size={17} />}
                    rightSection={
                      query ? (
                        <ActionIcon
                          variant="subtle"
                          color="gray"
                          size="sm"
                          aria-label="Очистити пошук"
                          onClick={() => {
                            resetBurst()
                            changeSearch('')
                            scannerRef.current?.focus()
                          }}
                        >
                          ×
                        </ActionIcon>
                      ) : null
                    }
                    value={query}
                    aria-label="Пошук товарів або сканування штрихкоду"
                    autoComplete="off"
                    maxLength={160}
                    disabled={submitting}
                    onChange={(e) => changeSearch(e.currentTarget.value)}
                    onBlur={() => {
                      setPendingEnter(null)
                      finishBurst()
                    }}
                    onKeyDown={(e) => {
                      if (e.nativeEvent.isComposing || !scannerEnabled || handleScannerInputBurstKeyDown(e)) return
                      if ((e.key === 'ArrowDown' || e.key === 'ArrowUp') && selecting && visibleItems.length) {
                        e.preventDefault()
                        const step = e.key === 'ArrowDown' ? 1 : -1
                        setKeyboardIndex(prev => {
                          if (prev === null) return step > 0 ? 0 : visibleItems.length - 1
                          return (prev + step + visibleItems.length) % visibleItems.length
                        })
                      } else if (e.key === 'Escape') {
                        e.preventDefault()
                        changeSearch('')
                      } else if (e.key === 'Enter') {
                        e.preventDefault()
                        if (!e.repeat) handleScannerEnter()
                      }
                    }}
                  />
                </div>

                <Tooltip
                  label={
                    soundEnabled
                      ? 'Звук сканера увімкнено (натисніть, щоб вимкнути)'
                      : 'Звук сканера вимкнено (натисніть, щоб увімкнути)'
                  }
                >
                  <ActionIcon
                    size={compact ? 40 : 'md'}
                    variant={soundEnabled ? 'filled' : 'default'}
                    color={soundEnabled ? 'dark' : 'gray'}
                    aria-label={soundEnabled ? 'Вимкнути звук сканера' : 'Увімкнути звук сканера'}
                    onClick={toggleSound}
                  >
                    {soundEnabled ? <IconVolume size={17} /> : <IconVolumeOff size={17} />}
                  </ActionIcon>
                </Tooltip>

                {compact ? (
                  <ActionIcon
                    size={40}
                    variant="light"
                    color="gray"
                    radius="md"
                    aria-label="Операції каси"
                    aria-haspopup="dialog"
                    aria-expanded={mobileSheet === 'operations'}
                    onClick={() => setMobileSheet('operations')}
                  >
                    <IconDots size={20} />
                  </ActionIcon>
                ) : (
                  <SegmentedControl
                    size="xs"
                    value={centerTab}
                    onChange={(value) => setCenterTab(value as CenterTab)}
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
                            <span>{isSuperuser ? <>Чеки ({displayedSalesTotal})</> : receiptsTitle}</span>
                          </Group>
                        ),
                      },
                      {
                        value: 'reminders',
                        label: (
                          <Group gap={5} wrap="nowrap">
                            {dueRemindersCount > 0 ? <IconBellRinging size={14} /> : <IconBell size={14} />}
                            <span>Нагадування</span>
                            {dueRemindersCount > 0 ? (
                              <span className="pos-reminders-badge">{dueRemindersCount}</span>
                            ) : null}
                          </Group>
                        ),
                      },
                    ]}
                  />
                )}
              </div>

              {compact && centerTab !== 'catalog' && (
                <Button size="compact-sm" mt={6} variant="subtle" leftSection={<IconChevronLeft size={15} />}
                  onClick={() => setCenterTab('catalog')}>До товарів</Button>
              )}

              {dueRemindersCount > 0 && centerTab !== 'reminders' && !reminderBannerDismissed ? (
                <div className="pos-reminder-alert-strip">
                  <div className="pos-reminder-alert-text">
                    <IconBellRinging size={14} />
                    <span>
                      На сьогодні є <strong>{ukCount(dueRemindersCount, 'нагадування', 'нагадування', 'нагадувань')}</strong> клієнтам щодо повторної обробки
                    </span>
                  </div>
                  <Group gap={4} wrap="nowrap">
                    <Button
                      size="compact-xs"
                      variant="light"
                      color="orange"
                      onClick={() => setCenterTab('reminders')}
                    >
                      Переглянути
                    </Button>
                    <ActionIcon
                      size="xs"
                      variant="subtle"
                      color="gray"
                      aria-label="Сховати повідомлення"
                      onClick={() => setReminderBannerDismissed(true)}
                    >
                      <IconX size={13} />
                    </ActionIcon>
                  </Group>
                </div>
              ) : null}

              {pending > 0 && <Text role="status" mt={6} size="xs">Перевіряємо штрихкоди ({pending})…</Text>}
              {review ? (
                <Alert color={review.kind === 'error' ? 'red' : 'orange'} variant="light" py={8} px="sm" mt={6}>
                  <Group justify="space-between" align="center" gap="xs" wrap="wrap">
                    <Text size="xs" style={{ overflowWrap: 'anywhere' }}>
                      {review.kind === 'error' ? 'Не вдалося перевірити штрихкод' :
                        review.kind === 'missing' ? 'Товар не знайдено' : 'Підтвердьте товар'} · <b>{review.code}</b>
                      {reviewCount > 1 && ' · Очікують підтвердження: ' + reviewCount}
                    </Text>
                    <Group gap={6}>
                      {review.kind === 'choose' && (!choices || centerTab !== 'catalog') ? (
                        <Button size="compact-xs" onClick={() => changeSearch('')}>Показати збіги</Button>
                      ) : null}
                      {review.kind === 'error' ? (
                        <Button size="compact-xs" onClick={() => { dismiss(); void scan(review.code) }}>Повторити</Button>
                      ) : null}
                      {unmatchedBarcode && canBindBarcode ? (
                        <Button size="compact-xs" leftSection={<IconLink size={13} />} onClick={openBindBarcodeModal}>
                          Додати до товару
                        </Button>
                      ) : null}
                      <Button size="compact-xs" variant="default" onClick={() => {
                        dismiss()
                        setKeyboardIndex(null)
                        focusScanner()
                      }}>Пропустити</Button>
                    </Group>
                  </Group>
                </Alert>
              ) : scanFeedback && !pending ? (
                <div key={scanFeedback.id} className="pos-scan-feedback" data-tone={scanFeedback.tone} role="status">
                  <span className="pos-scan-feedback-dot" aria-hidden="true" />
                  <span className="pos-scan-feedback-text">{scanFeedback.text}</span>
                  <span className="pos-scan-feedback-code">{scanFeedback.code}</span>
                </div>
              ) : null}
            </section>

            {centerTab === 'catalog' ? (
              <section className="pos-card pos-catalog-card" ref={catalogRef} inert={submitting}>
                <PosCatalogGrid
                  items={choices?.items ?? catalogItems}
                  total={choices ? choices.items.length : catalogTotal}
                  loading={!choices && catalogLoading}
                  error={!choices && !catalogLoading && catalogError}
                  onRetry={() => setCatalogRefreshNonce(n => n + 1)}
                  loadingMore={catalogLoadingMore}
                  hasMore={!choices && catalogItems.length < catalogTotal}
                  inStockOnly={inStockOnly}
                  onToggleInStockOnly={handleToggleInStockOnly}
                  categoryPath={categoryPath}
                  onOpenCategories={compact ? () => setMobileSheet('categories') : undefined}
                  onSelectCategory={handleSelectSidebarCategory}
                  searchQuery={searchTerm}
                  activeId={selectedItem?.id ?? null}
                  scanCode={choices?.code}
                  cartQtyByProductId={cartQtyByProductId}
                  onAddProduct={handleCatalogAddProduct}
                  onLoadMore={handleLoadMoreCatalogClick}
                />
              </section>
            ) : centerTab === 'reminders' ? (
              <Suspense fallback={<PageState kind="loading" />}>
                <PosRemindersPanel
                  canEdit={canSell}
                  initialFilterQuery={remindersFilterQuery}
                  onCountChanged={setDueRemindersCount}
                  onRequestCreateWithSeed={(seed) => {
                    setReminderModalSeed(seed)
                    setReminderModalOpen(true)
                  }}
                  refreshNonce={remindersRefreshNonce}
                />
              </Suspense>
            ) : (
            <section className="pos-card pos-recent-card">
              <div className="pos-card-head">
                <h2 className="pos-card-title">
                  <IconHistory size={18} />
                  {receiptsTitle}
                </h2>
                {isSuperuser && (
                  <Tooltip label="Оновити список">
                    <ActionIcon
                      size="sm"
                      variant="subtle"
                      color="gray"
                      loading={salesLoading}
                      aria-label="Оновити чеки"
                      onClick={() => refreshPosData()}
                    >
                      <IconRefresh size={14} />
                    </ActionIcon>
                  </Tooltip>
                )}
              </div>

              {isSuperuser ? (
                <Stack gap={6} mb="xs">
                  <Group gap="xs" wrap="wrap">
                    <TextInput
                      size="xs"
                      style={{ flex: '1 1 220px' }}
                      placeholder="Номер чека, телефон, клієнт, товар або артикул…"
                      leftSection={<IconSearch size={14} />}
                      rightSection={
                        recentSearch ? (
                          <CloseButton
                            size="xs"
                            aria-label="Очистити пошук чеків"
                            onClick={() => {
                              setRecentSearch('')
                              setRecentPage(1)
                            }}
                          />
                        ) : null
                      }
                      value={recentSearch}
                      onChange={(e) => {
                        setRecentSearch(e.currentTarget.value)
                        setRecentPage(1)
                      }}
                    />
                    <AppDateInput
                      size="xs"
                      w={136}
                      aria-label="Дата від"
                      value={recentFrom}
                      max={recentTo || undefined}
                      onChange={(next) => {
                        setRecentFrom(next)
                        setRecentPage(1)
                      }}
                    />
                    <AppDateInput
                      size="xs"
                      w={136}
                      aria-label="Дата до"
                      value={recentTo}
                      min={recentFrom || undefined}
                      onChange={(next) => {
                        setRecentTo(next)
                        setRecentPage(1)
                      }}
                    />
                    {(recentFrom || recentTo) ? (
                      <Button
                        size="compact-xs"
                        variant="subtle"
                        color="gray"
                        onClick={() => {
                          setRecentFrom('')
                          setRecentTo('')
                          setRecentPage(1)
                        }}
                      >
                        Скинути дати
                      </Button>
                    ) : null}
                  </Group>

                  <div className="pos-recent-filter-scroll">
                    <SegmentedControl
                      size="xs"
                      value={recentFilter}
                      onChange={(v) => {
                        setRecentFilter(v as SalesFilter)
                        setRecentPage(1)
                      }}
                      data={[
                        { value: 'all', label: 'Усі' },
                        { value: 'cash', label: 'Готівка' },
                        { value: 'card', label: 'Картка' },
                        { value: 'debt', label: 'У борг' },
                        { value: 'certificate', label: 'Сертифікат' },
                        { value: 'returned', label: 'Повернення' },
                        { value: 'fiscal', label: 'Фіскальні' },
                        { value: 'non_fiscal', label: 'Нефіскальні' },
                      ]}
                    />
                  </div>
                </Stack>
              ) : (
                <form onSubmit={(event) => {
                  event.preventDefault()
                  if (!receiptDraft.trim() || receiptQuery.isFetching) return
                  setReceiptNumber(receiptDraft.trim())
                  setSalesRefreshNonce(n => n + 1)
                }}>
                  <Group gap="xs" mb="xs">
                    <TextInput
                      size="sm"
                      style={{ flex: '1 1 220px' }}
                      placeholder="Номер чека або фіскальний номер"
                      aria-label="Номер чека або фіскальний номер"
                      autoComplete="off"
                      maxLength={160}
                      leftSection={<IconSearch size={15} />}
                      value={receiptDraft}
                      onChange={(e) => {
                        setReceiptDraft(e.currentTarget.value)
                        setReceiptNumber('')
                      }}
                      rightSection={receiptDraft && (
                        <CloseButton size="xs" aria-label="Очистити номер чека" onClick={() => {
                          setReceiptDraft('')
                          setReceiptNumber('')
                        }} />
                      )}
                    />
                    <Button size="sm" type="submit" disabled={!receiptDraft.trim()} loading={receiptQuery.isFetching}>
                      Знайти чек
                    </Button>
                  </Group>
                </form>
              )}

              {!isSuperuser && !lookupActive ? (
                <Text size="xs" c="dimmed">Для повернення або друку введіть повний номер чека чи фіскальний номер.</Text>
              ) : !isSuperuser && receiptQuery.isLoading ? (
                <Text size="xs" c="dimmed">Шукаємо чек…</Text>
              ) : !isSuperuser && receiptQuery.status !== 'ready' ? (
                <Text size="xs" c="red">Не вдалося завантажити чек. Спробуйте ще раз.</Text>
              ) : isSuperuser && salesLoading && displayedSales.length === 0 ? (
                <Text size="xs" c="dimmed">Завантаження історії чеків…</Text>
              ) : displayedSales.length === 0 ? (
                <Text size="xs" c="dimmed">
                  {isSuperuser ? 'Чеків не знайдено. Спробуйте змінити пошук або фільтр.' : 'Не вдалося визначити чек. Перевірте номер.'}
                </Text>
              ) : (
                <>
                  <div className="pos-recent-list">
                    {displayedSales.map((sale) => {
                      const remainingTotalQty = sale.lines.reduce((acc, l) => acc + l.remainingQuantity, 0)
                      const hasReturns = sale.returns.length > 0
                      const fullyReturned = remainingTotalQty <= 0 && sale.lines.length > 0
                      const isExternalSale = Boolean(sale.sourceAccount && sale.sourceAccount !== 'polivalko-native')
                      const normalizedPartner = sale.partnerTitle.trim().toLowerCase()
                      const isGenericWalkIn =
                        normalizedPartner === 'кінцевий споживач' ||
                        normalizedPartner === 'клієнти' ||
                        normalizedPartner === 'основний роздрібний покупець' ||
                        normalizedPartner === 'основеий роздрібний покупець'
                      const isNamedClient = Boolean(
                        !isGenericWalkIn && ((sale.partnerId && sale.partnerId !== context.walkInPartnerId) || (isExternalSale && normalizedPartner)),
                      )
                      return (
                        <div key={sale.documentId} className="pos-recent-sale">
                          <div className="pos-recent-head">
                            <div style={{ minWidth: 0 }}>
                              <Group gap={6} wrap="wrap">
                                {isSuperuser ? (
                                  <DocumentLink id={sale.documentId} className="pos-recent-num">
                                    {sale.number}
                                  </DocumentLink>
                                ) : (
                                  <span className="pos-recent-num">{sale.number}</span>
                                )}
                                {isExternalSale ? (
                                  <TableChip tone="source" value="DNTrade" />
                                ) : sale.fiscalReceipt?.fiscalCode ? (
                                  <TableChip
                                    tone="success"
                                    value={`ДПС · ${sale.fiscalReceipt.fiscalCode}${sale.fiscalReceipt.isStub ? ' (тест)' : ''}`}
                                  />
                                ) : sale.issueFiscalReceipt || sale.fiscalError ? (
                                  <TableChip tone="warning" value="Не передано в ДПС" />
                                ) : (
                                  <TableChip tone="neutral" value="Нефіскальний" />
                                )}
                                {sale.debtAmount > 0 ? (
                                  <TableChip tone="warning" value={`Борг ${formatMoney(sale.debtAmount)} ₴`} />
                                ) : null}
                                {sale.giftCertificateAmount > 0 ? (
                                  <TableChip
                                    tone="source"
                                    value={`Сертифікат ${sale.giftCertificateCode ?? ''} · ${formatMoney(sale.giftCertificateAmount)} ₴`}
                                  />
                                ) : null}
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
                                {isNamedClient ? (
                                  <span>
                                    · <strong>{sale.partnerTitle}</strong>
                                    {sale.partnerPhone ? ` (${sale.partnerPhone})` : ''}
                                  </span>
                                ) : null}
                                <span>· {sale.organization}</span>
                                <span>
                                  · {paymentSummaryText(
                                    sale.cashAmount,
                                    sale.cardAmount,
                                    sale.debtAmount,
                                    sale.giftCertificateAmount,
                                    sale.giftCertificateCode,
                                  )}
                                </span>
                              </div>
                            </div>
                            <div className="pos-recent-sum">{formatMoney(sale.total)} ₴</div>
                          </div>

                          {sale.lines.length > 0 ? (
                            <div className="pos-recent-items">
                              {sale.lines.map((line) => (
                                <div key={`${sale.documentId}-${line.productId}`} className="pos-recent-item-line">
                                  <span>
                                    <ProductCode id={line.productId} />{line.name} ({formatQty(line.quantity)} × {formatMoney(line.price)} ₴)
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
                              {(() => {
                                const { dpsUrl, checkboxUrl, fallbackUrl } = resolveFiscalReceiptLinks(
                                  sale.fiscalReceipt,
                                  {
                                    day: sale.day,
                                    createdAt: sale.createdAt,
                                    total: sale.total,
                                  },
                                )
                                const linkUrl = dpsUrl ?? checkboxUrl ?? fallbackUrl
                                if (linkUrl) {
                                  return (
                                    <Button
                                      component="a"
                                      href={linkUrl}
                                      target="_blank"
                                      rel="noreferrer"
                                      size="compact-xs"
                                      variant="subtle"
                                      color="teal"
                                      rightSection={<IconExternalLink size={12} />}
                                    >
                                      {dpsUrl ? 'Перевірити в ДПС' : 'Фіскальний чек'}
                                    </Button>
                                  )
                                }
                                const isRetry = Boolean(sale.issueFiscalReceipt || sale.fiscalError)
                                const blockedByDebt = sale.debtAmount > 0 && !isRetry
                                if (
                                  !isExternalSale &&
                                  !sale.fiscalReceipt?.fiscalCode &&
                                  canSell &&
                                  !fullyReturned &&
                                  !blockedByDebt &&
                                  canFiscalizeForOrg(sale.orgId, sale.registerId)
                                ) {
                                  return (
                                    <Button
                                      size="compact-xs"
                                      variant="light"
                                      color={isRetry ? 'orange' : 'teal'}
                                      leftSection={isRetry ? <IconRefresh size={13} /> : <IconShieldCheck size={13} />}
                                      loading={retryingRecentId === sale.documentId}
                                      onClick={() => void handleRetryRecentSaleFiscal(sale.documentId)}
                                    >
                                      {isRetry ? 'Повторити в ДПС' : 'Фіскалізувати в ДПС'}
                                    </Button>
                                  )
                                }
                                return null
                              })()}
                              {!isExternalSale && canSell ? (
                                <Tooltip label="Створити нагадування клієнту за цим чеком">
                                  <Button
                                    size="compact-xs"
                                    variant="subtle"
                                    color="teal"
                                    leftSection={<IconBell size={13} />}
                                    onClick={() => openReminderForSale(sale)}
                                  >
                                    Нагадати
                                  </Button>
                                </Tooltip>
                              ) : null}
                            </Group>

                            <Group gap={6} wrap="wrap">
                              {sale.debtAmount > 0 && sale.partnerId && canSell ? (
                                <Button
                                  size="compact-xs"
                                  variant="light"
                                  color="teal"
                                  leftSection={<IconWallet size={13} />}
                                  onClick={() => openDebtModal(sale.partnerId)}
                                >
                                  Погасити борг
                                </Button>
                              ) : null}
                              {!isExternalSale && canSell && !fullyReturned ? (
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
                            </Group>
                          </div>

                          {sale.returns.map((ret) => {
                            const retLinks = resolveFiscalReceiptLinks(ret.fiscalReceipt, {
                              day: ret.day,
                              createdAt: ret.createdAt,
                              total: ret.total,
                            })
                            const retLinkUrl = retLinks.dpsUrl ?? retLinks.checkboxUrl ?? retLinks.fallbackUrl
                            const isRetRetry = Boolean(ret.issueFiscalReceipt || ret.fiscalError)
                            const canFiscalizeRet =
                              !isExternalSale &&
                              !ret.fiscalReceipt?.fiscalCode &&
                              canSell &&
                              (ret.cashAmount > 0 || ret.cardAmount > 0) &&
                              canFiscalizeForOrg(sale.orgId, sale.registerId)
                            return (
                              <div key={ret.documentId} className="pos-recent-return">
                                <div className="pos-recent-return-head">
                                  <Group gap={6} wrap="wrap">
                                    {isSuperuser ? (
                                      <DocumentLink id={ret.documentId} className="pos-recent-num">
                                        ↩ {ret.number}
                                      </DocumentLink>
                                    ) : (
                                      <span className="pos-recent-num">↩ {ret.number}</span>
                                    )}
                                    <Text size="xs" c="dimmed">
                                      {formatReceiptDateTime(ret.day, ret.createdAt)} ·{' '}
                                      {returnPaymentSummaryText(ret.cashAmount, ret.cardAmount, ret.debtOffsetAmount ?? 0)}
                                    </Text>
                                    {ret.fiscalReceipt?.fiscalCode ? (
                                      <TableChip
                                        tone="success"
                                        value={`ДПС · ${ret.fiscalReceipt.fiscalCode}${ret.fiscalReceipt.isStub ? ' (тест)' : ''}`}
                                      />
                                    ) : isRetRetry ? (
                                      <TableChip tone="warning" value="Не передано в ДПС" />
                                    ) : !isExternalSale ? (
                                      <TableChip tone="neutral" value="Нефіскальний" />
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
                                    {retLinkUrl ? (
                                      <Button
                                        component="a"
                                        href={retLinkUrl}
                                        target="_blank"
                                        rel="noreferrer"
                                        size="compact-xs"
                                        variant="subtle"
                                        color="teal"
                                        rightSection={<IconExternalLink size={12} />}
                                      >
                                        {retLinks.dpsUrl ? 'Перевірити в ДПС' : 'Фіскальний чек'}
                                      </Button>
                                    ) : canFiscalizeRet ? (
                                      <Button
                                        size="compact-xs"
                                        variant="light"
                                        color={isRetRetry ? 'orange' : 'teal'}
                                        leftSection={isRetRetry ? <IconRefresh size={12} /> : <IconShieldCheck size={12} />}
                                        loading={retryingRecentId === ret.documentId}
                                        onClick={() => void handleRetryRecentReturnFiscal(ret.documentId)}
                                      >
                                        {isRetRetry ? 'Повторити в ДПС' : 'Фіскалізувати в ДПС'}
                                      </Button>
                                    ) : null}
                                  </Group>
                                </div>
                              </div>
                            )
                          })}
                        </div>
                      )
                    })}
                  </div>

                  {isSuperuser && totalSalesPages > 1 ? (
                    <Group justify="space-between" align="center" mt="sm" pt="xs" style={{ borderTop: '1px solid var(--app-line)' }}>
                      <Text size="xs" c="dimmed">
                        Сторінка {recentPage} з {totalSalesPages} · усього {ukCount(displayedSalesTotal, 'чек', 'чеки', 'чеків')}
                      </Text>
                      <Group gap={6}>
                        <Button
                          size="compact-xs"
                          variant="default"
                          leftSection={<IconChevronLeft size={13} />}
                          disabled={recentPage <= 1 || salesLoading}
                          onClick={() => setRecentPage((p) => Math.max(1, p - 1))}
                        >
                          Назад
                        </Button>
                        <Button
                          size="compact-xs"
                          variant="default"
                          rightSection={<IconChevronRight size={13} />}
                          disabled={recentPage >= totalSalesPages || salesLoading}
                          onClick={() => setRecentPage((p) => Math.min(totalSalesPages, p + 1))}
                        >
                          Далі
                        </Button>
                      </Group>
                    </Group>
                  ) : null}
                </>
              )}
            </section>
            )}
          </div>

          {/* Right column: Cart + Discount + Payment (PRRO switch lives in Header) */}
          <div className="pos-right-col">
            {/* Cart in Right Checkout Column */}
            <section className="pos-card pos-cart-card" inert={submitting}>
              <div className="pos-card-head pos-card-head-tight">
                <h2 className="pos-card-title">
                  <IconShoppingCart size={16} />
                  <span>Чек</span>
                  {cart.length > 0 ? <span className="pos-cart-count">{cart.length}</span> : null}
                </h2>
                {cart.length > 0 ? (
                  <button
                    type="button"
                    className="pos-cart-clear-btn"
                    onClick={() => {
                      setCart([])
                      setDiscountPercent(selectedClient?.discountPercent ?? 0)
                      setPaymentMode('cash')
                      setCashTendered('')
                      setMixedCash(0)
                      setMixedDraft(null)
                      setDebtPrepayCash(0)
                      setDebtPrepayCard(0)
                      setAppliedCert(null)
                      setCertCodeInput('')
                      setCertLookupError('')
                      setIssueFiscalReceipt(true)
                      setSaleId(newOperationId())
                      setScanFeedback(null)
                      resetBurst()
                      setSubmitError('')
                      clearPickupOrder(false)
                      focusScanner()
                    }}
                  >
                    <IconTrash size={13} />
                    <span>Очистити</span>
                  </button>
                ) : null}
              </div>

              {cart.length === 0 ? (
                <div className="pos-cart-empty pos-cart-empty-compact">
                  <IconShoppingCart size={24} stroke={1.5} />
                  <Text size="xs" c="dimmed" mt={4}>
                    Оберіть товар зі списку або відскануйте штрихкод
                  </Text>
                </div>
              ) : (
                <>
                  <div className="pos-cart-list pos-cart-list-scroll">
                    {cart.map((item) => (
                      <PosCartRow
                        key={item.productId}
                        item={item}
                        normalizedDiscount={normalizedDiscount}
                        updateCartQty={updateCartQty}
                        updateCartPrice={updateCartPrice}
                        removeCartItem={removeCartItem}
                        onScan={handleHardwareBarcodeScan}
                      />
                    ))}
                  </div>

                  <div className="pos-cart-footer pos-cart-footer-compact">
                    <div className="pos-cart-footer-meta">
                      <div className="pos-cart-total-label">Разом до сплати</div>
                      <div className="pos-cart-footer-client">
                        {selectedClient
                          ? `${selectedClient.title}${selectedClient.phone ? ` · ${selectedClient.phone}` : ''}`
                          : pickupOrder
                            ? `${pickupOrder.customerName} (#${pickupOrder.number})`
                            : context.walkInPartnerTitle}
                      </div>
                      {discountAmount > 0 ? (
                        <div className="pos-discount-saving">
                          Знижка {normalizedDiscount}%: −{formatMoney(discountAmount)} ₴
                        </div>
                      ) : null}
                      {giftCertificateAmount > 0 && appliedCert ? (
                        <div className="pos-discount-saving">
                          Сертифікат {appliedCert.code}: −{formatMoney(giftCertificateAmount)} ₴
                        </div>
                      ) : null}
                    </div>
                    <div className="pos-cart-footer-sum">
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
                  {paymentMode === 'card' ? (
                    <IconCreditCard size={17} />
                  ) : paymentMode === 'debt' ? (
                    <IconWallet size={17} />
                  ) : (
                    <IconCash size={17} />
                  )}
                  Оплата
                </h2>
                <Text size="sm" fw={700} style={{ fontVariantNumeric: 'tabular-nums' }}>
                  {giftCertificateAmount > 0
                    ? `Доплатити: ${formatMoney(remainingAfterCert)} ₴`
                    : `${formatMoney(grandTotal)} ₴`}
                </Text>
              </div>

              <div className="pos-payment-body">
                <Stack gap={6}>
                  {/* Client Phone Lookup & Fixed Discount */}
                  <PosClientPhoneCard
                    selectedClient={selectedClient}
                    canEditClients={canSell}
                    onSelectClient={handleSelectClient}
                    onOpenDebtRepayment={openDebtModal}
                    onOpenClientReminders={handleOpenClientReminders}
                    forceOpenNonce={forceClientSearchNonce}
                  />

                  {/* POS Discount control */}
                  <div className="pos-discount-box">
                    <div className="pos-discount-row">
                      <Group gap={5} wrap="nowrap">
                        <IconDiscount size={14} className="pos-row-icon" aria-hidden="true" />
                        <Text size="xs" fw={600} c="var(--brand-ink)">
                          Знижка
                        </Text>
                        {selectedClient && selectedClient.discountPercent > 0 ? (
                          <span className="pos-client-discount-tag">
                            знижка клієнта {selectedClient.discountPercent}%
                          </span>
                        ) : null}
                      </Group>
                      <div className="pos-discount-pills">
                        {[0, 5, 10].map((pct) => (
                          <button
                            key={pct}
                            type="button"
                            className="pos-discount-pill"
                            aria-pressed={normalizedDiscount === pct}
                            onClick={() => setDiscountPercent(pct)}
                          >
                            {pct}%
                          </button>
                        ))}
                        <SaleNumberInput
                          onScan={handleHardwareBarcodeScan}
                          size="xs"
                          w={60}
                          className="pos-discount-input"
                          hideControls
                          min={0}
                          max={50}
                          decimalScale={2}
                          suffix="%"
                          aria-label="Знижка у відсотках"
                          value={discountPercent}
                          onChange={(val) => {
                            setDiscountPercent(toPosDiscount(val))
                          }}
                        />
                      </div>
                    </div>
                    {discountAmount > 0 ? (
                      <div className="pos-discount-note">
                        Економія: −{formatMoney(discountAmount)} ₴ (було {formatMoney(subtotal)} ₴)
                      </div>
                    ) : null}
                  </div>

                  {/* Gift Certificate redemption strip */}
                  <div className="pos-cert-box" data-applied={Boolean(appliedCert) || undefined}>
                    {appliedCert ? (
                      <div className="pos-cert-applied">
                        <div style={{ minWidth: 0 }}>
                          <Group gap={5} wrap="nowrap">
                            <IconGift size={14} className="pos-cert-applied-icon" />
                            <Text size="xs" fw={700} c="var(--app-chip-success-text)" truncate>
                              Сертифікат {appliedCert.code}
                            </Text>
                          </Group>
                          <Text size="xs" c="var(--app-chip-success-text)" style={{ fontVariantNumeric: 'tabular-nums', opacity: 0.9 }}>
                            Зніметься {formatMoney(giftCertificateAmount)} ₴ · залишиться:{' '}
                            {formatMoney(Math.max(0, appliedCert.remainingAmount - giftCertificateAmount))} ₴
                          </Text>
                        </div>
                        <ActionIcon
                          size="xs"
                          variant="subtle"
                          color="gray"
                          aria-label="Прибрати сертифікат"
                          onClick={() => {
                            setAppliedCert(null)
                            setCertCodeInput('')
                            setCertLookupError('')
                          }}
                        >
                          <IconX size={13} />
                        </ActionIcon>
                      </div>
                    ) : certPanelOpen ? (
                      <Stack gap={5}>
                        <Group gap={5} wrap="nowrap">
                          <TextInput
                            size="xs"
                            style={{ flex: 1 }}
                            placeholder="Код сертифіката (PV-…)"
                            leftSection={<IconGift size={14} />}
                            value={certCodeInput}
                            onChange={(e) => {
                              setCertCodeInput(e.currentTarget.value.toUpperCase())
                              setCertLookupError('')
                            }}
                            onKeyDown={(e) => {
                              if (e.key === 'Enter') {
                                e.preventDefault()
                                void handleLookupCertificate()
                              }
                            }}
                          />
                          <Button
                            size="compact-xs"
                            loading={certLookupLoading}
                            disabled={!certCodeInput.trim()}
                            onClick={() => void handleLookupCertificate()}
                          >
                            Застосувати
                          </Button>
                          <ActionIcon
                            size="xs"
                            variant="subtle"
                            color="gray"
                            aria-label="Закрити поле сертифіката"
                            onClick={() => {
                              setCertPanelOpen(false)
                              setCertLookupError('')
                            }}
                          >
                            <IconX size={13} />
                          </ActionIcon>
                        </Group>
                        {certLookupError ? (
                          <Text size="xs" c="red.7">
                            {certLookupError}
                          </Text>
                        ) : null}
                      </Stack>
                    ) : (
                      <Group justify="space-between" align="center" gap={6} wrap="wrap">
                        <button
                          type="button"
                          className="pos-cert-trigger"
                          onClick={() => setCertPanelOpen(true)}
                        >
                          <IconGift size={14} className="pos-row-icon" aria-hidden="true" />
                          <span>Подарунковий сертифікат</span>
                        </button>
                        <Button
                          size="compact-xs"
                          variant="default"
                          radius="xl"
                          className="pos-cert-manage-btn"
                          onClick={() => setCertModalOpen(true)}
                        >
                          Список / Продати
                        </Button>
                      </Group>
                    )}
                  </div>

                  {appliedCert && remainingAfterCert <= 0 && grandTotal > 0 ? (
                    <Alert color="brand" variant="light" p="xs">
                      <Text size="xs" fw={600}>
                        Чек повністю оплачується подарунковим сертифікатом {appliedCert.code} (
                        {formatMoney(giftCertificateAmount)} ₴). Доплата не потрібна.
                      </Text>
                    </Alert>
                  ) : (
                    <>
                      <SegmentedControl
                        size="xs"
                        fullWidth
                        value={paymentMode}
                        onChange={(value) => {
                          const next = value as PaymentMode
                          setPaymentMode(next)
                          setMixedDraft(null)
                          if (next === 'mixed') {
                            setMixedCash(roundMoney(remainingAfterCert / 2))
                          }
                          if (next === 'debt') {
                            setDebtPrepayCash(0)
                            setDebtPrepayCard(0)
                            setIssueFiscalReceipt(false)
                          } else if (paymentMode === 'debt') {
                            setIssueFiscalReceipt(true)
                          }
                        }}
                        data={[
                          { value: 'cash', label: 'Готівка' },
                          { value: 'card', label: 'Картка' },
                          { value: 'mixed', label: 'Змішана' },
                          { value: 'debt', label: 'У борг' },
                        ]}
                      />

                      {paymentMode === 'cash' ? (
                        <div className="pos-cash-block">
                          <div className="pos-cash-input-row">
                            <SaleNumberInput
                              onScan={handleHardwareBarcodeScan}
                              size="xs"
                              className="pos-cash-field"
                              hideControls
                              label="Отримано готівкою"
                              placeholder={formatMoney(remainingAfterCert)}
                              min={0}
                              decimalScale={2}
                              suffix=" ₴"
                              value={cashTendered}
                              onChange={(val) => {
                                const parsed = parsePosNumberInput(val)
                                if (parsed !== null) setCashTendered(parsed)
                              }}
                            />
                            <div
                              className="pos-change-box"
                              data-short={isCashShort}
                              data-positive={(!isCashShort && changeDue > 0) || undefined}
                            >
                              <span className="pos-change-label">{isCashShort ? 'Не вистачає' : 'Решта'}</span>
                              <span className="pos-change-value">
                                {formatMoney(Math.abs(changeDue))} ₴
                              </span>
                            </div>
                          </div>
                          <div className="pos-quick-bills">
                            <button
                              type="button"
                              className="pos-quick-bill-btn"
                              onClick={() => setCashTendered(remainingAfterCert)}
                            >
                              Точно
                            </button>
                            {quickBills.map((bill) => (
                                <button
                                  key={bill}
                                  type="button"
                                  className="pos-quick-bill-btn"
                                  onClick={() => setCashTendered(bill)}
                                >
                                  {bill} ₴
                                </button>
                              ))}
                          </div>
                        </div>
                      ) : null}

                      {paymentMode === 'mixed' ? (
                        <Group grow align="flex-start" gap="xs">
                          <SaleNumberInput
                            onScan={handleHardwareBarcodeScan}
                            size="xs"
                            label="Готівка"
                            min={0}
                            max={remainingAfterCert}
                            allowNegative={false}
                            decimalScale={2}
                            suffix=" ₴"
                            value={mixedDraft?.field === 'cash' ? mixedDraft.value : cashAmount}
                            onChange={(val) => {
                              const parsed = parseMoneyFieldValue(val)
                              if (parsed === null) return
                              setMixedDraft({ field: 'cash', value: parsed })
                              setMixedCash(parsed === '' ? 0 : Math.min(remainingAfterCert, Math.max(0, roundMoney(parsed))))
                            }}
                            onBlur={() => setMixedDraft(null)}
                          />
                          <SaleNumberInput
                            onScan={handleHardwareBarcodeScan}
                            size="xs"
                            label="Картка"
                            min={0}
                            max={remainingAfterCert}
                            allowNegative={false}
                            decimalScale={2}
                            suffix=" ₴"
                            value={mixedDraft?.field === 'card' ? mixedDraft.value : cardAmount}
                            onChange={(val) => {
                              const parsed = parseMoneyFieldValue(val)
                              if (parsed === null) return
                              setMixedDraft({ field: 'card', value: parsed })
                              const nextCard = parsed === '' ? 0 : Math.min(remainingAfterCert, Math.max(0, roundMoney(parsed)))
                              setMixedCash(roundMoney(Math.max(0, remainingAfterCert - nextCard)))
                            }}
                            onBlur={() => setMixedDraft(null)}
                          />
                        </Group>
                      ) : null}

                      {paymentMode === 'debt' ? (
                        <div className="pos-debt-checkout-box">
                          {!selectedClient ? (
                            <Alert color="orange" variant="light" p="xs">
                              <Stack gap={6}>
                                <Text size="xs" fw={600}>
                                  Щоб продати в борг, спочатку оберіть клієнта.
                                </Text>
                                <div>
                                  <Button
                                    size="compact-xs"
                                    color="orange"
                                    onClick={() => setForceClientSearchNonce((n) => n + 1)}
                                  >
                                    Знайти клієнта
                                  </Button>
                                </div>
                              </Stack>
                            </Alert>
                          ) : null}

                          <div className="pos-debt-summary-strip">
                            <span>Запишеться в борг:</span>
                            <strong>{formatMoney(debtAmount)} ₴</strong>
                          </div>

                          <Group grow align="flex-start" gap="xs">
                            <SaleNumberInput
                              onScan={handleHardwareBarcodeScan}
                              size="xs"
                              label="Зараз готівкою"
                              min={0}
                              max={remainingAfterCert}
                              decimalScale={2}
                              suffix=" ₴"
                              value={debtPrepayCash}
                              onChange={(val) => {
                                setDebtPrepayCash(Math.min(remainingAfterCert, toPosMoney(val)))
                              }}
                            />
                            <SaleNumberInput
                              onScan={handleHardwareBarcodeScan}
                              size="xs"
                              label="Зараз карткою"
                              min={0}
                              max={Math.max(0, remainingAfterCert - cashAmount)}
                              decimalScale={2}
                              suffix=" ₴"
                              value={debtPrepayCard}
                              onChange={(val) => {
                                const cap = roundMoney(Math.max(0, remainingAfterCert - cashAmount))
                                setDebtPrepayCard(Math.min(cap, toPosMoney(val)))
                              }}
                            />
                          </Group>

                          {(debtPrepayCash > 0 || debtPrepayCard > 0) ? (
                            <Button
                              size="compact-xs"
                              variant="subtle"
                              color="gray"
                              onClick={() => {
                                setDebtPrepayCash(0)
                                setDebtPrepayCard(0)
                              }}
                            >
                              Усе в борг (0 ₴ зараз)
                            </Button>
                          ) : null}

                          <Text size="xs" c="dimmed">
                            Для продажу в борг фіскальний чек не видається — його видадуть, коли клієнт оплатить борг
                            (за потреби це можна змінити нижче).
                          </Text>
                        </div>
                      ) : null}
                    </>
                  )}

                  {cardAmount > 0 ? (
                    <PosTerminalCard
                      ref={terminalRef}
                      saleId={saleId}
                      orgId={effectiveOrgId}
                      cardAmount={cardAmount}
                      disabled={submitting || pending > 0 || !!review}
                      onManualCheckout={() => void handleCheckout(true)}
                    />
                  ) : null}

                  <div className="pos-fiscal-mode-box" data-fiscal={effectiveFiscal || undefined}>
                    <div className="pos-fiscal-mode-head">
                      <span>Тип чека (ПРРО / ДПС)</span>
                      <span>
                        {effectiveFiscal
                          ? shift?.isStub
                            ? 'Checkbox · Тест'
                            : 'Передається в ДПС'
                          : effectiveRegister
                            ? 'Без передачі в ДПС'
                            : 'ПРРО вимкнено'}
                      </span>
                    </div>
                    <SegmentedControl
                      fullWidth
                      size="xs"
                      value={effectiveFiscal ? 'fiscal' : 'non_fiscal'}
                      disabled={!effectiveRegister}
                      onChange={(val) => setIssueFiscalReceipt(val === 'fiscal')}
                      data={[
                        {
                          value: 'fiscal',
                          label: (
                            <Group gap={5} justify="center" wrap="nowrap">
                              <IconShieldCheck size={14} />
                              <span>Фіскальний (ДПС)</span>
                            </Group>
                          ),
                        },
                        {
                          value: 'non_fiscal',
                          label: (
                            <Group gap={5} justify="center" wrap="nowrap">
                              <IconReceiptOff size={14} />
                              <span>Нефіскальний</span>
                            </Group>
                          ),
                        },
                      ]}
                    />
                  </div>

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
                              {effectiveFiscal ? (shift?.isStub ? 'ДПС · Тест' : 'ДПС (ПРРО)') : 'Нефіскальний'}
                            </span>
                            {effectiveRegister ? (
                              <span className="pos-prro-shift-pill" data-tone={shiftBadge.tone}>
                                {shiftLoading ? '…' : shift?.status === 'OPENED' ? 'Відкрита' : shiftBadge.text}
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
                                disabled={submitting || pending > 0 || !!review}
                                onChange={(value) => { setKeyboardIndex(null); setSelectedRegisterId(value) }}
                                data={selectableRegisters.map((r) => ({
                                  value: r.id,
                                  label: r.label,
                                }))}
                              />
                            ) : null}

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
                                  <Group gap={6}>
                                    <Button
                                      size="compact-xs"
                                      variant="default"
                                      onClick={() => openShiftModal('shift')}
                                    >
                                      {isSuperuser ? 'Зміна та звіт' : 'Зміна'}
                                    </Button>
                                    {shift?.status === 'OPENED' ? (
                                      <Button
                                        size="compact-xs"
                                        variant="light"
                                        color="orange"
                                        loading={shiftBusy}
                                        onClick={() => setConfirmCloseShift(true)}
                                      >
                                        Закрити зміну
                                      </Button>
                                    ) : (
                                      <Button
                                        size="compact-xs"
                                        variant="default"
                                        loading={shiftBusy}
                                        onClick={() => void handleOpenShift()}
                                      >
                                        Відкрити зміну
                                      </Button>
                                    )}
                                  </Group>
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
                        Для «{effectiveRegister?.organization}» не налаштовано касу для готівки. Додайте її в «Каси й рахунки».
                      </Text>
                    </Alert>
                  ) : null}

                  {missingBankAccount ? (
                    <Alert color="red" variant="light" p="xs">
                      <Text size="xs">
                        Для «{effectiveRegister?.organization}» не налаштовано рахунок для оплат карткою. Додайте його в «Каси й рахунки».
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
                        У вас немає доступу для оформлення продажів. Зверніться до адміністратора.
                      </Text>
                    </Alert>
                  ) : null}
                </Stack>
              </div>

              <div className="pos-payment-footer">
                {(pending > 0 || review) && (
                  <Button className="pos-review-link" variant="light" size="xs" color="orange" fullWidth onClick={() => {
                    setMobilePanel('products')
                    changeSearch('')
                  }}>
                    {review ? 'Перевірити сканування (' + reviewCount + ')' : 'Перевіряємо штрихкоди…'}
                  </Button>
                )}
                <Button
                  fullWidth
                  size="md"
                  className="pos-submit-btn"
                  leftSection={effectiveFiscal ? <IconShieldCheck size={18} /> : <IconCheck size={18} />}
                  loading={submitting}
                  disabled={!canCheckout}
                  onClick={() => void handleCheckout()}
                >
                  {effectiveFiscal ? 'Оформити · Фіскальний (F9)' : 'Оформити · Нефіскальний (F9)'}
                </Button>
              </div>
            </section>
          </div>
        </div>
        </>
      )}

      {/* Completed Sale Modal */}
      <Modal
        opened={!!completedSale}
        onClose={startNewSale}
        title={
          <Group gap="xs">
            <IconCheck size={17} color="var(--brand-accent)" />
            <Text fw={700} size="sm">Продаж оформлено · {completedSale?.result.number}</Text>
          </Group>
        }
        size="min(500px, 94vw)"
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
                  {paymentSummaryText(
                    completedSale.result.cashAmount,
                    completedSale.result.cardAmount,
                    completedSale.result.debtAmount,
                    completedSale.result.giftCertificateAmount,
                    completedSale.result.giftCertificateCode,
                  )}
                </strong>
              </div>
              {completedSale.result.partnerId !== context?.walkInPartnerId ? (
                <div>
                  <span>Клієнт</span>
                  <strong>
                    {completedSale.result.partnerTitle}
                    {completedSale.result.partnerPhone ? ` · ${completedSale.result.partnerPhone}` : ''}
                  </strong>
                </div>
              ) : null}
              <div>
                <span>ФОП</span>
                <strong>{completedSale.result.organization}</strong>
              </div>
              <div>
                <span>Склад</span>
                <strong>{completedSale.result.store}</strong>
              </div>
              {completedSale.result.debtAmount > 0 ? (
                <div>
                  <span>У борг</span>
                  <strong style={{ color: 'var(--mantine-color-orange-8)' }}>
                    {formatMoney(completedSale.result.debtAmount)} ₴
                  </strong>
                </div>
              ) : null}
              {completedSale.result.giftCertificateAmount > 0 ? (
                <div>
                  <span>Сертифікат</span>
                  <strong>
                    {completedSale.result.giftCertificateCode} (−{formatMoney(completedSale.result.giftCertificateAmount)} ₴)
                  </strong>
                </div>
              ) : null}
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
              (() => {
                const { dpsUrl, checkboxUrl, fallbackUrl } = resolveFiscalReceiptLinks(
                  completedSale.result.fiscalReceipt,
                  {
                    day: completedSale.result.day,
                    createdAt: completedSale.result.createdAt,
                    total: completedSale.result.total,
                  },
                )
                return (
                  <div className="pos-receipt-ok">
                    <Group justify="space-between" align="center" wrap="wrap" gap="xs">
                      <div>
                        <Text size="xs" c="brand.8" fw={600}>
                          Фіскалізовано в ДПС {completedSale.result.fiscalReceipt.isStub ? '(тестовий режим)' : ''}
                        </Text>
                        {completedSale.result.fiscalReceipt.fiscalCode ? (
                          <Text size="sm" fw={700} style={{ fontVariantNumeric: 'tabular-nums' }}>
                            Фіскальний код: {completedSale.result.fiscalReceipt.fiscalCode}
                          </Text>
                        ) : null}
                        {completedSale.result.fiscalReceipt.fiscalNumber ? (
                          <Text size="xs" c="dimmed">
                            ФН ПРРО: {completedSale.result.fiscalReceipt.fiscalNumber}
                          </Text>
                        ) : null}
                      </div>
                      <Group gap={6} wrap="wrap">
                        {dpsUrl ? (
                          <Button
                            component="a"
                            href={dpsUrl}
                            target="_blank"
                            rel="noreferrer"
                            size="xs"
                            variant="light"
                            color="teal"
                            rightSection={<IconExternalLink size={14} />}
                          >
                            Перевірити в ДПС
                          </Button>
                        ) : null}
                        {checkboxUrl ? (
                          <Button
                            component="a"
                            href={checkboxUrl}
                            target="_blank"
                            rel="noreferrer"
                            size="xs"
                            variant="default"
                            rightSection={<IconExternalLink size={14} />}
                          >
                            Чек Checkbox
                          </Button>
                        ) : !dpsUrl && fallbackUrl ? (
                          <Button
                            component="a"
                            href={fallbackUrl}
                            target="_blank"
                            rel="noreferrer"
                            size="xs"
                            variant="default"
                            rightSection={<IconExternalLink size={14} />}
                          >
                            Відкрити чек
                          </Button>
                        ) : null}
                      </Group>
                    </Group>
                  </div>
                )
              })()
            ) : completedSale.result.issueFiscalReceipt || completedSale.result.fiscalError ? (
              <Alert color="orange" variant="light" title="Чек ще не передано в ДПС">
                <Stack gap="xs">
                  <Text size="xs">
                    {completedSale.result.fiscalError || 'Фіскальний чек ще не сформувався. Натисніть «Повторити в ДПС».'}
                  </Text>
                  <Text size="xs" c="dimmed">
                    Продаж, товари та оплата вже збережені.
                  </Text>
                  {canSell ? (
                    <div>
                      <Button
                        size="xs"
                        color="orange"
                        leftSection={<IconRefresh size={14} />}
                        loading={retryingFiscal}
                        onClick={() => void handleRetryFiscal()}
                      >
                        Повторити в ДПС
                      </Button>
                    </div>
                  ) : null}
                </Stack>
              </Alert>
            ) : (
              <div className="pos-receipt-nonfiscal">
                <Group justify="space-between" align="center" wrap="wrap" gap="xs">
                  <div>
                    <Text size="xs" fw={600}>Нефіскальний чек</Text>
                    <Text size="xs" c="dimmed">У ДПС (ПРРО) не передавався.</Text>
                  </div>
                  {canSell &&
                  completedSale.result.debtAmount <= 0 &&
                  canFiscalizeForOrg(completedSale.result.orgId, completedSale.result.registerId) ? (
                    <Button
                      size="xs"
                      variant="light"
                      color="teal"
                      leftSection={<IconShieldCheck size={14} />}
                      loading={retryingFiscal}
                      onClick={() => void handleRetryFiscal()}
                    >
                      Фіскалізувати в ДПС
                    </Button>
                  ) : null}
                </Group>
              </div>
            )}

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
              {canSell ? (
                <Button
                  variant="default"
                  size="xs"
                  leftSection={<IconBellRinging size={14} />}
                  onClick={() => openReminderForSale(completedSale.result)}
                >
                  + Нагадування клієнту
                </Button>
              ) : null}
            </Group>

            <Group justify="space-between" mt="xs">
              {isSuperuser && (
                <Button
                  component={DocumentLink}
                  id={completedSale.result.documentId}
                  variant="light"
                  leftSection={<IconFileInvoice size={16} />}
                  onClick={startNewSale}
                >
                  Деталі продажу
                </Button>
              )}
              <Button onClick={startNewSale}>Новий продаж (Enter)</Button>
            </Group>
          </Stack>
        ) : null}
      </Modal>

      {/* POS Return Modal */}
      <Modal
        className="pos-modal"
        opened={!!returnTarget}
        onClose={() => !returnSubmitting && setReturnTarget(null)}
        title={
          <Group gap="xs">
            <IconArrowBackUp size={18} color="var(--mantine-color-orange-6)" />
            <Text fw={700}>Повернення за чеком {returnTarget?.number}</Text>
          </Group>
        }
        size="min(580px, 94vw)"
        radius="lg"
        centered
      >
        {returnTarget ? (
          <Stack gap="sm">
              <Text size="xs" c="dimmed">
                ФОП: <strong>{returnTarget.organization}</strong> · Склад: <strong>{returnTarget.store}</strong> ·
                Як оплатили:{' '}
                {paymentSummaryText(
                  returnTarget.cashAmount,
                  returnTarget.cardAmount,
                  returnTarget.debtAmount,
                  returnTarget.giftCertificateAmount,
                  returnTarget.giftCertificateCode,
                )}
              </Text>

            <div className="pos-return-lines">
              {returnSelectedLines.map((line) => (
                <div key={line.productId} className="pos-return-row">
                  <div style={{ minWidth: 0 }}>
                    <div className="pos-cart-item-title">{line.name}</div>
                    <div className="pos-cart-item-sub">
                      <ProductCode id={line.productId} />Артикул: {line.sku} · Ціна: {formatMoney(line.price)} ₴ · Можна повернути:{' '}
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
                      const parsed = parsePosNumberInput(val)
                      const num = typeof parsed === 'number' ? parsed : 0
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

            {returnDebtOffsetAmount > 0 ? (
              <Alert color="orange" variant="light" p="xs">
                <Text size="xs" fw={600}>
                  За цим чеком клієнт ще винен {formatMoney(returnTarget.currentDue ?? 0)} ₴:{' '}
                  <strong>{formatMoney(returnDebtOffsetAmount)} ₴</strong> піде в рахунок боргу
                  {returnMoneyRefundTotal > 0
                    ? `, а повернути грошима — ${formatMoney(returnMoneyRefundTotal)} ₴.`
                    : '. Гроші з каси видавати не потрібно.'}
                </Text>
              </Alert>
            ) : null}

            <Stack gap="xs">
              {returnMoneyRefundTotal > 0 ? (
                <>
                  <Text size="xs" fw={600}>
                    Як повернути гроші ({formatMoney(returnMoneyRefundTotal)} ₴)
                  </Text>
                  <SegmentedControl
                    fullWidth
                    value={returnPayMode}
                    onChange={(val) => {
                      const next = val as ReturnPayMode
                      setReturnPayMode(next)
                      setReturnMixedDraft(null)
                      if (next === 'mixed') setReturnMixedCash(roundMoney(returnMoneyRefundTotal / 2))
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
                        max={returnMoneyRefundTotal}
                        allowNegative={false}
                        decimalScale={2}
                        suffix=" ₴"
                        value={returnMixedDraft?.field === 'cash' ? returnMixedDraft.value : returnCashAmount}
                        onChange={(val) => {
                          const parsed = parseMoneyFieldValue(val)
                          if (parsed === null) return
                          setReturnMixedDraft({ field: 'cash', value: parsed })
                          setReturnMixedCash(parsed === '' ? 0 : Math.min(returnMoneyRefundTotal, Math.max(0, roundMoney(parsed))))
                        }}
                        onBlur={() => setReturnMixedDraft(null)}
                      />
                      <NumberInput
                        label="Картка"
                        min={0}
                        max={returnMoneyRefundTotal}
                        allowNegative={false}
                        decimalScale={2}
                        suffix=" ₴"
                        value={returnMixedDraft?.field === 'card' ? returnMixedDraft.value : returnCardAmount}
                        onChange={(val) => {
                          const parsed = parseMoneyFieldValue(val)
                          if (parsed === null) return
                          setReturnMixedDraft({ field: 'card', value: parsed })
                          const nextCard = parsed === '' ? 0 : Math.min(returnMoneyRefundTotal, Math.max(0, roundMoney(parsed)))
                          setReturnMixedCash(roundMoney(Math.max(0, returnMoneyRefundTotal - nextCard)))
                        }}
                        onBlur={() => setReturnMixedDraft(null)}
                      />
                    </Group>
                  ) : null}
                </>
              ) : null}

              <TextInput
                label="Причина повернення (необов’язково)"
                placeholder="Наприклад: не підійшов розмір, обмін товару…"
                value={returnReason}
                onChange={(e) => setReturnReason(e.currentTarget.value)}
                maxLength={500}
              />

              {(() => {
                const canFiscalizeTarget =
                  returnMoneyRefundTotal > 0 && canFiscalizeForOrg(returnTarget.orgId, returnTarget.registerId)
                return (
                  <Switch
                    checked={returnFiscal && canFiscalizeTarget}
                    disabled={!canFiscalizeTarget}
                    onChange={(e) => setReturnFiscal(e.currentTarget.checked)}
                    label="Фіскалізувати повернення в ДПС (ПРРО)"
                  />
                )
              })()}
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
            <Text fw={700}>Повернення оформлено · {completedReturn?.number}</Text>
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
                <span>Як повернули</span>
                <strong>
                  {returnPaymentSummaryText(
                    completedReturn.cashAmount,
                    completedReturn.cardAmount,
                    completedReturn.debtOffsetAmount ?? 0,
                  )}
                </strong>
              </div>
              <div>
                <span>ФОП</span>
                <strong>{completedReturn.organization}</strong>
              </div>
              <div>
                <span>За чеком</span>
                <strong>{completedReturn.saleNumber}</strong>
              </div>
            </div>

            {completedReturn.fiscalReceipt ? (
              (() => {
                const { dpsUrl, checkboxUrl, fallbackUrl } = resolveFiscalReceiptLinks(
                  completedReturn.fiscalReceipt,
                  {
                    day: completedReturn.day,
                    createdAt: completedReturn.createdAt,
                    total: completedReturn.total,
                  },
                )
                return (
                  <div className="pos-receipt-ok">
                    <Group justify="space-between" align="center" wrap="wrap" gap="xs">
                      <div>
                        <Text size="xs" c="brand.8" fw={600}>
                          Повернення фіскалізовано в ДПС {completedReturn.fiscalReceipt.isStub ? '(тестовий режим)' : ''}
                        </Text>
                        {completedReturn.fiscalReceipt.fiscalCode ? (
                          <Text size="sm" fw={700} style={{ fontVariantNumeric: 'tabular-nums' }}>
                            Фіскальний код: {completedReturn.fiscalReceipt.fiscalCode}
                          </Text>
                        ) : null}
                      </div>
                      <Group gap={6} wrap="wrap">
                        {dpsUrl ? (
                          <Button
                            component="a"
                            href={dpsUrl}
                            target="_blank"
                            rel="noreferrer"
                            size="xs"
                            variant="light"
                            color="teal"
                            rightSection={<IconExternalLink size={14} />}
                          >
                            Перевірити в ДПС
                          </Button>
                        ) : null}
                        {checkboxUrl ? (
                          <Button
                            component="a"
                            href={checkboxUrl}
                            target="_blank"
                            rel="noreferrer"
                            size="xs"
                            variant="default"
                            rightSection={<IconExternalLink size={14} />}
                          >
                            Чек Checkbox
                          </Button>
                        ) : !dpsUrl && fallbackUrl ? (
                          <Button
                            component="a"
                            href={fallbackUrl}
                            target="_blank"
                            rel="noreferrer"
                            size="xs"
                            variant="default"
                            rightSection={<IconExternalLink size={14} />}
                          >
                            Відкрити чек
                          </Button>
                        ) : null}
                      </Group>
                    </Group>
                  </div>
                )
              })()
            ) : completedReturn.issueFiscalReceipt || completedReturn.fiscalError ? (
              <Alert color="orange" variant="light" title="Чек повернення ще не передано в ДПС">
                <Stack gap="xs">
                  <Text size="xs">
                    {completedReturn.fiscalError || 'Фіскальний чек повернення ще не сформувався.'}
                  </Text>
                  <Text size="xs" c="dimmed">
                    Товари вже повернулися на склад, а суму враховано в касі.
                  </Text>
                  {canSell ? (
                    <div>
                      <Button
                        size="xs"
                        color="orange"
                        leftSection={<IconRefresh size={14} />}
                        loading={retryingReturnFiscal}
                        onClick={() => void handleRetryReturnFiscalModal()}
                      >
                        Повторити в ДПС
                      </Button>
                    </div>
                  ) : null}
                </Stack>
              </Alert>
            ) : (
              <div className="pos-receipt-nonfiscal">
                <Group justify="space-between" align="center" wrap="wrap" gap="xs">
                  <div>
                    <Text size="xs" fw={600}>Нефіскальне повернення</Text>
                    <Text size="xs" c="dimmed">У ДПС (ПРРО) не передавалося.</Text>
                  </div>
                  {canSell &&
                  (completedReturn.cashAmount > 0 || completedReturn.cardAmount > 0) &&
                  canFiscalizeForOrg(completedReturn.orgId, completedReturn.registerId) ? (
                    <Button
                      size="xs"
                      variant="light"
                      color="teal"
                      leftSection={<IconShieldCheck size={14} />}
                      loading={retryingReturnFiscal}
                      onClick={() => void handleRetryReturnFiscalModal()}
                    >
                      Фіскалізувати в ДПС
                    </Button>
                  ) : null}
                </Group>
              </div>
            )}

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
              {isSuperuser && (
                <Button
                  component={DocumentLink}
                  id={completedReturn.documentId}
                  variant="light"
                  leftSection={<IconFileInvoice size={16} />}
                  onClick={() => setCompletedReturn(null)}
                >
                  Деталі повернення
                </Button>
              )}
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
        title="Додати штрихкод до товару"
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
              збережеться для обраного товару, і товар одразу додасться в чек.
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
                    <div className="pos-lookup-info">
                      <div className="pos-lookup-name">{item.name}</div>
                      <div className="pos-lookup-meta">
                        <ProductMeta id={item.id} sku={item.sku} />
                        {item.barcode ? <span>Зараз штрихкод: {item.barcode}</span> : null}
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
        title="Закрити зміну?"
        message={`Зміну «${effectiveRegister?.label ?? ''}» буде закрито і сформовано підсумковий звіт за день.`}
        confirmLabel="Закрити зміну"
        danger
        busy={shiftBusy}
      />

      <Suspense fallback={null}>
        {/* Debt Repayment Modal */}
        {debtModalOpen ? (
          <PosDebtRepaymentModal
            opened
            initialPartnerId={debtModalPartnerId}
            activeRegister={effectiveRegister}
            allRegisters={posEligibleRegisters}
            storeId={effectiveStoreId}
            canPay={canSell && canManageCash}
            onClose={() => setDebtModalOpen(false)}
            onRepaid={() => {
              refreshPosData()
              if (effectiveRegister) refreshShift()
            }}
          />
        ) : null}

        {/* Store Shift, X-Report & Cash In/Out Modal */}
        {shiftModalOpen ? (
          <PosShiftAndCashModal
            opened
            initialTab={shiftModalTab}
            orgId={effectiveOrgId}
            defaultOrgId={context?.defaultStockOrgId ?? null}
            storeId={effectiveStoreId}
            register={effectiveRegister}
            allRegisters={context?.registers ?? []}
            canManageShift={canManageShift}
            onClose={() => setShiftModalOpen(false)}
            onChanged={() => {
              refreshPosData()
              if (effectiveRegister) refreshShift()
            }}
          />
        ) : null}

        {/* Gift Certificates Modal */}
        {certModalOpen ? (
          <PosGiftCertificatesModal
            opened
            orgId={effectiveOrgId}
            storeId={effectiveStoreId}
            register={effectiveRegister}
            selectedClient={selectedClient}
            canSell={canSell && canManageCash}
            canCancel={canManageCash && can(PermissionKeys.Accounting.Post)}
            onClose={() => setCertModalOpen(false)}
            onSold={() => {
              refreshPosData()
              if (effectiveRegister) refreshShift()
            }}
            onApplyToCart={(cert) => {
              applyCertificateToCart(cert)
              setCertModalOpen(false)
              notifySuccess(`Сертифікат ${cert.code} додано до оплати чека (${formatMoney(cert.remainingAmount)} ₴).`)
            }}
          />
        ) : null}

        {/* Quick Reminder Create Modal (from completed sale, recent sale, or Reminders panel) */}
        {reminderModalOpen ? (
          <PosReminderEditorModal
            opened
            seed={reminderModalSeed}
            onClose={() => {
              setReminderModalOpen(false)
              setReminderModalSeed(null)
            }}
            onSaved={() => {
              setRemindersRefreshNonce((n) => n + 1)
              setOpsRefreshNonce((n) => n + 1)
            }}
          />
        ) : null}
      </Suspense>

      <LeaveGuard
        when={cart.length > 0 && !completedSale}
        message="У чеку є неоформлені товари. Вийти зі сторінки та очистити чек?"
      />
    </>
  )
}
