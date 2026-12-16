import { ProductCodeValue } from '@/shared/ui/ProductCode'
import { DocTable } from './DocumentTable'
import { FilterBar } from '@/shared/ui/FilterBar'
import { Paginator } from '@/shared/ui/paginator/Paginator'
import { ActionIcon, Alert, Button, CloseButton, Group, Menu, SegmentedControl, Select, Stack, Switch, Table, Text, TextInput, Tooltip } from '@mantine/core'
import { IconArrowsSort, IconBuilding, IconBuildingWarehouse, IconChevronDown, IconDots, IconFilterOff, IconHistory, IconLink, IconLinkOff, IconPackage, IconPlus, IconSearch, IconListCheck, IconSettings, IconTruckDelivery } from '@tabler/icons-react'
import type { components } from '@polivalko/shared/api/schema'
import { ukCompare } from '@polivalko/shared/lib/searchEngine'
import { Fragment, lazy, Suspense, useCallback, useEffect, useMemo, useState } from 'react'
import { Link, useSearchParams } from 'react-router-dom'
import { usePermissions } from '@/features/auth'
import { PermissionKeys } from '@/shared/auth/permissionKeys'
import { smartOptionsFilter } from '@/shared/lib/smartSelect'
import { useDebouncedSearch } from '@/shared/lib/useDebouncedSearch'
import { PageHeader } from '@/shared/ui/PageHeader'
import { PartnerDetailLink } from '@/shared/ui/DocumentLink'
import { PageState } from '@/shared/ui/PageState'
import { Grid } from './RegisterTable'
import './warehouse.css'
import {
  activeSource,
  BulkShopSourceModal,
  count,
  DefaultWarehouseModal,
  DisconnectShopSourceModal,
  InitializeFromCatalogModal,
  MovementHistory,
  ShopSourceForm,
  SupplierAvailabilityModal,
  type DefaultWarehouseSetting,
  type WarehouseRow,
} from './WarehouseShop'
import { useRegister, type Doc, type Page, type Ref } from './api'

const StockOperationRegister = lazy(() =>
  import('./StockOperations').then((m) => ({ default: m.StockOperationRegister })),
)
const InventoryReview = lazy(() => import('./InventoryReview').then((m) => ({ default: m.InventoryReview })))
const StockOpeningForm = lazy(() => import('./StockOpeningForm').then((m) => ({ default: m.StockOpeningForm })))
const ReferencesModal = lazy(() => import('./ReferencesModal').then((m) => ({ default: m.ReferencesModal })))

type S = components['schemas']
const queues = [
  { id: 'receivable', title: 'До отримання', empty: 'Немає відкритих сум до отримання за продажами чи поверненнями постачальникам' },
  { id: 'payable', title: 'До сплати', empty: 'Немає відкритих оплат постачальникам або повернень покупцям' },
  { id: 'settled', title: 'Закриті', empty: 'Повністю оплачених накладних ще немає' },
] as const

const workplaceSortOptions = [
  { value: 'day_desc', label: 'Дата: новіші спочатку' },
  { value: 'day_asc', label: 'Дата: старіші спочатку' },
  { value: 'number_asc', label: 'Номер (А → Я)' },
  { value: 'number_desc', label: 'Номер (Я → А)' },
  { value: 'partner_asc', label: 'Контрагент (А → Я)' },
  { value: 'partner_desc', label: 'Контрагент (Я → А)' },
  { value: 'total_desc', label: 'Сума: більші спочатку' },
  { value: 'total_asc', label: 'Сума: менші спочатку' },
]
const validWorkplaceSorts = new Set(workplaceSortOptions.map((o) => o.value))

export function Workplace() {
  const [params, setParams] = useSearchParams()
  const queue = queues.find((q) => q.id === params.get('queue')) ?? queues[0]
  const page = Math.max(1, Number(params.get('page')) || 1)
  const counts = useRegister<S['WorkCounts']>('work')
  const search = params.get('q') ?? ''
  const rawSort = params.get('sort') ?? ''
  const sortValue = validWorkplaceSorts.has(rawSort) ? rawSort : 'day_desc'
  const filter = new URLSearchParams({ queue: queue.id, page: String(page) })
  if (search) filter.set('q', search)
  if (sortValue !== 'day_desc') filter.set('sort', sortValue)
  const docs = useRegister<Page<Doc>>('documents?' + filter)
  const updateList = useCallback(
    (nextQueue: (typeof queues)[number]['id'], nextSearch = search, nextPage = 1, nextSort = sortValue) => {
      const next = new URLSearchParams({ queue: nextQueue })
      if (nextSearch.trim()) next.set('q', nextSearch.trim())
      if (nextSort && nextSort !== 'day_desc') next.set('sort', nextSort)
      if (nextPage > 1) next.set('page', String(nextPage))
      setParams(next, { replace: true })
    },
    [search, setParams, sortValue],
  )
  const commitSearch = useCallback(
    (nextQuery: string) => {
      setParams(
        (prev) => {
          const next = new URLSearchParams(prev)
          next.set('queue', queue.id)
          next.delete('page')
          if (nextQuery.trim()) next.set('q', nextQuery.trim())
          else next.delete('q')
          return next
        },
        { replace: true },
      )
    },
    [queue.id, setParams],
  )
  const searchInput = useDebouncedSearch(search, commitSearch, 300)
  const hasFilters = Boolean(searchInput.text.trim() || search || sortValue !== 'day_desc')
  const queueOptions = useMemo(
    () =>
      queues.map((q) => {
        const count = counts.data ? counts.data[q.id] : null
        return { value: q.id, label: count !== null ? `${q.title} (${count})` : q.title }
      }),
    [counts.data],
  )
  const pager = (
    <Paginator
      page={page}
      pageSize={50}
      totalPages={docs.data && Math.ceil(docs.data.total / 50)}
      isLoading={docs.isFetching}
      onPageChange={(p) => updateList(queue.id, search, p, sortValue)}
      onRefresh={() => { docs.reload(); counts.reload() }}
    />
  )
  return (
    <Stack gap="sm" className="ledger-workspace doc-register work-page">
      <PageHeader title="Черга оплат" />
      <section className="ledger-card work-documents" aria-label={queue.title}>
        <FilterBar
          label="Пошук у черзі"
          search={
            <>
              <Select
                className="app-status-select"
                aria-label="Черга документів"
                allowDeselect={false}
                data={queueOptions}
                value={queue.id}
                onChange={(value) => {
                  const nextId = (value ?? queues[0].id) as (typeof queues)[number]['id']
                  searchInput.flush()
                  updateList(nextId, searchInput.text, 1, sortValue)
                }}
                renderOption={({ option }) => {
                  const base = queues.find((q) => q.id === option.value)
                  const count = counts.data && base ? counts.data[base.id] : null
                  return (
                    <div className="app-status-option">
                      <span>{base?.title ?? option.label}</span>
                      {count !== null ? <span className="app-status-option-count">{count}</span> : null}
                    </div>
                  )
                }}
              />
              <TextInput
                className="app-filter-wide"
                aria-label="Пошук документів"
                placeholder="Номер, контрагент, організація"
                leftSection={<IconSearch size={16} />}
                rightSection={
                  searchInput.text ? (
                    <CloseButton size="sm" aria-label="Очистити пошук" onClick={searchInput.clear} />
                  ) : undefined
                }
                maxLength={160}
                value={searchInput.text}
                onChange={(event) => searchInput.changeText(event.currentTarget.value)}
                onKeyDown={(e) => {
                  if (e.key === 'Enter') searchInput.flush()
                }}
              />
              <Select
                aria-label="Сортування"
                w={215}
                leftSection={<IconArrowsSort size={15} />}
                allowDeselect={false}
                data={workplaceSortOptions}
                value={sortValue}
                onChange={(v) => {
                  searchInput.flush()
                  updateList(queue.id, searchInput.text, 1, v || 'day_desc')
                }}
              />
            </>
          }
          actions={
            <>
              {hasFilters && (
                <Button
                  variant="subtle"
                  size="xs"
                  leftSection={<IconFilterOff size={15} />}
                  onClick={() => {
                    searchInput.clear()
                    updateList(queue.id, '', 1, 'day_desc')
                  }}
                >
                  Скинути
                </Button>
              )}
              {docs.data && (
                <span className="app-filter-summary">
                  Записів · {docs.data.total.toLocaleString('uk-UA')}
                </span>
              )}
              {pager}
            </>
          }
        />
        {counts.status === 'error' && (
          <Button variant="subtle" onClick={counts.reload}>
            Оновити лічильники
          </Button>
        )}
        {docs.data && docs.status === 'error' && (
          <Alert color="orange" role="alert" title="Не вдалося оновити список документів">
            Показано дані попереднього завантаження.{' '}
            <Button variant="default" size="xs" onClick={docs.reload}>Повторити</Button>
          </Alert>
        )}
        {docs.data ? (
          docs.data.total ? (
            <>
              <DocTable rows={docs.data.items} separateNumber
                balanceLabel={queue.id === 'receivable' ? 'До отримання' : queue.id === 'payable' ? 'До сплати' : 'Залишок до оплати'} />
              <div className="app-table-bottom-pager">{pager}</div>
            </>
          ) : (
            <PageState
              kind="empty"
              title={search ? 'Документів за цим запитом немає' : queue.empty}
              action={search ? <Button variant="default" onClick={searchInput.clear}>Очистити пошук</Button> : undefined}
            />
          )
        ) : (
          <PageState kind={docs.status === 'ready' ? 'empty' : docs.status} onRetry={docs.reload} />
        )}
      </section>
    </Stack>
  )
}

// Console recounts & stock reconciliation against imported catalog reports.
export function InventoryPage() {
  const [params, setParams] = useSearchParams()
  const isReview = params.get('view') === 'inventory'
  const viewSwitch = (
    <SegmentedControl
      className="page-mode-switch"
      size="xs"
      radius="xl"
      aria-label="Режим інвентаризації"
      value={isReview ? 'inventory' : 'recount'}
      data={[
        { value: 'recount', label: 'Перерахунки' },
        { value: 'inventory', label: 'Звірка' },
      ]}
      onChange={(value) => {
        setParams(value === 'inventory' ? { view: 'inventory' } : {}, { replace: true })
      }}
    />
  )
  return (
    <Suspense fallback={<PageState kind="loading" />}>
      {isReview ? (
        <InventoryReview headerPrefix={viewSwitch} />
      ) : (
        <StockOperationRegister kind="recount" headerPrefix={viewSwitch} />
      )}
    </Suspense>
  )
}

type WarehouseSupplierOption = { id: string | null; title: string; productCount: number }

const warehouseBaseSortOptions = [
  { value: 'product_asc', label: 'Назва (А → Я)' },
  { value: 'product_desc', label: 'Назва (Я → А)' },
  { value: 'qty_desc', label: 'Залишок: більше → менше' },
  { value: 'qty_asc', label: 'Залишок: менше → більше' },
  { value: 'sku_asc', label: 'Артикул (А → Я)' },
  { value: 'sku_desc', label: 'Артикул (Я → А)' },
  { value: 'supplier_asc', label: 'Постачальник (А → Я)' },
  { value: 'supplier_desc', label: 'Постачальник (Я → А)' },
]
const validWarehouseSorts = new Set([...warehouseBaseSortOptions.map((o) => o.value), 'relevance'])

function normalizeWarehouseSort(raw: string | null, hasQuery: boolean): string {
  if (raw === 'name_asc') return 'product_asc'
  if (raw === 'name_desc') return 'product_desc'
  if (raw && validWarehouseSorts.has(raw)) {
    if (raw === 'relevance' && !hasQuery) return 'product_asc'
    return raw
  }
  return hasQuery ? 'relevance' : 'product_asc'
}

export function WarehouseBalances() {
  const [params, setParams] = useSearchParams()
  const [opening, setOpening] = useState(false)
  const [referencesOpen, setReferencesOpen] = useState(false)
  const [bulkConnectOpen, setBulkConnectOpen] = useState(false)
  const [defaultWarehouseOpen, setDefaultWarehouseOpen] = useState(false)
  const [supplierAvailabilityOpen, setSupplierAvailabilityOpen] = useState(false)
  const [initCatalogOpen, setInitCatalogOpen] = useState(false)
  const [source, setSource] = useState<WarehouseRow | null>(null)
  const [disconnectRow, setDisconnectRow] = useState<WarehouseRow | null>(null)
  const [history, setHistory] = useState<WarehouseRow | null>(null)
  const { can } = usePermissions()
  const canEdit = can(PermissionKeys.Accounting.Edit)
  const canOpening = can(PermissionKeys.Accounting.Opening)
  const canImport = can(PermissionKeys.Catalog.RunImport)
  const canInitFromCatalog = canOpening && canImport
  const refs = useRegister<{ stores: Ref[] }>('references')
  const storeParam = params.get('store')
  const suppliers = useRegister<WarehouseSupplierOption[]>(
    'warehouse/suppliers' + (storeParam ? '?' + new URLSearchParams({ store: storeParam }) : ''),
  )
  const defaultWarehouse = useRegister<DefaultWarehouseSetting | null>('warehouse/default-shop-source')
  const qParam = params.get('q') ?? ''
  const hasQuery = Boolean(qParam.trim())
  const groupBySupplier = params.get('groupBy') === 'supplier'
  const sortValue = normalizeWarehouseSort(params.get('sort'), hasQuery)
  const supplierParam = params.get('supplier')
  const stockParam = params.get('stock')

  const apiParams = useMemo(() => {
    const next = new URLSearchParams(params)
    const rawSort = params.get('sort')
    if (rawSort) {
      const normalized = normalizeWarehouseSort(rawSort, hasQuery)
      if (normalized === 'product_asc' && !hasQuery) next.delete('sort')
      else next.set('sort', normalized)
    }
    return next
  }, [hasQuery, params])

  const result = useRegister<Page<WarehouseRow>>('warehouse?' + apiParams)
  const page = Math.max(1, Number(params.get('page')) || 1)

  const commitSearch = useCallback(
    (nextQuery: string) => {
      const trimmed = nextQuery.trim()
      setParams(
        (prev) => {
          const next = new URLSearchParams(prev)
          next.delete('page')
          if (trimmed) next.set('q', trimmed)
          else {
            next.delete('q')
            if (next.get('sort') === 'relevance') next.delete('sort')
          }
          return next
        },
        { replace: true },
      )
    },
    [setParams],
  )
  const searchInput = useDebouncedSearch(qParam, commitSearch, 300)

  // Clear stale supplier filter if switching store leaves a supplier not present in that store
  useEffect(() => {
    if (!supplierParam || suppliers.status !== 'ready' || !suppliers.data) return
    const exists = suppliers.data.some((s) => (s.id ?? 'none') === supplierParam)
    if (!exists) {
      setParams(
        (prev) => {
          if (prev.get('supplier') !== supplierParam) return prev
          const next = new URLSearchParams(prev)
          next.delete('supplier')
          next.delete('page')
          return next
        },
        { replace: true },
      )
    }
  }, [setParams, supplierParam, suppliers.data, suppliers.status])

  const warehouseSortOptions = useMemo(
    () =>
      hasQuery || sortValue === 'relevance'
        ? [{ value: 'relevance', label: 'За релевантністю' }, ...warehouseBaseSortOptions]
        : warehouseBaseSortOptions,
    [hasQuery, sortValue],
  )

  const hasFilteringParams = Boolean(qParam || storeParam || supplierParam || stockParam)
  const hasAnyFilter = Boolean(searchInput.text.trim() || hasFilteringParams || params.get('sort') || groupBySupplier)
  const isEmpty = result.data?.total === 0 && !hasFilteringParams
  const showStoreFilter = (refs.data?.stores.length ?? 0) > 1 || Boolean(storeParam)
  const storeOptions = useMemo(
    () =>
      [...(refs.data?.stores ?? [])]
        .sort((a, b) => ukCompare(a.title, b.title))
        .map((s) => ({ value: s.id, label: s.title })),
    [refs.data?.stores],
  )
  const hasSetupMenuItems = canInitFromCatalog || canImport || canEdit
  const supplierOptions = useMemo(() => {
    const list = suppliers.data ?? []
    const seen = new Set<string>()
    const opts: { value: string; label: string }[] = []
    for (const s of list) {
      const value = s.id ?? 'none'
      if (seen.has(value)) continue
      seen.add(value)
      opts.push({ value, label: `${s.title} (${s.productCount.toLocaleString('uk-UA')})` })
    }
    return opts
  }, [suppliers.data])
  const groupedItems = useMemo(() => {
    const items = result.data?.items ?? []
    if (!groupBySupplier) return null
    const groups: { key: string; supplierId: string | null; title: string; items: WarehouseRow[]; totalQty: number }[] = []
    for (const r of items) {
      const key = r.supplierId ?? (r.supplier ? `name:${r.supplier}` : '__none__')
      const title = r.supplier || 'Без постачальника'
      const last = groups.at(-1)
      if (last && last.key === key) {
        last.items.push(r)
        last.totalQty += r.quantity
      } else {
        groups.push({ key, supplierId: r.supplierId ?? null, title, items: [r], totalQty: r.quantity })
      }
    }
    return groups
  }, [result.data?.items, groupBySupplier])
  function filter(key: string, value: string | null) {
    if (key !== 'page') searchInput.flush()
    setParams(
      (prev) => {
        const next = new URLSearchParams(prev)
        if (key !== 'page') next.delete('page')
        if (value) next.set(key, value)
        else next.delete(key)
        if (key === 'store' && prev.get('store') !== value) {
          next.delete('supplier')
        }
        return next
      },
      { replace: true },
    )
  }
  const canViewCatalog = can(PermissionKeys.Catalog.ViewProducts)
  function renderWarehouseRow(r: WarehouseRow, showSupplierCol: boolean) {
    const shopAvailable = r.shopQuantity == null || r.reserved == null ? null : r.shopQuantity - r.reserved
    return (
      <Table.Tr key={[r.orgId, r.storeId, r.productId].join(':')}>
        <Table.Td className="wh-code ledger-number" data-label="Код">
          {r.imageUrl ? (
            <img className="wh-thumb" src={r.imageUrl} alt="" loading="lazy" />
          ) : (
            <IconPackage className="doc-row-icon" size={32} aria-hidden="true" />
          )}
          <ProductCodeValue id={r.productId} />
        </Table.Td>
        <Table.Td className="ledger-number" data-label="Артикул">
          {r.sku || '—'}
        </Table.Td>
        <Table.Td className="wh-name">
          {canViewCatalog ? (
            <Link to={'/catalog/products/' + r.productId}>{r.product}</Link>
          ) : (
            <span>{r.product}</span>
          )}
        </Table.Td>
        {showSupplierCol && (
          <Table.Td data-label="Постачальник">{r.supplier || '—'}</Table.Td>
        )}
        <Table.Td data-label="Склад">{r.store}</Table.Td>
        <Table.Td data-label="Організація">{r.organization || '—'}</Table.Td>
        <Table.Td data-label="На початок" className="wh-quantity">{count(r.opening)}</Table.Td>
        <Table.Td data-label="Залишок" className="wh-quantity"><strong className="wh-stock-value" data-direction={Math.sign(r.quantity)}>{count(r.quantity)}</strong></Table.Td>
        <Table.Td className="wh-online" data-label="Інтернет-магазин">
          <span className="wh-source" data-connected={activeSource(r) || undefined}>
            {activeSource(r) ? 'Підключено цей склад' : r.sourceStore ? 'Інший склад · ' + r.sourceStore : 'Залишок із каталогу'}
          </span>
        </Table.Td>
        <Table.Td data-label="Доступно" className="wh-quantity">{count(shopAvailable)}</Table.Td>
        <Table.Td data-label="Резерв" className="wh-quantity">{count(r.reserved)}</Table.Td>
        <Table.Td className="wh-actions"><Group gap={6} wrap="nowrap">
          <Button size="compact-xs" variant="default" leftSection={<IconHistory size={14} />} onClick={() => setHistory(r)}>Рух товару</Button>
          {!activeSource(r) && r.shopQuantity != null && can(PermissionKeys.Catalog.RunImport) &&
            <Button size="compact-xs" variant="default" onClick={() => setSource(r)}>Підключити склад</Button>}
          {activeSource(r) && can(PermissionKeys.Catalog.RunImport) && (
            <Menu position="bottom-end" shadow="sm" withinPortal>
              <Menu.Target>
                <ActionIcon size="sm" variant="subtle" color="gray" aria-label={`Додаткові дії для ${r.product}`}>
                  <IconDots size={15} />
                </ActionIcon>
              </Menu.Target>
              <Menu.Dropdown>
                <Menu.Item
                  color="red"
                  leftSection={<IconLinkOff size={14} />}
                  onClick={() => setDisconnectRow(r)}
                >
                  Відв’язати від складу
                </Menu.Item>
              </Menu.Dropdown>
            </Menu>
          )}
        </Group></Table.Td>
      </Table.Tr>
    )
  }
  const activeExtraFilters = [showStoreFilter ? storeParam : null, supplierParam, stockParam].filter(Boolean).length
  const pager = (
    <Paginator
      page={page}
      pageSize={50}
      totalPages={result.data && Math.ceil(result.data.total / 50)}
      isLoading={result.isFetching}
      onPageChange={(p) => filter('page', p > 1 ? String(p) : null)}
      onRefresh={() => {
        result.reload()
        suppliers.reload()
      }}
    />
  )
  return (
    <Stack gap="sm" className="ledger-workspace warehouse-page wh-current doc-register">
      <PageHeader title="Залишки" actions={
        <Group gap="xs" wrap="wrap">
          <Menu position="bottom-end" shadow="md">
            <Menu.Target>
              <Button radius="xl" variant="default" leftSection={<IconDots size={16} />} rightSection={<IconChevronDown size={15} />}>
                Дії зі складом
              </Button>
            </Menu.Target>
            <Menu.Dropdown>
              {canOpening && (
                <Menu.Item leftSection={<IconPlus size={15} />} onClick={() => setOpening(true)}>
                  Ввести початковий залишок
                </Menu.Item>
              )}
              <Menu.Item component={Link} to="/warehouse/inventory?view=inventory" leftSection={<IconListCheck size={15} />}>
                Звірити залишки
              </Menu.Item>
              {hasSetupMenuItems && <Menu.Divider />}
              {hasSetupMenuItems && <Menu.Label>Налаштування складу</Menu.Label>}
              {canInitFromCatalog && (
                <Menu.Item leftSection={<IconBuildingWarehouse size={15} />} onClick={() => setInitCatalogOpen(true)}>
                  Перенести з каталогу
                </Menu.Item>
              )}
              {canImport && (
                <Menu.Item leftSection={<IconLink size={15} />} onClick={() => setBulkConnectOpen(true)}>
                  Прив’язати товари до вітрини
                </Menu.Item>
              )}
              {canImport && (
                <Menu.Item leftSection={<IconSettings size={15} />} onClick={() => setDefaultWarehouseOpen(true)}>
                  {defaultWarehouse.data ? `Основний склад вітрини · ${defaultWarehouse.data.store}` : 'Основний склад вітрини'}
                </Menu.Item>
              )}
              <Menu.Item leftSection={<IconTruckDelivery size={15} />} onClick={() => setSupplierAvailabilityOpen(true)}>
                Наявність постачальників на сайті
              </Menu.Item>
              {canEdit && (
                <Menu.Item leftSection={<IconBuilding size={15} />} onClick={() => setReferencesOpen(true)}>
                  Організації та склади
                </Menu.Item>
              )}
            </Menu.Dropdown>
          </Menu>
          {isEmpty && canInitFromCatalog && (
            <Button radius="xl" leftSection={<IconBuildingWarehouse size={16} />} onClick={() => setInitCatalogOpen(true)}>
              Перенести з каталогу
            </Button>
          )}
        </Group>
      } />
      {defaultWarehouse.status === 'ready' && !defaultWarehouse.data && canImport && (
        <Alert color="blue" variant="light">
          <Group justify="space-between" align="center" gap="xs" wrap="wrap">
            <Text size="sm">
              Основний склад вітрини не вибрано — нові товари каталогу не прив’язуватимуться до складу автоматично.
            </Text>
            <Button size="compact-xs" variant="default" onClick={() => setDefaultWarehouseOpen(true)}>
              Налаштувати
            </Button>
          </Group>
        </Alert>
      )}
      <section className="ledger-card warehouse-list" data-grouped={groupedItems ? '' : undefined} aria-label="Залишки за складами">
        <FilterBar
          label="Фільтри проведених залишків"
          activeCount={activeExtraFilters}
          search={
            <>
              <TextInput
                className="app-filter-wide"
                leftSection={<IconSearch size={16} />}
                rightSection={
                  searchInput.text ? (
                    <CloseButton size="sm" aria-label="Очистити пошук" onClick={searchInput.clear} />
                  ) : undefined
                }
                aria-label="Пошук товару"
                placeholder="Назва, артикул або постачальник"
                maxLength={160}
                value={searchInput.text}
                onChange={(e) => searchInput.changeText(e.currentTarget.value)}
                onKeyDown={(e) => {
                  if (e.key === 'Enter') searchInput.flush()
                }}
              />
              <Select
                className="stock-sort-select"
                aria-label="Сортування"
                w={165}
                leftSection={<IconArrowsSort size={15} />}
                allowDeselect={false}
                data={warehouseSortOptions}
                value={sortValue}
                onChange={(v) => {
                  const defaultSort = hasQuery ? 'relevance' : 'product_asc'
                  filter('sort', !v || v === defaultSort ? null : v)
                }}
              />
            </>
          }
          actions={
            <>
              <Tooltip label="Групувати залишки за постачальниками" openDelay={350}>
                <Switch
                  className="stock-group-switch"
                  size="xs"
                  aria-label="Групувати залишки за постачальниками"
                  label="За постачальниками"
                  checked={groupBySupplier}
                  onChange={(e) => filter('groupBy', e.currentTarget.checked ? 'supplier' : null)}
                />
              </Tooltip>
              {hasAnyFilter && (
                <Button
                  variant="subtle"
                  size="xs"
                  leftSection={<IconFilterOff size={15} />}
                  onClick={() => {
                    searchInput.clear()
                    setParams(new URLSearchParams(), { replace: true })
                  }}
                >
                  Скинути
                </Button>
              )}
              {defaultWarehouse.data && (
                <span
                  className="app-filter-summary stock-store-summary"
                  title={`Основний склад вітрини: ${defaultWarehouse.data.store}`}
                >
                  Вітрина · {defaultWarehouse.data.store}
                </span>
              )}
              {result.data && (
                <span className="app-filter-summary">Позицій · {count(result.data.total)}</span>
              )}
              {pager}
            </>
          }
        >
          <Select
            label="Постачальник"
            placeholder="Усі постачальники"
            clearable
            searchable
            filter={smartOptionsFilter}
            w={260}
            data={supplierOptions}
            value={supplierParam}
            onChange={(v) => filter('supplier', v)}
          />
          <Select
            label="Наявність"
            placeholder="Усі позиції"
            clearable
            w={180}
            data={[
              { value: 'in_stock', label: 'У наявності (> 0)' },
              { value: 'zero', label: 'Нульові (0)' },
            ]}
            value={stockParam}
            onChange={(v) => filter('stock', v)}
          />
          {showStoreFilter && (
            <Select
              label="Склад"
              placeholder="Усі склади"
              clearable
              searchable
              filter={smartOptionsFilter}
              w={210}
              data={storeOptions}
              value={storeParam}
              onChange={(v) => filter('store', v)}
            />
          )}
        </FilterBar>
        {refs.status === 'error' && <Button variant="subtle" onClick={refs.reload}>Повторити завантаження складів</Button>}
        {result.data ? result.data.total ? (
          <>
          <Grid columns={[
            'Код',
            'Артикул',
            'Товар',
            ...(groupedItems ? [] : ['Постачальник']),
            'Склад',
            'Організація',
            'На початок',
            'Залишок',
            'Інтернет-магазин',
            'Доступно',
            'Резерв',
            'Операції',
          ]}>
            {groupedItems
              ? groupedItems.map((group) => (
                  <Fragment key={group.key}>
                    <Table.Tr className="wh-supplier-group-row">
                      <Table.Td colSpan={11}>
                        <Group justify="space-between" align="center" gap="xs" wrap="wrap">
                          <Group gap={8} align="center">
                            <IconTruckDelivery size={15} aria-hidden="true" />
                            {group.supplierId ? (
                              <PartnerDetailLink id={group.supplierId} className="wh-supplier-group-link">
                                {group.title}
                              </PartnerDetailLink>
                            ) : (
                              <span className="wh-supplier-group-title">{group.title}</span>
                            )}
                          </Group>
                          <span className="wh-supplier-group-meta">
                            Позицій на стор.: {group.items.length} · Залишок: {count(group.totalQty)}
                          </span>
                        </Group>
                      </Table.Td>
                    </Table.Tr>
                    {group.items.map((r) => renderWarehouseRow(r, false))}
                  </Fragment>
                ))
              : result.data.items.map((r) => renderWarehouseRow(r, true))}
          </Grid>
          <div className="app-table-bottom-pager">{pager}</div>
          </>
        ) : (
          <PageState
            kind="empty"
            title={hasFilteringParams ? 'За цими умовами позицій немає' : 'Проведених складських залишків поки немає'}
            action={
              hasFilteringParams ? (
                <Button
                  variant="default"
                  leftSection={<IconFilterOff size={15} />}
                  onClick={() => {
                    searchInput.clear()
                    setParams(new URLSearchParams(), { replace: true })
                  }}
                >
                  Скинути фільтри
                </Button>
              ) : canInitFromCatalog ? (
                <Button leftSection={<IconBuildingWarehouse size={16} />} onClick={() => setInitCatalogOpen(true)}>
                  Перенести залишки з каталогу
                </Button>
              ) : undefined
            }
          />
        ) :
          <PageState kind={result.status === 'ready' ? 'empty' : result.status} onRetry={result.reload} />}
      </section>
      {source && (
        <ShopSourceForm
          row={source}
          close={() => {
            setSource(null)
            result.reload()
          }}
        />
      )}
      {disconnectRow && (
        <DisconnectShopSourceModal
          row={disconnectRow}
          close={() => setDisconnectRow(null)}
          onDisconnected={result.reload}
        />
      )}
      {bulkConnectOpen && (
        <BulkShopSourceModal
          defaultStoreId={params.get('store')}
          close={() => setBulkConnectOpen(false)}
          onConnected={result.reload}
        />
      )}
      {defaultWarehouseOpen && (
        <DefaultWarehouseModal
          current={defaultWarehouse.data ?? null}
          close={() => setDefaultWarehouseOpen(false)}
          onSaved={defaultWarehouse.reload}
        />
      )}
      {supplierAvailabilityOpen && (
        <SupplierAvailabilityModal close={() => setSupplierAvailabilityOpen(false)} />
      )}
      {initCatalogOpen && (
        <InitializeFromCatalogModal
          defaultOrgId={defaultWarehouse.data?.orgId ?? null}
          defaultStoreId={params.get('store') ?? defaultWarehouse.data?.storeId ?? null}
          close={() => setInitCatalogOpen(false)}
          onInitialized={() => {
            result.reload()
            defaultWarehouse.reload()
          }}
        />
      )}
      <Suspense fallback={null}>
        {referencesOpen && (
          <ReferencesModal
            initialTab="stores"
            close={() => setReferencesOpen(false)}
            onChanged={() => {
              refs.reload()
              result.reload()
            }}
          />
        )}
        {opening && (
          <StockOpeningForm
            close={() => setOpening(false)}
            saved={() => {
              setOpening(false)
              result.reload()
            }}
          />
        )}
      </Suspense>
      {history && <MovementHistory row={result.data?.items.find(r => r.orgId === history.orgId && r.storeId === history.storeId && r.productId === history.productId) ?? history}
        onRefresh={result.reload} close={() => setHistory(null)} />}
    </Stack>
  )
}
