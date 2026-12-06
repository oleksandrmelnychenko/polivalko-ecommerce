import {
  ActionIcon,
  Alert,
  Button,
  Checkbox,
  Group,
  Select,
  Skeleton,
  Text,
  TextInput,
  Tooltip,
} from '@mantine/core'
import { formatMoney } from '@polivalko/shared/lib/format'
import {
  IconCheck,
  IconFilterOff,
  IconPercentage,
  IconRotate2,
  IconSearch,
  IconX,
} from '@tabler/icons-react'
import { useMemo, useRef, useState } from 'react'
import { Link, useSearchParams } from 'react-router-dom'
import type { components } from '@polivalko/shared/api/schema'
import { withCsrf } from '@/shared/api/csrf'
import { NETWORK_ERROR, fieldErrors, problemMessage } from '@/shared/api/problem'
import { useApiQuery } from '@/shared/api/useApiQuery'
import { FilterBar } from '@/shared/ui/FilterBar'
import { ListPage, ListPageBody } from '@/shared/ui/ListPage'
import { PageHeader } from '@/shared/ui/PageHeader'
import { Paginator } from '@/shared/ui/paginator/Paginator'
import { normalizePageSize } from '@/shared/ui/paginator/pageSize'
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
import { consoleCategoryOptions } from '../lib/categoryTree'
import {
  computeAdjustedPrice,
  diffPercent,
  formatPriceInput,
  parsePriceInput,
  parseSignedDecimal,
  type BulkPriceMode,
  type ComparePriceAction,
  type PriceRoundingMode,
} from '../lib/priceAdjustment'
import { productHref, productName } from '../lib/productFilters'
import './prices-page.css'

type AdjustChange = components['schemas']['AdjustUpstreamPriceChange']

type RowDraft = {
  priceInput: string
  oldPriceMode: 'unchanged' | 'set' | 'clear'
  oldPriceInput: string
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
]

const ROUNDING_OPTIONS: { value: PriceRoundingMode; label: string }[] = [
  { value: 'none', label: 'Без округлення' },
  { value: 'int', label: 'До цілих (1 грн)' },
  { value: '5', label: 'До 5 грн' },
  { value: '10', label: 'До 10 грн' },
  { value: '9', label: 'До ...9 (199, 249)' },
]

const COMPARE_OPTIONS: { value: ComparePriceAction; label: string }[] = [
  { value: 'keep', label: 'Стару ціну не чіпати' },
  { value: 'set_current_as_old', label: 'Поточну зробити перекресленою' },
  { value: 'clear_old', label: 'Прибрати перекреслену ціну' },
]

const STOCK_OPTIONS = [
  { value: 'all', label: 'Будь-який залишок' },
  { value: 'in', label: 'У наявності (> 0)' },
  { value: 'out', label: 'Немає в наявності (0)' },
]

function rowCurrentPrice(row: ProductRow): number {
  const num = Number(String(row.price.value).replace(',', '.'))
  return Number.isFinite(num) ? Math.round(num * 100) / 100 : 0
}

function isRowModified(row: ProductRow, draft: RowDraft | undefined): boolean {
  if (!draft) return false
  const parsed = parsePriceInput(draft.priceInput)
  const current = rowCurrentPrice(row)
  const priceChanged = parsed === null ? draft.priceInput.trim() !== formatPriceInput(current) : parsed !== current
  const oldChanged = draft.oldPriceMode !== 'unchanged'
  return priceChanged || oldChanged
}

function isDraftValid(draft: RowDraft): boolean {
  if (parsePriceInput(draft.priceInput) === null) return false
  if (draft.oldPriceMode === 'set' && parsePriceInput(draft.oldPriceInput) === null) return false
  return true
}

export function PricesPage() {
  const [params, setParams] = useSearchParams()
  const q = params.get('q') ?? ''
  const categoryId = params.get('categoryId') ?? ''
  const brand = params.get('brand') ?? ''
  const stockFilter = params.get('stock') ?? 'all'
  const pageNum = Math.max(1, Number(params.get('page')) || 1)
  const pageSize = normalizePageSize(params.get('pageSize') ?? 40)

  const [searchInput, setSearchInput] = useState(q)
  const [selected, setSelected] = useState<Set<string>>(() => new Set())
  const [drafts, setDrafts] = useState<Record<string, RowDraft>>({})

  // Bulk formula controls
  const [bulkMode, setBulkMode] = useState<BulkPriceMode>('percent')
  const [bulkValue, setBulkValue] = useState('')
  const [rounding, setRounding] = useState<PriceRoundingMode>('int')
  const [compareAction, setCompareAction] = useState<ComparePriceAction>('keep')

  const [saving, setSaving] = useState(false)
  const [saveError, setSaveError] = useState<string | null>(null)
  const submitting = useRef(false)

  const query = useMemo<ProductsQuery>(() => {
    const next: ProductsQuery = {
      page: pageNum,
      pageSize,
      archived: false,
    }
    if (q.trim()) next.q = q.trim()
    if (categoryId) next.categoryId = categoryId
    if (brand) next.brand = brand
    if (stockFilter === 'in' || stockFilter === 'out') next.stock = stockFilter
    return next
  }, [brand, categoryId, pageNum, pageSize, q, stockFilter])

  const productsQuery = useApiQuery(`catalog-prices:${JSON.stringify(query)}`, () => getProducts(query), {
    keepPrevious: true,
  })
  const categoriesQuery = useApiQuery('catalog-categories', () => getCategories())
  const brandsQuery = useApiQuery('catalog-brands', () => getBrands())

  const categoryOptions = useMemo(() => consoleCategoryOptions(categoriesQuery.data ?? []), [categoriesQuery.data])
  const brandOptions = useMemo(
    () =>
      (brandsQuery.data ?? [])
        .slice()
        .sort((a, b) => a.name.localeCompare(b.name, 'uk'))
        .map((item) => ({ value: item.name, label: item.name })),
    [brandsQuery.data],
  )

  const page = productsQuery.data
  const rows = useMemo(() => (productsQuery.status === 'error' || productsQuery.status === 'forbidden' ? [] : (page?.items ?? [])), [page, productsQuery.status])

  function updateParams(patch: Record<string, string | number | null>) {
    const next = new URLSearchParams(params)
    for (const [key, value] of Object.entries(patch)) {
      if (value === null || value === '' || (key === 'page' && value === 1) || (key === 'stock' && value === 'all')) {
        next.delete(key)
      } else {
        next.set(key, String(value))
      }
    }
    setSelected(new Set())
    setParams(next)
  }

  function resetFilters() {
    setSearchInput('')
    setSelected(new Set())
    setParams(new URLSearchParams())
  }

  const hasFilters = Boolean(q || categoryId || brand || stockFilter !== 'all')

  const dirtyRows = useMemo(
    () => rows.filter((row) => isRowModified(row, drafts[row.id])),
    [drafts, rows],
  )
  const invalidDirtyRows = useMemo(
    () => dirtyRows.filter((row) => !isDraftValid(drafts[row.id]!)),
    [dirtyRows, drafts],
  )

  const visibleSelectedCount = useMemo(
    () => rows.reduce((acc, row) => acc + (selected.has(row.id) ? 1 : 0), 0),
    [rows, selected],
  )
  const allOnPageSelected = rows.length > 0 && visibleSelectedCount === rows.length

  function toggleAllOnPage() {
    if (allOnPageSelected) {
      setSelected(new Set())
    } else {
      setSelected(new Set(rows.map((row) => row.id)))
    }
  }

  function toggleRow(id: string) {
    setSelected((prev) => {
      const next = new Set(prev)
      if (next.has(id)) next.delete(id)
      else next.add(id)
      return next
    })
  }

  function ensureDraft(row: ProductRow, current: Record<string, RowDraft>): RowDraft {
    return (
      current[row.id] ?? {
        priceInput: formatPriceInput(rowCurrentPrice(row)),
        oldPriceMode: 'unchanged',
        oldPriceInput: '',
      }
    )
  }

  function setRowPrice(row: ProductRow, value: string) {
    setSaveError(null)
    setDrafts((prev) => {
      const base = ensureDraft(row, prev)
      const nextDraft: RowDraft = { ...base, priceInput: value }
      if (!isRowModified(row, nextDraft)) {
        const rest = { ...prev }
        delete rest[row.id]
        return rest
      }
      return { ...prev, [row.id]: nextDraft }
    })
  }

  function setRowOldPrice(row: ProductRow, value: string) {
    setSaveError(null)
    setDrafts((prev) => {
      const base = ensureDraft(row, prev)
      const trimmed = value.trim()
      const nextDraft: RowDraft = trimmed
        ? { ...base, oldPriceMode: 'set', oldPriceInput: value }
        : { ...base, oldPriceMode: 'unchanged', oldPriceInput: '' }
      if (!isRowModified(row, nextDraft)) {
        const rest = { ...prev }
        delete rest[row.id]
        return rest
      }
      return { ...prev, [row.id]: nextDraft }
    })
  }

  function toggleClearOldPrice(row: ProductRow) {
    setSaveError(null)
    setDrafts((prev) => {
      const base = ensureDraft(row, prev)
      const nextDraft: RowDraft =
        base.oldPriceMode === 'clear'
          ? { ...base, oldPriceMode: 'unchanged', oldPriceInput: '' }
          : { ...base, oldPriceMode: 'clear', oldPriceInput: '' }
      if (!isRowModified(row, nextDraft)) {
        const rest = { ...prev }
        delete rest[row.id]
        return rest
      }
      return { ...prev, [row.id]: nextDraft }
    })
  }

  function resetRow(id: string) {
    setDrafts((prev) => {
      const rest = { ...prev }
      delete rest[id]
      return rest
    })
  }

  function discardAll() {
    setDrafts({})
    setSaveError(null)
  }

  const parsedBulkValue = parseSignedDecimal(bulkValue)
  const canApplyFormula =
    rows.length > 0 &&
    ((parsedBulkValue !== null && (bulkMode !== 'fixed' || parsedBulkValue >= 0)) || compareAction !== 'keep')

  function applyFormula() {
    if (!canApplyFormula) return
    setSaveError(null)
    const targets = visibleSelectedCount > 0 ? rows.filter((row) => selected.has(row.id)) : rows
    let touched = 0
    setDrafts((prev) => {
      const next = { ...prev }
      for (const row of targets) {
        const current = rowCurrentPrice(row)
        const base = ensureDraft(row, next)
        const nextPrice =
          parsedBulkValue !== null ? computeAdjustedPrice(current, bulkMode, parsedBulkValue, rounding) : parsePriceInput(base.priceInput) ?? current

        let oldPriceMode = base.oldPriceMode
        let oldPriceInput = base.oldPriceInput
        if (compareAction === 'set_current_as_old') {
          if (current > nextPrice) {
            oldPriceMode = 'set'
            oldPriceInput = formatPriceInput(current)
          }
        } else if (compareAction === 'clear_old') {
          oldPriceMode = 'clear'
          oldPriceInput = ''
        }

        const candidate: RowDraft = {
          priceInput: formatPriceInput(nextPrice),
          oldPriceMode,
          oldPriceInput,
        }
        if (isRowModified(row, candidate)) {
          next[row.id] = candidate
          touched++
        } else {
          delete next[row.id]
        }
      }
      return next
    })
    notifyInfo(`Формулу застосовано до ${countFormat.format(touched)} товарів у чернетці. Перевірте й натисніть «Зберегти».`)
  }

  async function saveAll() {
    if (submitting.current || dirtyRows.length === 0 || invalidDirtyRows.length > 0) return
    submitting.current = true
    setSaving(true)
    setSaveError(null)

    try {
      // Fetch fresh price metadata (priceUpdatedAt, oldPrice, sku) for each modified product in parallel batches of 8.
      const freshById = new Map<string, components['schemas']['ConsoleProductDto']>()
      const staleConflicts: string[] = []

      for (let i = 0; i < dirtyRows.length; i += 8) {
        const batch = dirtyRows.slice(i, i + 8)
        const results = await Promise.all(batch.map((row) => getProduct(row.id, 'no-store')))
        for (let j = 0; j < batch.length; j++) {
          const row = batch[j]!
          const detail = results[j]?.data
          if (!detail || detail.isArchived) {
            staleConflicts.push(`${row.sku}: товар не знайдено або в архіві`)
            continue
          }
          const serverPrice = Math.round(Number(String(detail.navkolo.price.value).replace(',', '.')) * 100) / 100
          const expectedUiPrice = rowCurrentPrice(row)
          if (serverPrice !== expectedUiPrice) {
            staleConflicts.push(`${row.sku}: ціна вже змінилась (${formatMoney(detail.navkolo.price)})`)
            continue
          }
          freshById.set(row.id, detail)
        }
      }

      if (staleConflicts.length > 0) {
        setSaveError(
          `Частина товарів змінилася на сервері: ${staleConflicts.slice(0, 5).join('; ')}${staleConflicts.length > 5 ? ` та ще ${staleConflicts.length - 5}` : ''}. Оновіть таблицю й повторіть.`,
        )
        return
      }

      const changes: AdjustChange[] = []
      for (const row of dirtyRows) {
        const draft = drafts[row.id]!
        const detail = freshById.get(row.id)
        if (!detail) continue
        const newPrice = parsePriceInput(draft.priceInput)
        if (newPrice === null) continue
        const expectedPrice = Math.round(Number(String(detail.navkolo.price.value).replace(',', '.')) * 100) / 100
        const expectedOldPrice = detail.navkolo.oldPrice
          ? Math.round(Number(String(detail.navkolo.oldPrice.value).replace(',', '.')) * 100) / 100
          : null

        let replaceOldPrice = false
        let oldPrice: number | null = null
        if (draft.oldPriceMode === 'set') {
          replaceOldPrice = true
          oldPrice = parsePriceInput(draft.oldPriceInput)
        } else if (draft.oldPriceMode === 'clear') {
          replaceOldPrice = true
          oldPrice = null
        } else if (expectedOldPrice !== null && (expectedOldPrice > expectedPrice) !== (expectedOldPrice > newPrice)) {
          // Avoid compare_at_conflict if new retail price crosses existing compare-at price.
          replaceOldPrice = true
          oldPrice = expectedOldPrice > newPrice ? expectedOldPrice : null
        }

        if (newPrice === expectedPrice && (!replaceOldPrice || oldPrice === expectedOldPrice)) {
          continue
        }

        changes.push({
          productId: detail.id,
          expectedSku: detail.navkolo.sku,
          expectedPrice,
          expectedOldPrice,
          expectedPriceUpdatedAt: detail.navkolo.priceUpdatedAt,
          price: newPrice,
          replaceOldPrice,
          oldPrice,
        })
      }

      if (changes.length === 0) {
        discardAll()
        notifyInfo('Змін цін немає.')
        return
      }

      let updatedTotal = 0
      for (let i = 0; i < changes.length; i += 200) {
        const chunk = changes.slice(i, i + 200)
        const result = await withCsrf((headers) => adjustProductPrices(headers, chunk))
        if (!result.response.ok || !result.data) {
          if (result.response.status === 409) {
            setSaveError('Конфлікт оновлення: ціну або акцію змінили паралельно. Оновіть таблицю й перевірте зміни.')
          } else {
            setSaveError(fieldErrors(result.error).changes ?? problemMessage(result.error, 'Не вдалося зберегти ціни.'))
          }
          return
        }
        updatedTotal += result.data.updated
      }

      setDrafts((prev) => {
        const next = { ...prev }
        for (const row of dirtyRows) delete next[row.id]
        return next
      })
      setSelected(new Set())
      productsQuery.reload()
      notifySuccess(`Оновлено ціни: ${countFormat.format(updatedTotal)} товарів`)
    } catch {
      setSaveError(NETWORK_ERROR)
      notifyError(NETWORK_ERROR)
    } finally {
      submitting.current = false
      setSaving(false)
    }
  }

  return (
    <ListPage className="catalog-products-page">
      <PageHeader
        title="Коригування цін"
        actions={
          <>
            {dirtyRows.length > 0 ? (
              <Button variant="default" leftSection={<IconRotate2 size={16} />} disabled={saving} onClick={discardAll}>
                Скасувати ({dirtyRows.length})
              </Button>
            ) : null}
            <Button
              leftSection={<IconCheck size={16} />}
              loading={saving}
              disabled={dirtyRows.length === 0 || invalidDirtyRows.length > 0}
              onClick={saveAll}
            >
              Зберегти зміни{dirtyRows.length > 0 ? ` (${dirtyRows.length})` : ''}
            </Button>
          </>
        }
      />

      <FilterBar
        actions={
          <>
            {page ? <span className="app-filter-summary">Товарів: {countFormat.format(page.totalItems)}</span> : null}
            <Paginator
              page={pageNum}
              pageSize={pageSize}
              totalPages={page?.totalPages}
              isLoading={productsQuery.isFetching}
              onPageChange={(next) => updateParams({ page: next })}
              onPageSizeChange={(size) => updateParams({ pageSize: size, page: 1 })}
              onRefresh={productsQuery.reload}
            />
          </>
        }
      >
        <TextInput
          aria-label="Пошук товару"
          placeholder="Пошук за назвою або артикулом"
          leftSection={<IconSearch size={15} />}
          value={searchInput}
          w={250}
          onChange={(e) => setSearchInput(e.currentTarget.value)}
          onKeyDown={(e) => {
            if (e.key === 'Enter') updateParams({ q: searchInput.trim(), page: 1 })
          }}
          rightSection={
            searchInput ? (
              <ActionIcon
                size="sm"
                variant="subtle"
                color="gray"
                aria-label="Очистити пошук"
                onClick={() => {
                  setSearchInput('')
                  updateParams({ q: null, page: 1 })
                }}
              >
                <IconX size={14} />
              </ActionIcon>
            ) : null
          }
        />
        <Select
          aria-label="Категорія"
          placeholder="Усі категорії"
          data={categoryOptions}
          value={categoryId || null}
          searchable
          clearable
          w={220}
          onChange={(val) => updateParams({ categoryId: val, page: 1 })}
        />
        <Select
          aria-label="Бренд"
          placeholder="Усі бренди"
          data={brandOptions}
          value={brand || null}
          searchable
          clearable
          w={170}
          onChange={(val) => updateParams({ brand: val, page: 1 })}
        />
        <Select
          aria-label="Наявність"
          data={STOCK_OPTIONS}
          value={stockFilter}
          w={185}
          onChange={(val) => updateParams({ stock: val ?? 'all', page: 1 })}
        />
        {hasFilters ? (
          <Button variant="subtle" color="gray" leftSection={<IconFilterOff size={15} />} onClick={resetFilters}>
            Скинути
          </Button>
        ) : null}
      </FilterBar>

      <div className="prices-formula-bar" role="region" aria-label="Масове коригування цін">
        <span className="prices-formula-target">
          {visibleSelectedCount > 0 ? `Вибрано: ${visibleSelectedCount}` : `Уся сторінка: ${rows.length}`}
        </span>
        <Select
          label="Дія"
          size="xs"
          w={185}
          data={BULK_MODE_OPTIONS}
          value={bulkMode}
          onChange={(v) => setBulkMode((v as BulkPriceMode) ?? 'percent')}
        />
        <TextInput
          label={bulkMode === 'percent' ? 'Відсоток (напр. 10 або -15)' : bulkMode === 'delta' ? 'Сума, грн (напр. 25 або -10)' : 'Нова ціна, грн'}
          size="xs"
          w={195}
          inputMode="decimal"
          placeholder={bulkMode === 'percent' ? '+10' : '100'}
          value={bulkValue}
          onChange={(e) => setBulkValue(e.currentTarget.value)}
        />
        <Select
          label="Округлення"
          size="xs"
          w={165}
          data={ROUNDING_OPTIONS}
          value={rounding}
          onChange={(v) => setRounding((v as PriceRoundingMode) ?? 'none')}
        />
        <Select
          label="Перекреслена ціна"
          size="xs"
          w={215}
          data={COMPARE_OPTIONS}
          value={compareAction}
          onChange={(v) => setCompareAction((v as ComparePriceAction) ?? 'keep')}
        />
        <Button
          size="xs"
          h={30}
          variant="light"
          leftSection={<IconPercentage size={14} />}
          disabled={!canApplyFormula || saving}
          onClick={applyFormula}
        >
          Застосувати в таблицю
        </Button>
      </div>

      {saveError ? (
        <Alert color="red" role="alert" withCloseButton onClose={() => setSaveError(null)}>
          {saveError}
        </Alert>
      ) : null}

      <ListPageBody>
        <div className="prices-table-wrap">
          <table className="prices-table" aria-label="Таблиця коригування цін">
            <thead>
              <tr>
                <th style={{ width: 40 }}>
                  <Checkbox
                    aria-label="Вибрати всі на сторінці"
                    checked={allOnPageSelected}
                    indeterminate={visibleSelectedCount > 0 && !allOnPageSelected}
                    onChange={toggleAllOnPage}
                  />
                </th>
                <th>Товар</th>
                <th className="num">Залишок</th>
                <th className="num">Поточна ціна</th>
                <th className="num">Нова ціна, грн</th>
                <th className="num">Стара (перекреслена), грн</th>
                <th className="num">Зміна</th>
              </tr>
            </thead>
            <tbody>
              {productsQuery.isLoading ? (
                Array.from({ length: 8 }).map((_, idx) => (
                  <tr key={idx}>
                    <td colSpan={7}>
                      <Skeleton height={28} />
                    </td>
                  </tr>
                ))
              ) : rows.length === 0 ? (
                <tr>
                  <td colSpan={7}>
                    <Text size="sm" c="dimmed" ta="center" py="lg">
                      {productsQuery.status === 'error' ? 'Не вдалося завантажити товари.' : 'Товарів за цими фільтрами немає.'}
                    </Text>
                  </td>
                </tr>
              ) : (
                rows.map((row) => {
                  const current = rowCurrentPrice(row)
                  const draft = drafts[row.id]
                  const modified = isRowModified(row, draft)
                  const priceInput = draft ? draft.priceInput : formatPriceInput(current)
                  const parsedNew = parsePriceInput(priceInput)
                  const invalidPrice = modified && parsedNew === null
                  const invalidOld = draft?.oldPriceMode === 'set' && parsePriceInput(draft.oldPriceInput) === null
                  const rowInvalid = invalidPrice || invalidOld

                  const delta = parsedNew !== null ? Math.round((parsedNew - current) * 100) / 100 : null
                  const pct = parsedNew !== null ? diffPercent(current, parsedNew) : null
                  const deltaClass = delta === null || delta === 0 ? 'neutral' : delta > 0 ? 'up' : 'down'

                  return (
                    <tr key={row.id} className={rowInvalid ? 'is-invalid' : modified ? 'is-dirty' : undefined}>
                      <td>
                        <Checkbox
                          aria-label={`Вибрати ${productName(row)}`}
                          checked={selected.has(row.id)}
                          onChange={() => toggleRow(row.id)}
                        />
                      </td>
                      <td>
                        <div className="prices-product-cell">
                          <Link to={productHref(row.id)} className="prices-product-link">
                            {productName(row)}
                          </Link>
                          <span className="prices-product-meta">
                            Арт. {row.sku} · {row.categoryName}
                          </span>
                        </div>
                      </td>
                      <td className="num">{qtyFormat.format(row.availableQuantity ?? row.stock)}</td>
                      <td className="num">{formatMoney(row.price)}</td>
                      <td className="num">
                        <Group justify="flex-end" gap={4} wrap="nowrap">
                          <TextInput
                            className="prices-input"
                            size="xs"
                            inputMode="decimal"
                            aria-label={`Нова ціна для ${row.sku}`}
                            value={priceInput}
                            error={invalidPrice}
                            disabled={saving}
                            onChange={(e) => setRowPrice(row, e.currentTarget.value)}
                          />
                        </Group>
                      </td>
                      <td className="num">
                        <Group justify="flex-end" gap={4} wrap="nowrap">
                          {draft?.oldPriceMode === 'clear' ? (
                            <span className="prices-old-clear-tag">Прибрати стару ціну</span>
                          ) : (
                            <TextInput
                              className="prices-input"
                              size="xs"
                              inputMode="decimal"
                              placeholder="Не змінювати"
                              aria-label={`Стара ціна для ${row.sku}`}
                              value={draft?.oldPriceMode === 'set' ? draft.oldPriceInput : ''}
                              error={invalidOld}
                              disabled={saving}
                              onChange={(e) => setRowOldPrice(row, e.currentTarget.value)}
                            />
                          )}
                          <Tooltip label={draft?.oldPriceMode === 'clear' ? 'Залишити стару ціну як є' : 'Прибрати перекреслену ціну'}>
                            <ActionIcon
                              size="sm"
                              variant={draft?.oldPriceMode === 'clear' ? 'filled' : 'subtle'}
                              color={draft?.oldPriceMode === 'clear' ? 'orange' : 'gray'}
                              aria-label="Прибрати перекреслену ціну"
                              disabled={saving}
                              onClick={() => toggleClearOldPrice(row)}
                            >
                              <IconX size={13} />
                            </ActionIcon>
                          </Tooltip>
                        </Group>
                      </td>
                      <td className="num">
                        <Group justify="flex-end" gap={4} wrap="nowrap">
                          {modified && delta !== null ? (
                            <span className={`prices-delta ${deltaClass}`}>
                              {delta !== 0 ? `${signedMoneyFormat.format(delta)} ₴` : 'Без зміни ціни'}
                              {pct !== null && delta !== 0 ? ` (${signedPctFormat.format(pct)}%)` : ''}
                            </span>
                          ) : (
                            <span className="prices-delta neutral">—</span>
                          )}
                          {modified ? (
                            <Tooltip label="Повернути поточну ціну">
                              <ActionIcon
                                size="sm"
                                variant="subtle"
                                color="gray"
                                aria-label="Скинути рядок"
                                disabled={saving}
                                onClick={() => resetRow(row.id)}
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
              )}
            </tbody>
          </table>
        </div>
      </ListPageBody>
    </ListPage>
  )
}
