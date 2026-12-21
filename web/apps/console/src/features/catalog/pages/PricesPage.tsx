import { ProductCode, ProductMeta } from '@/shared/ui/ProductCode'
import {
  ActionIcon,
  Alert,
  Badge,
  Button,
  Checkbox,
  CloseButton,
  Group,
  Popover,
  Progress,
  Select,
  SimpleGrid,
  Skeleton,
  Stack,
  Text,
  TextInput,
  Tooltip,
} from '@mantine/core'
import { useDebouncedCallback } from '@mantine/hooks'
import { formatMoney } from '@polivalko/shared/lib/format'
import { searchRecords, ukCompare } from '@polivalko/shared/lib/searchEngine'
import {
  IconAdjustmentsHorizontal,
  IconAlertTriangle,
  IconArrowBackUp,
  IconArrowDown,
  IconArrowsSort,
  IconArrowUp,
  IconCheck,
  IconFilterOff,
  IconListCheck,
  IconPercentage,
  IconRotate2,
  IconSearch,
  IconX,
} from '@tabler/icons-react'
import { memo, useCallback, useEffect, useMemo, useRef, useState, type KeyboardEvent } from 'react'
import { Link, useSearchParams } from 'react-router-dom'
import type { components } from '@polivalko/shared/api/schema'
import { withCsrf } from '@/shared/api/csrf'
import { NETWORK_ERROR, fieldErrors, problemMessage } from '@/shared/api/problem'
import { useApiQuery } from '@/shared/api/useApiQuery'
import { createSmartOptionsFilter, smartOptionsFilter } from '@/shared/lib/smartSelect'
import { AppModal, AppModalFooter } from '@/shared/ui/AppModal'
import { LeaveGuard } from '@/shared/ui/LeaveGuard'
import { ListPage, ListPageBody } from '@/shared/ui/ListPage'
import { PageHeader } from '@/shared/ui/PageHeader'
import { Paginator } from '@/shared/ui/paginator/Paginator'
import { notifyError, notifyInfo, notifySuccess } from '@/shared/ui/notify'
import {
  adjustProductPrices,
  getCategories,
  getProduct,
  getProducts,
  type ProductRow,
  type ProductsQuery,
} from '../api/catalogApi'
import { getBrands } from '../api/dictionariesApi'
import { BulkDiscountModal } from '../components/BulkDiscountModal'
import { ProductThumb } from '../components/ProductThumb'
import { categorySearchMeta, consoleCategoryOptions, descendantIds } from '../lib/categoryTree'
import {
  computeFormulaPrice,
  computeMarginMetrics,
  diffPercent,
  evaluatePriceRisks,
  extractPriceConflicts,
  formatPriceInput,
  isBulkValueValid,
  parsePriceInput,
  parseSignedDecimal,
  resolveEffectiveOldPrice,
  type BulkPriceMode,
  type ComparePriceAction,
  type PriceRisk,
  type PriceRoundingMode,
} from '../lib/priceAdjustment'
import {
  PRICES_PRICE_FILTER_OPTIONS,
  PRICES_SORT_OPTIONS,
  PRICES_STOCK_OPTIONS,
  countActivePriceFilters,
  hasActivePriceFilters,
  patchPricesSearchParams,
  readPricesFilterState,
  resetPricesFilterParams,
  withCurrentOption,
  type PricesSortKey,
} from '../lib/priceFilters'
import { productHref, productName } from '../lib/productFilters'
import '@/shared/ui/filter-bar.css'
import './prices-page.css'

type AdjustChange = components['schemas']['AdjustUpstreamPriceChange']

type RowDraft = {
  priceInput: string
  oldPriceMode: 'unchanged' | 'set' | 'clear'
  oldPriceInput: string
}

type PendingEntry = {
  snapshot: ProductRow
  draft: RowDraft
}

type RiskConfirmationItem = {
  id: string
  sku: string
  name: string
  currentPrice: number
  nextPrice: number
  risks: PriceRisk[]
}

const countFormat = new Intl.NumberFormat('uk-UA')
const qtyFormat = new Intl.NumberFormat('uk-UA', { maximumFractionDigits: 3 })
const signedMoneyFormat = new Intl.NumberFormat('uk-UA', {
  minimumFractionDigits: 2,
  maximumFractionDigits: 2,
  signDisplay: 'always',
})
const signedPctFormat = new Intl.NumberFormat('uk-UA', {
  minimumFractionDigits: 0,
  maximumFractionDigits: 1,
  signDisplay: 'always',
})

const BULK_MODE_OPTIONS: { value: BulkPriceMode; label: string }[] = [
  { value: 'percent', label: 'Змінити на %' },
  { value: 'delta', label: 'Додати / відняти, грн' },
  { value: 'fixed', label: 'Фіксована ціна, грн' },
  { value: 'markup_cost', label: 'Націнка % до закупівельної ціни' },
  { value: 'margin_cost', label: 'Цільова маржа %' },
]

const ROUNDING_OPTIONS: { value: PriceRoundingMode; label: string }[] = [
  { value: 'none', label: 'Без округлення' },
  { value: 'int', label: 'До цілих (1 грн)' },
  { value: '5', label: 'До 5 грн' },
  { value: '10', label: 'До 10 грн' },
  { value: '9', label: 'До ...9 (199, 249)' },
]

const COMPARE_OPTIONS: { value: ComparePriceAction; label: string }[] = [
  { value: 'keep', label: 'Не змінювати стару ціну' },
  { value: 'set_current_as_old', label: 'Поточну зробити перекресленою' },
  { value: 'clear_old', label: 'Прибрати перекреслену ціну' },
]

function rowCurrentPrice(row: ProductRow): number {
  const num = Number(String(row.price.value).replace(',', '.'))
  return Number.isFinite(num) ? Math.round(num * 100) / 100 : 0
}

function rowCurrentOldPrice(row: ProductRow): number | null {
  if (!row.oldPrice) return null
  const num = Number(String(row.oldPrice.value).replace(',', '.'))
  return Number.isFinite(num) ? Math.round(num * 100) / 100 : null
}

function rowLastPurchasePrice(row: ProductRow): number | null {
  if (!row.lastPurchasePrice) return null
  const num = Number(String(row.lastPurchasePrice.value).replace(',', '.'))
  return Number.isFinite(num) && num > 0 ? Math.round(num * 100) / 100 : null
}

function isRowModified(row: ProductRow, draft: RowDraft | undefined): boolean {
  if (!draft) return false
  const parsed = parsePriceInput(draft.priceInput)
  const current = rowCurrentPrice(row)
  const currentOld = rowCurrentOldPrice(row)
  const priceChanged = parsed === null ? draft.priceInput.trim() !== formatPriceInput(current) : parsed !== current
  if (priceChanged) return true
  if (draft.oldPriceMode === 'clear') return currentOld !== null
  if (draft.oldPriceMode === 'set') {
    const parsedOld = parsePriceInput(draft.oldPriceInput)
    return parsedOld === null || parsedOld !== currentOld
  }
  return false
}

function isDraftValid(draft: RowDraft): boolean {
  if (parsePriceInput(draft.priceInput) === null) return false
  if (draft.oldPriceMode === 'set' && parsePriceInput(draft.oldPriceInput) === null) return false
  return true
}

function resolveNextOldPrice(row: ProductRow, draft: RowDraft, nextPrice: number) {
  return resolveEffectiveOldPrice(
    rowCurrentPrice(row),
    rowCurrentOldPrice(row),
    nextPrice,
    draft.oldPriceMode,
    draft.oldPriceMode === 'set' ? parsePriceInput(draft.oldPriceInput) : null,
  )
}

function baseDraftFor(row: ProductRow, currentMap: Record<string, PendingEntry>): RowDraft {
  return (
    currentMap[row.id]?.draft ?? {
      priceInput: formatPriceInput(rowCurrentPrice(row)),
      oldPriceMode: 'unchanged',
      oldPriceInput: '',
    }
  )
}

type PriceTableRowProps = {
  row: ProductRow
  rowIndex: number
  entry: PendingEntry | undefined
  conflictMsg: string | undefined
  selected: boolean
  saving: boolean
  onToggleRow: (id: string) => void
  onSetRowPrice: (row: ProductRow, value: string) => void
  onSetRowOldPrice: (row: ProductRow, value: string) => void
  onToggleClearOldPrice: (row: ProductRow) => void
  onResetRow: (id: string) => void
  onPriceKeyDown: (index: number, rowId: string, event: KeyboardEvent<HTMLInputElement>) => void
  onRegisterInputRef: (rowId: string, el: HTMLInputElement | null) => void
}

const PriceTableRow = memo(function PriceTableRow({
  row,
  rowIndex,
  entry,
  conflictMsg,
  selected,
  saving,
  onToggleRow,
  onSetRowPrice,
  onSetRowOldPrice,
  onToggleClearOldPrice,
  onResetRow,
  onPriceKeyDown,
  onRegisterInputRef,
}: PriceTableRowProps) {
  const snapshot = entry?.snapshot ?? row
  const draft = entry?.draft
  const current = rowCurrentPrice(snapshot)
  const currentOld = rowCurrentOldPrice(snapshot)
  const lastCost = rowLastPurchasePrice(snapshot)
  const modified = Boolean(entry && isRowModified(snapshot, draft))
  const priceInput = draft ? draft.priceInput : formatPriceInput(current)
  const parsedNew = parsePriceInput(priceInput)
  const invalidPrice = modified && parsedNew === null
  const invalidOld = draft?.oldPriceMode === 'set' && parsePriceInput(draft.oldPriceInput) === null
  const rowInvalid = invalidPrice || invalidOld
  const effectivePrice = parsedNew ?? current
  const resolvedOld = draft
    ? resolveNextOldPrice(snapshot, draft, effectivePrice)
    : { oldPrice: currentOld, autoCleared: false }
  const risks =
    modified && !rowInvalid && parsedNew !== null
      ? evaluatePriceRisks(current, parsedNew, resolvedOld.oldPrice, lastCost)
      : []
  const margin = computeMarginMetrics(effectivePrice, lastCost)
  const marginTone = !margin
    ? 'neutral'
    : margin.isBelowCost
      ? 'loss'
      : margin.markupPct < 15
        ? 'low'
        : 'healthy'

  const delta = parsedNew !== null ? Math.round((parsedNew - current) * 100) / 100 : null
  const pct = parsedNew !== null ? diffPercent(current, parsedNew) : null
  const deltaClass = delta === null || delta === 0 ? 'neutral' : delta > 0 ? 'up' : 'down'

  const rowClass = conflictMsg
    ? 'is-conflict'
    : rowInvalid
      ? 'is-invalid'
      : risks.length > 0
        ? 'is-risky'
        : modified
          ? 'is-dirty'
          : undefined

  return (
    <tr className={rowClass}>
      <td>
        <Checkbox
          size="xs"
          aria-label={`Вибрати ${productName(snapshot)}`}
          checked={selected}
          onChange={() => onToggleRow(row.id)}
        />
      </td>
      <td>
        <div className="prices-product-row">
          <ProductThumb url={snapshot.imageUrl} size={26} />
          <div className="prices-product-cell">
            <Link to={productHref(row.id)} className="prices-product-link">
              {productName(snapshot)}
            </Link>
            <span className="prices-mobile-meta"><ProductMeta code={snapshot.internalCode} sku={snapshot.supplierSku} /></span>
            {conflictMsg ? <span className="prices-row-conflict">Конфлікт: {conflictMsg}</span> : null}
            {!conflictMsg && risks.length > 0 ? (
              <span className="prices-row-risk">{risks.map((r) => r.message).join(' · ')}</span>
            ) : null}
          </div>
        </div>
      </td>
      <td className="prices-sku-cell"><ProductCode code={snapshot.internalCode} />{snapshot.supplierSku || '—'}</td>
      <td className="prices-cat-cell">{snapshot.categoryName || '—'}</td>
      <td className="num" data-label="Залишок">{qtyFormat.format(snapshot.availableQuantity ?? snapshot.stock)}</td>
      <td className="num" data-label="Закупівля">
        {snapshot.lastPurchasePrice && lastCost !== null ? (
          <Tooltip
            label={
              margin
                ? `${snapshot.lastPurchaseDay ? `Закупівля від ${snapshot.lastPurchaseDay} · ` : ''}Прибуток: ${signedMoneyFormat.format(margin.profit)} ₴/од. · Націнка: ${signedPctFormat.format(margin.markupPct)}%${margin.marginPct !== null ? ` · Маржа: ${Math.round(margin.marginPct * 10) / 10}%` : ''}`
                : snapshot.lastPurchaseDay
                  ? `Остання закупівля: ${snapshot.lastPurchaseDay}`
                  : 'Остання закупівельна ціна'
            }
          >
            <span>{formatMoney(snapshot.lastPurchasePrice)}</span>
          </Tooltip>
        ) : (
          <span className="prices-delta neutral">—</span>
        )}
      </td>
      <td className="num" data-label="Націнка">
        {margin && effectivePrice > 0 ? (
          <span className={`prices-margin-tag ${marginTone}`}>
            {signedPctFormat.format(margin.markupPct)}%
          </span>
        ) : (
          <span className="prices-delta neutral">—</span>
        )}
      </td>
      <td className="num" data-label="Маржа">
        {margin && effectivePrice > 0 && margin.marginPct !== null ? (
          <span className={`prices-margin-tag ${marginTone}`}>
            {Math.round(margin.marginPct)}%
          </span>
        ) : (
          <span className="prices-delta neutral">—</span>
        )}
      </td>
      <td className="num" data-label="Поточна ціна">
        <div className="prices-current-cell">
          <span>{formatMoney(snapshot.price)}</span>
          {snapshot.oldPrice && currentOld !== null && currentOld > current ? (
            <span className="prices-current-old">{formatMoney(snapshot.oldPrice)}</span>
          ) : null}
        </div>
      </td>
      <td className="num" data-label="Нова ціна, грн">
        <Group justify="flex-end" gap={4} wrap="nowrap">
          <TextInput
            ref={(el) => onRegisterInputRef(row.id, el)}
            className="prices-input"
            size="xs"
            inputMode="decimal"
            aria-label={`Нова ціна для ${snapshot.sku}`}
            value={priceInput}
            error={invalidPrice}
            disabled={saving}
            onChange={(e) => onSetRowPrice(row, e.currentTarget.value)}
            onKeyDown={(e) => onPriceKeyDown(rowIndex, row.id, e)}
          />
        </Group>
      </td>
      <td className="num" data-label="Стара, грн">
        <Group justify="flex-end" gap={4} wrap="nowrap">
          {draft?.oldPriceMode === 'clear' ? (
            <span className="prices-old-clear-tag">Прибрати стару ціну</span>
          ) : (
            <TextInput
              className="prices-input"
              size="xs"
              inputMode="decimal"
              placeholder={
                resolvedOld.autoCleared
                  ? 'Зніметься автоматично'
                  : currentOld !== null
                    ? formatPriceInput(currentOld)
                    : 'Не змінювати'
              }
              aria-label={`Стара ціна для ${snapshot.sku}`}
              value={draft?.oldPriceMode === 'set' ? draft.oldPriceInput : ''}
              error={invalidOld}
              disabled={saving}
              onChange={(e) => onSetRowOldPrice(row, e.currentTarget.value)}
            />
          )}
          <Tooltip
            label={
              draft?.oldPriceMode === 'clear'
                ? 'Залишити стару ціну як є'
                : currentOld === null && draft?.oldPriceMode === 'set'
                  ? 'Очистити введену стару ціну'
                  : 'Прибрати перекреслену ціну'
            }
          >
            <ActionIcon
              size="sm"
              variant={draft?.oldPriceMode === 'clear' ? 'filled' : 'subtle'}
              color={draft?.oldPriceMode === 'clear' ? 'orange' : 'gray'}
              aria-label="Прибрати перекреслену ціну"
              disabled={saving || (currentOld === null && draft?.oldPriceMode !== 'set' && draft?.oldPriceMode !== 'clear')}
              onClick={() => onToggleClearOldPrice(row)}
            >
              <IconX size={13} />
            </ActionIcon>
          </Tooltip>
        </Group>
      </td>
      <td className="num" data-label="Зміна">
        <Group justify="flex-end" gap={4} wrap="nowrap">
          {risks.length > 0 ? (
            <Tooltip label={risks.map((r) => r.message).join(' · ')}>
              <Badge size="xs" color="orange" variant="light" leftSection={<IconAlertTriangle size={11} />}>
                Перевірте
              </Badge>
            </Tooltip>
          ) : null}
          {modified && delta !== null ? (
            <span className={`prices-delta ${deltaClass}`}>
              {delta !== 0 ? `${signedMoneyFormat.format(delta)} ₴` : 'Лише акція'}
              {pct !== null && delta !== 0 ? ` (${signedPctFormat.format(pct)}%)` : ''}
            </span>
          ) : (
            <span className="prices-delta neutral">—</span>
          )}
          {modified ? (
            <Tooltip label="Повернути поточну ціну (Esc)">
              <ActionIcon
                size="sm"
                variant="subtle"
                color="gray"
                aria-label="Скинути рядок"
                disabled={saving}
                onClick={() => onResetRow(row.id)}
              >
                <IconRotate2 size={14} />
              </ActionIcon>
            </Tooltip>
          ) : null}
        </Group>
      </td>
    </tr>
  )
})

let persistedPricesSelected: Set<string> = new Set()

export function PricesPage() {
  const [params, setParams] = useSearchParams()
  const filterState = useMemo(() => readPricesFilterState(params), [params])
  const { q, categoryId, brand, stock: stockFilter, price: priceFilter, sort, page: pageNum, pageSize } = filterState

  const [searchInput, setSearchInput] = useState(q)
  const [seenQ, setSeenQ] = useState(q)
  if (seenQ !== q) {
    setSeenQ(q)
    if (q !== searchInput.trim()) setSearchInput(q)
  }
  const [showChangedOnlyRaw, setShowChangedOnly] = useState(false)
  const [selected, setSelected] = useState<Set<string>>(() => new Set(persistedPricesSelected))
  useEffect(() => {
    persistedPricesSelected = new Set(selected)
  }, [selected])
  const [pending, setPending] = useState<Record<string, PendingEntry>>({})
  const [undoSnapshot, setUndoSnapshot] = useState<Record<string, PendingEntry> | null>(null)
  const [conflictsById, setConflictsById] = useState<Record<string, string>>({})

  // Bulk formula controls
  const [filtersOpen, setFiltersOpen] = useState(false)
  const [formulaOpen, setFormulaOpen] = useState(false)
  const toolbarRef = useRef<HTMLDivElement | null>(null)
  const actionsRef = useRef<HTMLDivElement | null>(null)
  const [collapseCategory, setCollapseCategory] = useState(false)
  const [bulkMode, setBulkMode] = useState<BulkPriceMode>('percent')

  useEffect(() => {
    const node = toolbarRef.current
    if (!node || typeof ResizeObserver === 'undefined') return
    const updateFit = () => {
      const actionsWidth = actionsRef.current?.offsetWidth ?? 460
      const needed = actionsWidth + 520 + 16
      setCollapseCategory(node.clientWidth > 0 && node.clientWidth < needed)
    }
    updateFit()
    const observer = new ResizeObserver(updateFit)
    observer.observe(node)
    if (actionsRef.current) observer.observe(actionsRef.current)
    return () => observer.disconnect()
  }, [])
  const [bulkValue, setBulkValue] = useState('')
  const [rounding, setRounding] = useState<PriceRoundingMode>('int')
  const [compareAction, setCompareAction] = useState<ComparePriceAction>('keep')

  // Save state & mutex
  const [saving, setSaving] = useState(false)
  const [saveProgress, setSaveProgress] = useState<{ done: number; total: number } | null>(null)
  const [saveError, setSaveError] = useState<string | null>(null)
  const [riskModalItems, setRiskModalItems] = useState<RiskConfirmationItem[] | null>(null)
  const submitting = useRef(false)
  const priceInputRefs = useRef<Map<string, HTMLInputElement>>(new Map())

  const query = useMemo<ProductsQuery>(() => {
    const next: ProductsQuery = {
      page: pageNum,
      pageSize,
      archived: false,
    }
    if (q) next.q = q
    if (categoryId) next.categoryId = categoryId
    if (brand) next.brand = brand
    if (stockFilter !== 'all') next.stock = stockFilter
    if (priceFilter !== 'all') next.price = priceFilter
    if (sort) next.sort = sort
    return next
  }, [brand, categoryId, pageNum, pageSize, priceFilter, q, sort, stockFilter])

  const productsQuery = useApiQuery(
    `catalog-prices:${JSON.stringify(query)}`,
    (signal) => getProducts(query, signal),
    { keepPrevious: true },
  )
  const categoriesQuery = useApiQuery('catalog-categories', () => getCategories(), { staleTime: 180_000 })
  const brandsQuery = useApiQuery('catalog-brands', () => getBrands(), { staleTime: 180_000 })

  const categoryOptions = useMemo(() => consoleCategoryOptions(categoriesQuery.data ?? []), [categoriesQuery.data])
  const categoryFilter = useMemo(
    () => createSmartOptionsFilter(categorySearchMeta(categoriesQuery.data ?? [])),
    [categoriesQuery.data],
  )
  const categoryNameSet = useMemo(() => {
    if (!categoryId) return null
    const ids = descendantIds(categoriesQuery.data ?? [], categoryId)
    const names = new Set<string>()
    for (const c of categoriesQuery.data ?? []) {
      if (ids.has(c.id)) names.add(c.name.trim().toLowerCase())
    }
    return names
  }, [categoriesQuery.data, categoryId])
  const brandOptions = useMemo(
    () =>
      (brandsQuery.data ?? [])
        .slice()
        .sort((a, b) => ukCompare(a.name, b.name))
        .map((item) => ({ value: item.name, label: item.name })),
    [brandsQuery.data],
  )

  const page = productsQuery.data
  const serverRows = useMemo(
    () => (productsQuery.status === 'error' || productsQuery.status === 'forbidden' ? [] : (page?.items ?? [])),
    [page, productsQuery.status],
  )

  const allPendingEntries = useMemo(() => Object.values(pending), [pending])
  const totalDirtyCount = allPendingEntries.length
  const showChangedOnly = showChangedOnlyRaw && totalDirtyCount > 0

  const invalidPendingCount = useMemo(
    () => allPendingEntries.filter((entry) => !isDraftValid(entry.draft)).length,
    [allPendingEntries],
  )

  const conflictCount = Object.keys(conflictsById).length

  const displayedRows = useMemo(() => {
    if (!showChangedOnly) return serverRows
    let rows = allPendingEntries.map((entry) => entry.snapshot)
    if (categoryNameSet) {
      rows = rows.filter((row) => categoryNameSet.has((row.categoryName ?? '').trim().toLowerCase()))
    }
    if (stockFilter !== 'all') {
      rows = rows.filter((row) => {
        const avail = row.availableQuantity ?? row.stock
        if (stockFilter === 'in') return avail > 0
        if (stockFilter === 'low') return avail > 0 && avail <= 3
        return avail <= 0
      })
    }
    if (priceFilter !== 'all') {
      rows = rows.filter((row) => {
        const current = rowCurrentPrice(row)
        const old = rowCurrentOldPrice(row)
        const cost = rowLastPurchasePrice(row)
        if (priceFilter === 'zero') return current <= 0
        if (priceFilter === 'sale') return old !== null && old > current
        return cost !== null && current < cost
      })
    }
    const term = searchInput.trim()
    if (term) {
      rows = searchRecords(rows, term, {
        fields: [
          { name: 'name', weight: 10, value: (row) => [row.displayName, row.name] },
          { name: 'sku', weight: 12, isCode: true, value: (row) => row.sku },
          { name: 'category', weight: 5, value: (row) => row.categoryName },
        ],
      }).map((hit) => hit.item)
    }
    if (!sort && term) return rows
    const sorted = [...rows]
    sorted.sort((a, b) => {
      switch (sort) {
        case 'name_desc':
          return ukCompare(productName(b), productName(a))
        case 'sku_asc':
          return ukCompare(a.sku, b.sku)
        case 'sku_desc':
          return ukCompare(b.sku, a.sku)
        case 'price_asc':
          return rowCurrentPrice(a) - rowCurrentPrice(b) || ukCompare(productName(a), productName(b))
        case 'price_desc':
          return rowCurrentPrice(b) - rowCurrentPrice(a) || ukCompare(productName(a), productName(b))
        case 'stock_asc':
          return (a.availableQuantity ?? a.stock) - (b.availableQuantity ?? b.stock) || ukCompare(productName(a), productName(b))
        case 'stock_desc':
          return (b.availableQuantity ?? b.stock) - (a.availableQuantity ?? a.stock) || ukCompare(productName(a), productName(b))
        case 'updated_desc':
          return (b.updatedAt ?? '').localeCompare(a.updatedAt ?? '') || ukCompare(productName(a), productName(b))
        case 'name_asc':
        default:
          return ukCompare(productName(a), productName(b))
      }
    })
    return sorted
  }, [allPendingEntries, categoryNameSet, priceFilter, searchInput, serverRows, showChangedOnly, sort, stockFilter])

  function updateParams(patch: Record<string, string | number | null>) {
    const mergedPatch =
      !('q' in patch) && searchInput.trim() !== q
        ? { ...patch, q: searchInput.trim() }
        : patch
    setSelected(new Set())
    setParams((prev) => patchPricesSearchParams(prev, mergedPatch), { replace: true })
  }

  const commitSearch = useDebouncedCallback((value: string) => {
    setSelected(new Set())
    setParams((prev) => patchPricesSearchParams(prev, { q: value.trim(), page: 1 }), { replace: true })
  }, 350)

  function handleSearchChange(value: string) {
    setSearchInput(value)
    commitSearch(value)
  }

  function clearSearch() {
    commitSearch.cancel()
    setSearchInput('')
    setSelected(new Set())
    setParams((prev) => patchPricesSearchParams(prev, { q: null, page: 1 }), { replace: true })
  }

  function changeFilter(patch: Record<string, string | number | null>) {
    commitSearch.cancel()
    updateParams(patch)
  }

  function resetFilters() {
    commitSearch.cancel()
    setSearchInput('')
    setSelected(new Set())
    setParams((prev) => resetPricesFilterParams(prev), { replace: true })
  }

  function toggleHeaderSort(ascKey: PricesSortKey, descKey: PricesSortKey, descFirst = false) {
    const nextSort: PricesSortKey = descFirst
      ? sort === descKey
        ? ascKey
        : sort === ascKey
          ? ''
          : descKey
      : sort === ascKey
        ? descKey
        : sort === descKey
          ? ''
          : ascKey
    changeFilter({ sort: nextSort || null, page: 1 })
  }

  function sortIcon(ascKey: PricesSortKey, descKey: PricesSortKey) {
    if (sort === ascKey) return <IconArrowUp size={13} stroke={2} aria-hidden="true" />
    if (sort === descKey) return <IconArrowDown size={13} stroke={2} aria-hidden="true" />
    return <IconArrowsSort size={13} stroke={1.6} style={{ opacity: 0.45 }} aria-hidden="true" />
  }

  const popoverFilterCount = countActivePriceFilters(filterState) - (!collapseCategory && categoryId ? 1 : 0) + (sort ? 1 : 0)
  const hasFilters = hasActivePriceFilters(filterState) || Boolean(searchInput.trim())

  const visibleSelectedCount = useMemo(
    () => displayedRows.reduce((acc, row) => acc + (selected.has(row.id) ? 1 : 0), 0),
    [displayedRows, selected],
  )
  const allVisibleSelected = displayedRows.length > 0 && visibleSelectedCount === displayedRows.length

  function toggleAllVisible() {
    if (allVisibleSelected) {
      setSelected(new Set())
    } else {
      setSelected(new Set(displayedRows.map((row) => row.id)))
    }
  }

  const displayedRowsRef = useRef(displayedRows)
  const totalDirtyCountRef = useRef(totalDirtyCount)
  useEffect(() => {
    displayedRowsRef.current = displayedRows
    totalDirtyCountRef.current = totalDirtyCount
  }, [displayedRows, totalDirtyCount])

  const registerPriceInputRef = useCallback((rowId: string, el: HTMLInputElement | null) => {
    if (el) priceInputRefs.current.set(rowId, el)
    else priceInputRefs.current.delete(rowId)
  }, [])

  const toggleRow = useCallback((id: string) => {
    setSelected((prev) => {
      const next = new Set(prev)
      if (next.has(id)) next.delete(id)
      else next.add(id)
      return next
    })
  }, [])

  const updateDraft = useCallback((row: ProductRow, transform: (draft: RowDraft) => RowDraft) => {
    if (totalDirtyCountRef.current === 0) setShowChangedOnly(false)
    setSaveError(null)
    setUndoSnapshot(null)
    setConflictsById((prev) => {
      if (!(row.id in prev)) return prev
      const next = { ...prev }
      delete next[row.id]
      return next
    })
    setPending((prev) => {
      const snapshot = prev[row.id]?.snapshot ?? row
      const nextDraft = transform(baseDraftFor(snapshot, prev))
      if (!isRowModified(snapshot, nextDraft)) {
        const rest = { ...prev }
        delete rest[row.id]
        return rest
      }
      return { ...prev, [row.id]: { snapshot, draft: nextDraft } }
    })
  }, [])

  const setRowPrice = useCallback((row: ProductRow, value: string) => {
    updateDraft(row, (base) => ({ ...base, priceInput: value }))
  }, [updateDraft])

  const setRowOldPrice = useCallback((row: ProductRow, value: string) => {
    const trimmed = value.trim()
    updateDraft(row, (base) =>
      trimmed ? { ...base, oldPriceMode: 'set', oldPriceInput: value } : { ...base, oldPriceMode: 'unchanged', oldPriceInput: '' },
    )
  }, [updateDraft])

  const toggleClearOldPrice = useCallback((row: ProductRow) => {
    const hasExistingOld = rowCurrentOldPrice(row) !== null
    updateDraft(row, (base) => {
      if (!hasExistingOld) {
        return { ...base, oldPriceMode: 'unchanged', oldPriceInput: '' }
      }
      return base.oldPriceMode === 'clear'
        ? { ...base, oldPriceMode: 'unchanged', oldPriceInput: '' }
        : { ...base, oldPriceMode: 'clear', oldPriceInput: '' }
    })
  }, [updateDraft])

  const resetRow = useCallback((id: string) => {
    setUndoSnapshot(null)
    setConflictsById((prev) => {
      if (!(id in prev)) return prev
      const next = { ...prev }
      delete next[id]
      return next
    })
    setPending((prev) => {
      const rest = { ...prev }
      delete rest[id]
      return rest
    })
  }, [])

  function discardAll() {
    setPending({})
    setUndoSnapshot(null)
    setConflictsById({})
    setSaveError(null)
    setShowChangedOnly(false)
  }

  function resolveConflictsAndReload() {
    const conflictIds = new Set(Object.keys(conflictsById))
    if (conflictIds.size === 0) return
    setPending((prev) => {
      const next = { ...prev }
      for (const id of conflictIds) delete next[id]
      return next
    })
    setConflictsById({})
    setSaveError(null)
    productsQuery.reload()
    notifyInfo(`Скинуто ${countFormat.format(conflictIds.size)} конфліктних рядків і оновлено таблицю.`)
  }

  const handlePriceKeyDown = useCallback((index: number, rowId: string, event: KeyboardEvent<HTMLInputElement>) => {
    if (event.key === 'Escape') {
      event.preventDefault()
      resetRow(rowId)
      return
    }
    if (event.key === 'Enter' || event.key === 'ArrowDown' || event.key === 'ArrowUp') {
      event.preventDefault()
      const nextIndex = event.key === 'ArrowUp' ? index - 1 : index + 1
      const targetRow = displayedRowsRef.current[nextIndex]
      if (!targetRow) return
      const input = priceInputRefs.current.get(targetRow.id)
      if (input) {
        input.focus()
        input.select()
      }
    }
  }, [resetRow])

  const bulkValueTrimmed = bulkValue.trim()
  const parsedBulkValue = parseSignedDecimal(bulkValue)
  const bulkValueValid = isBulkValueValid(bulkMode, parsedBulkValue)
  const bulkValueInvalid = bulkValueTrimmed !== '' && !bulkValueValid
  const canApplyFormula =
    displayedRows.length > 0 && !bulkValueInvalid && (bulkValueValid || compareAction !== 'keep')

  function applyFormula() {
    if (!canApplyFormula) return
    if (totalDirtyCount === 0) setShowChangedOnly(false)
    setSaveError(null)
    const previousPending = { ...pending }
    const targets = visibleSelectedCount > 0 ? displayedRows.filter((row) => selected.has(row.id)) : displayedRows
    let touched = 0
    let mutated = false
    let skippedNoCost = 0
    const next = { ...pending }
    for (const row of targets) {
      const snapshot = next[row.id]?.snapshot ?? row
      const current = rowCurrentPrice(snapshot)
      const currentOld = rowCurrentOldPrice(snapshot)
      const lastCost = rowLastPurchasePrice(snapshot)
      const base = baseDraftFor(snapshot, next)
      let nextPrice: number
      if (bulkValueValid && parsedBulkValue !== null) {
        const computed = computeFormulaPrice(current, lastCost, bulkMode, parsedBulkValue, rounding)
        if (computed === null) {
          skippedNoCost++
          continue
        }
        nextPrice = computed
      } else {
        nextPrice = parsePriceInput(base.priceInput) ?? current
      }

      let oldPriceMode = base.oldPriceMode
      let oldPriceInput = base.oldPriceInput
      if (compareAction === 'set_current_as_old') {
        if (current > nextPrice) {
          oldPriceMode = 'set'
          oldPriceInput = formatPriceInput(current)
        }
      } else if (compareAction === 'clear_old') {
        oldPriceMode = currentOld !== null ? 'clear' : 'unchanged'
        oldPriceInput = ''
      }

      const candidate: RowDraft = {
        priceInput: formatPriceInput(nextPrice),
        oldPriceMode,
        oldPriceInput,
      }
      const hadBefore = row.id in previousPending
      if (isRowModified(snapshot, candidate)) {
        const prevDraft = previousPending[row.id]?.draft
        const changed =
          !prevDraft ||
          prevDraft.priceInput !== candidate.priceInput ||
          prevDraft.oldPriceMode !== candidate.oldPriceMode ||
          prevDraft.oldPriceInput !== candidate.oldPriceInput
        next[row.id] = { snapshot, draft: candidate }
        if (changed) mutated = true
        touched++
      } else if (hadBefore) {
        delete next[row.id]
        mutated = true
      }
    }
    if (!mutated) {
      const reason =
        skippedNoCost > 0
          ? `Пропущено ${countFormat.format(skippedNoCost)} товарів — немає закупівельної ціни.`
          : 'Ціни не змінилися за цією формулою.'
      notifyInfo(reason)
      return
    }
    setUndoSnapshot(previousPending)
    setPending(next)
    const skippedNote =
      skippedNoCost > 0 ? ` (${countFormat.format(skippedNoCost)} пропущено — немає закупівельної ціни)` : ''
    notifyInfo(
      `Формулу застосовано до ${countFormat.format(touched)} товарів у чернетці${skippedNote}. Перевірте й натисніть «Зберегти».`,
    )
  }

  function undoLastFormula() {
    if (!undoSnapshot) return
    setPending(undoSnapshot)
    setUndoSnapshot(null)
    setSaveError(null)
    notifyInfo('Останню масову формулу скасовано.')
  }

  function requestSave() {
    if (submitting.current || totalDirtyCount === 0 || invalidPendingCount > 0) return

    const risky: RiskConfirmationItem[] = []
    for (const entry of allPendingEntries) {
      const current = rowCurrentPrice(entry.snapshot)
      const nextPrice = parsePriceInput(entry.draft.priceInput)
      if (nextPrice === null) continue
      const { oldPrice: nextOld } = resolveNextOldPrice(entry.snapshot, entry.draft, nextPrice)
      const lastCost = rowLastPurchasePrice(entry.snapshot)
      const risks = evaluatePriceRisks(current, nextPrice, nextOld, lastCost)
      if (risks.length > 0) {
        risky.push({
          id: entry.snapshot.id,
          sku: entry.snapshot.sku,
          name: productName(entry.snapshot),
          currentPrice: current,
          nextPrice,
          risks,
        })
      }
    }

    if (risky.length > 0) {
      setRiskModalItems(risky)
      return
    }

    void executeSave()
  }

  async function executeSave() {
    if (submitting.current || allPendingEntries.length === 0 || invalidPendingCount > 0) return
    submitting.current = true
    setRiskModalItems(null)
    setSaving(true)
    setSaveError(null)
    setConflictsById({})

    try {
      const entries = [...allPendingEntries]
      const fallbackNeeded = entries.filter((e) => !e.snapshot.priceUpdatedAt)
      const fallbackDetails = new Map<string, components['schemas']['ConsoleProductDto']>()
      const preflightConflicts: Record<string, string> = {}

      // Rolling-deploy fallback only if list endpoint hasn't returned priceUpdatedAt yet
      for (let i = 0; i < fallbackNeeded.length; i += 8) {
        const batch = fallbackNeeded.slice(i, i + 8)
        const results = await Promise.all(batch.map((entry) => getProduct(entry.snapshot.id, 'no-store')))
        for (let j = 0; j < batch.length; j++) {
          const entry = batch[j]!
          const detail = results[j]?.data
          if (!detail || detail.isArchived) {
            preflightConflicts[entry.snapshot.id] = detail?.isArchived ? 'Товар перенесено в архів' : 'Товар не знайдено'
            continue
          }
          const serverPrice = Math.round(Number(String(detail.navkolo.price.value).replace(',', '.')) * 100) / 100
          if (serverPrice !== rowCurrentPrice(entry.snapshot)) {
            preflightConflicts[entry.snapshot.id] = `Ціну вже змінив інший користувач (${formatMoney(detail.navkolo.price)})`
            continue
          }
          fallbackDetails.set(entry.snapshot.id, detail)
        }
      }

      if (Object.keys(preflightConflicts).length > 0) {
        setConflictsById(preflightConflicts)
        setSaveError(`Виявлено конфлікти у ${Object.keys(preflightConflicts).length} товарах — вони підсвічені червоним.`)
        return
      }

      const prepared: { id: string; change: AdjustChange }[] = []
      const noopIds: string[] = []

      for (const entry of entries) {
        const newPrice = parsePriceInput(entry.draft.priceInput)
        if (newPrice === null) continue

        const detail = fallbackDetails.get(entry.snapshot.id)
        const expectedSku = detail ? detail.navkolo.sku : entry.snapshot.sku
        const expectedPrice = detail
          ? Math.round(Number(String(detail.navkolo.price.value).replace(',', '.')) * 100) / 100
          : rowCurrentPrice(entry.snapshot)
        const expectedOldPrice = detail
          ? detail.navkolo.oldPrice
            ? Math.round(Number(String(detail.navkolo.oldPrice.value).replace(',', '.')) * 100) / 100
            : null
          : rowCurrentOldPrice(entry.snapshot)
        const expectedPriceUpdatedAt = detail ? detail.navkolo.priceUpdatedAt : entry.snapshot.priceUpdatedAt!

        let replaceOldPrice = false
        let oldPrice: number | null = null
        if (entry.draft.oldPriceMode === 'set') {
          replaceOldPrice = true
          oldPrice = parsePriceInput(entry.draft.oldPriceInput)
        } else if (entry.draft.oldPriceMode === 'clear') {
          replaceOldPrice = true
          oldPrice = null
        } else if (expectedOldPrice !== null && (expectedOldPrice > expectedPrice) !== (expectedOldPrice > newPrice)) {
          replaceOldPrice = true
          oldPrice = expectedOldPrice > newPrice ? expectedOldPrice : null
        }

        if (newPrice === expectedPrice && (!replaceOldPrice || oldPrice === expectedOldPrice)) {
          noopIds.push(entry.snapshot.id)
          continue
        }

        prepared.push({
          id: entry.snapshot.id,
          change: {
            productId: entry.snapshot.id,
            expectedSku,
            expectedPrice,
            expectedOldPrice,
            expectedPriceUpdatedAt,
            price: newPrice,
            replaceOldPrice,
            oldPrice,
          },
        })
      }

      if (noopIds.length > 0 && prepared.length === 0) {
        discardAll()
        notifyInfo('Змін цін немає.')
        return
      }

      const chunkSize = 200
      const totalChunks = Math.ceil(prepared.length / chunkSize)
      let updatedTotal = 0
      const committedIds = new Set<string>(noopIds)

      for (let chunkIdx = 0; chunkIdx < totalChunks; chunkIdx++) {
        setSaveProgress({ done: chunkIdx, total: totalChunks })
        const slice = prepared.slice(chunkIdx * chunkSize, (chunkIdx + 1) * chunkSize)
        const result = await withCsrf((headers) =>
          adjustProductPrices(
            headers,
            slice.map((s) => s.change),
          ),
        )

        if (!result.response.ok || !result.data) {
          // Clear any earlier chunks that already committed cleanly so retry is idempotent
          if (committedIds.size > 0) {
            setPending((prev) => {
              const next = { ...prev }
              for (const id of committedIds) delete next[id]
              return next
            })
            productsQuery.reload()
          }

          if (result.response.status === 409) {
            const parsedConflicts = extractPriceConflicts(result.error)
            if (Object.keys(parsedConflicts).length > 0) {
              setConflictsById(parsedConflicts)
              setSaveError(
                `Конфлікт у ${Object.keys(parsedConflicts).length} товарах (ціну або статус змінено паралельно). Конфліктні рядки підсвічені червоним.`,
              )
            } else {
              setSaveError('Конфлікт оновлення: ціну або акцію змінили паралельно. Оновіть таблицю й повторіть.')
            }
          } else {
            setSaveError(fieldErrors(result.error).changes ?? problemMessage(result.error, 'Не вдалося зберегти ціни.'))
          }
          return
        }

        updatedTotal += result.data.updated
        for (const item of slice) committedIds.add(item.id)
      }

      setPending((prev) => {
        const next = { ...prev }
        for (const id of committedIds) delete next[id]
        return next
      })
      setShowChangedOnly(false)
      setUndoSnapshot(null)
      setSelected(new Set())
      productsQuery.reload()
      notifySuccess(`Оновлено ціни: ${countFormat.format(updatedTotal)} товарів`)
    } catch {
      setSaveError(NETWORK_ERROR)
      notifyError(NETWORK_ERROR)
    } finally {
      submitting.current = false
      setSaving(false)
      setSaveProgress(null)
    }
  }

  const pager = !showChangedOnly ? (
    <Paginator
      page={pageNum}
      pageSize={pageSize}
      totalPages={page?.totalPages}
      isLoading={productsQuery.isFetching}
      onPageChange={(next) => changeFilter({ page: next })}
      onPageSizeChange={(size) => changeFilter({ pageSize: size, page: 1 })}
      onRefresh={productsQuery.reload}
    />
  ) : null

  const [groupDiscountOpen, setGroupDiscountOpen] = useState(false)

  return (
    <ListPage className="catalog-products-page">
      <LeaveGuard when={totalDirtyCount > 0} message="Зміни цін не збережено. Піти зі сторінки без збереження?" />
      <PageHeader
        title="Коригування цін"
        actions={
          <>
            <Button
              leftSection={<IconPercentage size={15} />}
              disabled={saving}
              onClick={() => setGroupDiscountOpen(true)}
            >
              {selected.size > 0 ? `Знижка на вибрані (${selected.size})` : 'Знижка на групу'}
            </Button>
            {totalDirtyCount > 0 ? (
              <Button
                variant={showChangedOnly ? 'filled' : 'light'}
                leftSection={<IconListCheck size={16} />}
                disabled={saving}
                onClick={() => setShowChangedOnly(!showChangedOnly)}
              >
                Лише змінені ({totalDirtyCount})
              </Button>
            ) : null}
            {totalDirtyCount > 0 ? (
              <Button variant="default" leftSection={<IconRotate2 size={16} />} disabled={saving} onClick={discardAll}>
                Скасувати ({totalDirtyCount})
              </Button>
            ) : null}
            <Button
              leftSection={<IconCheck size={16} />}
              loading={saving}
              disabled={totalDirtyCount === 0 || invalidPendingCount > 0}
              onClick={requestSave}
            >
              Зберегти зміни{totalDirtyCount > 0 ? ` (${totalDirtyCount})` : ''}
            </Button>
          </>
        }
      />

      <div className="prices-register">
        <div className="prices-toolbar" role="search" aria-label="Пошук і фільтри цін">
          <div ref={toolbarRef} className="prices-toolbar-row">
            <div className="prices-toolbar-fields">
              <TextInput
                className="prices-toolbar-search"
                aria-label="Пошук"
                placeholder={showChangedOnly ? 'Пошук серед змінених товарів…' : 'Пошук: назва, артикул, бренд…'}
                leftSection={<IconSearch size={16} stroke={1.7} />}
                value={searchInput}
                autoComplete="off"
                spellCheck={false}
                onChange={(e) => handleSearchChange(e.currentTarget.value)}
                onKeyDown={(e) => {
                  if (e.key === 'Enter') commitSearch.flush()
                }}
                rightSection={
                  searchInput ? (
                    <CloseButton size="sm" aria-label="Очистити пошук" onClick={clearSearch} />
                  ) : null
                }
              />

              {!collapseCategory ? (
                <Select
                  className="prices-toolbar-category"
                  aria-label="Категорія"
                  placeholder="Усі категорії"
                  data={withCurrentOption(categoryOptions, categoryId, 'Поточна категорія')}
                  value={categoryId || null}
                  searchable
                  clearable
                  filter={categoryFilter}
                  nothingFoundMessage="Нічого не знайдено"
                  onChange={(val) => changeFilter({ categoryId: val, page: 1 })}
                />
              ) : null}

              <Popover
                opened={filtersOpen}
                onChange={setFiltersOpen}
                width={500}
                position="bottom-start"
                middlewares={{ shift: { crossAxis: true, padding: 8 } }}
                shadow="md"
                withinPortal
                trapFocus={false}
                closeOnClickOutside
              >
                <Popover.Target>
                  <Button
                    className="prices-toolbar-pill-btn"
                    variant={filtersOpen || popoverFilterCount > 0 ? 'filled' : 'default'}
                    aria-expanded={filtersOpen}
                    leftSection={<IconAdjustmentsHorizontal size={16} stroke={1.7} />}
                    rightSection={popoverFilterCount > 0 ? <span className="app-filter-toggle-count">{popoverFilterCount}</span> : null}
                    onClick={() => setFiltersOpen((o) => !o)}
                  >
                    Фільтри
                  </Button>
                </Popover.Target>
                <Popover.Dropdown className="app-filter-popover-dropdown">
                  <Group justify="space-between" mb="xs">
                    <Text size="sm" fw={600}>Фільтри та сортування</Text>
                    {hasFilters ? (
                      <Button size="compact-xs" variant="subtle" color="gray" onClick={() => { resetFilters(); setFiltersOpen(false) }}>
                        Очистити
                      </Button>
                    ) : null}
                  </Group>
                  <SimpleGrid cols={{ base: 1, sm: 2 }} spacing="xs">
                    {collapseCategory ? (
                      <Select
                        label="Категорія"
                        placeholder="Усі категорії"
                        data={withCurrentOption(categoryOptions, categoryId, 'Поточна категорія')}
                        value={categoryId || null}
                        searchable
                        clearable
                        filter={categoryFilter}
                        comboboxProps={{ withinPortal: false }}
                        nothingFoundMessage="Нічого не знайдено"
                        onChange={(val) => changeFilter({ categoryId: val, page: 1 })}
                      />
                    ) : null}
                    <Select
                      label="Бренд"
                      placeholder="Усі бренди"
                      data={withCurrentOption(brandOptions, brand, brand)}
                      value={brand || null}
                      searchable
                      clearable
                      filter={smartOptionsFilter}
                      comboboxProps={{ withinPortal: false }}
                      nothingFoundMessage="Нічого не знайдено"
                      onChange={(val) => changeFilter({ brand: val, page: 1 })}
                    />
                    <Select
                      label="Наявність"
                      data={PRICES_STOCK_OPTIONS}
                      value={stockFilter}
                      allowDeselect={false}
                      comboboxProps={{ withinPortal: false }}
                      onChange={(val) => changeFilter({ stock: val ?? 'all', page: 1 })}
                    />
                    <Select
                      label="Ціна"
                      data={PRICES_PRICE_FILTER_OPTIONS}
                      value={priceFilter}
                      allowDeselect={false}
                      comboboxProps={{ withinPortal: false }}
                      onChange={(val) => changeFilter({ price: val ?? 'all', page: 1 })}
                    />
                    <Select
                      label="Сортування"
                      data={PRICES_SORT_OPTIONS}
                      value={sort}
                      allowDeselect={false}
                      comboboxProps={{ withinPortal: false }}
                      onChange={(val) => changeFilter({ sort: val || null, page: 1 })}
                    />
                  </SimpleGrid>
                  <Group justify="flex-end" mt="sm">
                    <Button size="xs" onClick={() => setFiltersOpen(false)}>Готово</Button>
                  </Group>
                </Popover.Dropdown>
              </Popover>

              <Button
                className="prices-toolbar-pill-btn"
                variant={formulaOpen || visibleSelectedCount > 0 ? 'filled' : 'default'}
                leftSection={<IconPercentage size={15} stroke={1.8} />}
                rightSection={visibleSelectedCount > 0 ? <span className="app-filter-toggle-count">{visibleSelectedCount}</span> : null}
                onClick={() => setFormulaOpen((o) => !o)}
              >
                Формула
              </Button>

              {hasFilters ? (
                <Tooltip label="Скинути фільтри">
                  <ActionIcon variant="default" size={36} radius="xl" aria-label="Скинути фільтри" onClick={resetFilters}>
                    <IconFilterOff size={17} stroke={1.7} />
                  </ActionIcon>
                </Tooltip>
              ) : null}
            </div>

            <div ref={actionsRef} className="prices-toolbar-actions">
              {page && !showChangedOnly ? (
                <span className="app-filter-summary">Товарів: {countFormat.format(page.totalItems)}</span>
              ) : showChangedOnly ? (
                <span className="app-filter-summary">
                  У чернетці: {countFormat.format(displayedRows.length)}
                  {displayedRows.length !== totalDirtyCount ? ` з ${countFormat.format(totalDirtyCount)}` : ''}
                </span>
              ) : null}
              {pager}
            </div>
          </div>
        </div>

        {formulaOpen ? (
          <div className="prices-formula-bar" role="region" aria-label="Масове коригування цін">
          <span className="prices-formula-target">
            {visibleSelectedCount > 0
              ? `Вибрано: ${visibleSelectedCount}`
              : showChangedOnly
                ? `Усі змінені: ${displayedRows.length}`
                : `Уся сторінка: ${displayedRows.length}`}
          </span>
          <Select
            aria-label="Дія"
            size="xs"
            radius="xl"
            w={185}
            allowDeselect={false}
            data={BULK_MODE_OPTIONS}
            value={bulkMode}
            onChange={(v) => setBulkMode((v as BulkPriceMode) ?? 'percent')}
          />
          <TextInput
            aria-label={
              bulkMode === 'percent'
                ? 'Відсоток (напр. 10 або -15)'
                : bulkMode === 'delta'
                  ? 'Сума, грн (напр. 25 або -10)'
                  : bulkMode === 'markup_cost'
                    ? 'Націнка до закупівельної ціни, %'
                    : bulkMode === 'margin_cost'
                      ? 'Цільова маржа, % (0–98)'
                      : 'Нова ціна, грн'
            }
            size="xs"
            radius="xl"
            w={150}
            inputMode="decimal"
            error={bulkValueInvalid}
            placeholder={
              bulkMode === 'percent'
                ? 'Відсоток, напр. +10'
                : bulkMode === 'delta'
                  ? 'Сума, грн (+25)'
                  : bulkMode === 'markup_cost'
                    ? 'Націнка, % (40)'
                    : bulkMode === 'margin_cost'
                      ? 'Маржа, % (30)'
                      : 'Нова ціна, грн'
            }
            value={bulkValue}
            onChange={(e) => setBulkValue(e.currentTarget.value)}
            onKeyDown={(e) => {
              if (e.key === 'Enter' && canApplyFormula && !saving) {
                e.preventDefault()
                applyFormula()
              }
            }}
          />
          <Select
            aria-label="Округлення"
            size="xs"
            radius="xl"
            w={160}
            allowDeselect={false}
            data={ROUNDING_OPTIONS}
            value={rounding}
            onChange={(v) => setRounding((v as PriceRoundingMode) ?? 'none')}
          />
          <Select
            aria-label="Перекреслена ціна"
            size="xs"
            radius="xl"
            w={205}
            allowDeselect={false}
            data={COMPARE_OPTIONS}
            value={compareAction}
            onChange={(v) => setCompareAction((v as ComparePriceAction) ?? 'keep')}
          />
          <Button
            size="xs"
            radius="xl"
            h={30}
            variant="light"
            leftSection={<IconPercentage size={14} />}
            disabled={!canApplyFormula || saving}
            onClick={applyFormula}
          >
            Застосувати в таблицю
          </Button>
          {undoSnapshot ? (
            <Button
              size="xs"
              radius="xl"
              h={30}
              variant="subtle"
              color="gray"
              leftSection={<IconArrowBackUp size={14} />}
              disabled={saving}
              onClick={undoLastFormula}
            >
              Скасувати формулу
            </Button>
          ) : null}
          </div>
        ) : null}

        {saveProgress && saveProgress.total > 1 ? (
          <Stack gap={4} px="md" py="xs">
            <Text size="xs" c="dimmed">
              Збереження пакета {saveProgress.done + 1} з {saveProgress.total}…
            </Text>
            <Progress value={((saveProgress.done + 1) / saveProgress.total) * 100} size="sm" />
          </Stack>
        ) : null}

        {saveError ? (
          <Alert color="red" role="alert" withCloseButton onClose={() => setSaveError(null)} mx="md" my="xs">
            <Group justify="space-between" align="center" wrap="wrap" gap="xs">
              <span>{saveError}</span>
              {conflictCount > 0 ? (
                <Button size="xs" variant="white" color="red" onClick={resolveConflictsAndReload}>
                  Скинути конфліктні ({conflictCount}) й оновити
                </Button>
              ) : null}
            </Group>
          </Alert>
        ) : null}

        <ListPageBody>
          <div className="prices-table-wrap">
          <table className="prices-table" aria-label="Таблиця коригування цін">
            <thead>
              <tr>
                <th style={{ width: 40 }}>
                  <Checkbox
                    size="xs"
                    aria-label="Вибрати всі на сторінці"
                    checked={allVisibleSelected}
                    indeterminate={visibleSelectedCount > 0 && !allVisibleSelected}
                    onChange={toggleAllVisible}
                  />
                </th>
                <th aria-sort={sort === 'name_asc' ? 'ascending' : sort === 'name_desc' ? 'descending' : 'none'}>
                  <button
                    type="button"
                    style={{ background: 'none', border: 0, padding: 0, font: 'inherit', color: 'inherit', cursor: 'pointer', display: 'inline-flex', alignItems: 'center', gap: 4 }}
                    onClick={() => toggleHeaderSort('name_asc', 'name_desc')}
                  >
                    <span>Товар</span>
                    {sortIcon('name_asc', 'name_desc')}
                  </button>
                </th>
                <th className="prices-sku-cell">Код / Артикул</th>
                <th>Категорія</th>
                <th className="num" aria-sort={sort === 'stock_asc' ? 'ascending' : sort === 'stock_desc' ? 'descending' : 'none'}>
                  <button
                    type="button"
                    style={{ background: 'none', border: 0, padding: 0, font: 'inherit', color: 'inherit', cursor: 'pointer', display: 'inline-flex', alignItems: 'center', gap: 4 }}
                    onClick={() => toggleHeaderSort('stock_asc', 'stock_desc', true)}
                  >
                    <span>Залишок</span>
                    {sortIcon('stock_asc', 'stock_desc')}
                  </button>
                </th>
                <th className="num">Закупівля</th>
                <th className="num">Націнка</th>
                <th className="num">Маржа</th>
                <th className="num" aria-sort={sort === 'price_asc' ? 'ascending' : sort === 'price_desc' ? 'descending' : 'none'}>
                  <button
                    type="button"
                    style={{ background: 'none', border: 0, padding: 0, font: 'inherit', color: 'inherit', cursor: 'pointer', display: 'inline-flex', alignItems: 'center', gap: 4 }}
                    onClick={() => toggleHeaderSort('price_asc', 'price_desc')}
                  >
                    <span>Поточна ціна</span>
                    {sortIcon('price_asc', 'price_desc')}
                  </button>
                </th>
                <th className="num">Нова ціна, грн</th>
                <th className="num">Стара, грн</th>
                <th className="num">Зміна</th>
              </tr>
            </thead>
            <tbody>
              {productsQuery.isLoading && !showChangedOnly ? (
                Array.from({ length: 8 }).map((_, idx) => (
                  <tr key={idx}>
                    <td colSpan={12}>
                      <Skeleton height={28} />
                    </td>
                  </tr>
                ))
              ) : displayedRows.length === 0 ? (
                <tr>
                  <td colSpan={12}>
                    <Text size="sm" c="dimmed" ta="center" py="lg">
                      {productsQuery.status === 'error'
                        ? 'Не вдалося завантажити товари.'
                        : showChangedOnly
                          ? 'Немає змінених товарів у чернетці.'
                          : 'Товарів за цими фільтрами немає.'}
                    </Text>
                  </td>
                </tr>
              ) : (
                displayedRows.map((row, rowIndex) => (
                  <PriceTableRow
                    key={row.id}
                    row={row}
                    rowIndex={rowIndex}
                    entry={pending[row.id]}
                    conflictMsg={conflictsById[row.id]}
                    selected={selected.has(row.id)}
                    saving={saving}
                    onToggleRow={toggleRow}
                    onSetRowPrice={setRowPrice}
                    onSetRowOldPrice={setRowOldPrice}
                    onToggleClearOldPrice={toggleClearOldPrice}
                    onResetRow={resetRow}
                    onPriceKeyDown={handlePriceKeyDown}
                    onRegisterInputRef={registerPriceInputRef}
                  />
                ))
              )}
            </tbody>
          </table>
        </div>
        {pager ? <div className="app-table-bottom-pager">{pager}</div> : null}
        </ListPageBody>
      </div>

      {riskModalItems ? (
        <AppModal
          opened
          title="Підтвердіть різкі зміни цін"
          closeOnClickOutside={!saving}
          closeOnEscape={!saving}
          withCloseButton={!saving}
          onClose={() => setRiskModalItems(null)}
        >
          <Stack gap="sm">
            <Alert color="orange" icon={<IconAlertTriangle size={16} />}>
              У {countFormat.format(riskModalItems.length)} з {countFormat.format(totalDirtyCount)} товарів виявлено різку зміну
              ціни або обнулення. Переконайтеся, що немає зайвого чи пропущеного нуля.
            </Alert>
            <ul className="prices-risk-list">
              {riskModalItems.slice(0, 30).map((item) => (
                <li key={item.id}>
                  <b>{item.name}</b> ({item.sku}): {formatPriceInput(item.currentPrice)} ₴ →{' '}
                  <b>{formatPriceInput(item.nextPrice)} ₴</b> — {item.risks.map((r) => r.message).join(', ')}
                </li>
              ))}
              {riskModalItems.length > 30 ? <li>…та ще {riskModalItems.length - 30} товарів</li> : null}
            </ul>
          </Stack>
          <AppModalFooter>
            <Button variant="default" disabled={saving} onClick={() => setRiskModalItems(null)}>
              Повернутись до перевірки
            </Button>
            <Button color="orange" loading={saving} onClick={() => void executeSave()}>
              Усе правильно, зберегти ({totalDirtyCount})
            </Button>
          </AppModalFooter>
        </AppModal>
      ) : null}

      <BulkDiscountModal
        opened={groupDiscountOpen}
        onClose={() => setGroupDiscountOpen(false)}
        categories={categoriesQuery.data ?? []}
        initialCategories={
          selected.size === 0 && categoryId ? [{ categoryId, includeSubcategories: true }] : []
        }
        initialProductIds={Array.from(selected)}
        onApplied={() => {
          setSelected(new Set())
          productsQuery.reload()
        }}
      />
    </ListPage>
  )
}
