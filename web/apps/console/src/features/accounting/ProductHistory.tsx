import { ProductCode } from '@/shared/ui/ProductCode'
import { DocumentLink } from '@/shared/ui/DocumentLink'
import { ActionIcon, Button, CloseButton, Group, Loader, Select, Stack, Table, Text, TextInput, Title, Tooltip } from '@mantine/core'
import { IconArrowLeft, IconArrowsSort, IconFilterOff, IconSearch } from '@tabler/icons-react'
import { useCallback, useMemo } from 'react'
import { Link, useLocation, useNavigate, useSearchParams } from 'react-router-dom'
import type { components } from '@polivalko/shared/api/schema'
import { serverPassthroughFilter } from '@/shared/lib/smartSelect'
import { useDebouncedSearch } from '@/shared/lib/useDebouncedSearch'
import { AppDateInput } from '@/shared/ui/AppDateInput'
import { FilterBar } from '@/shared/ui/FilterBar'
import { PageHeader } from '@/shared/ui/PageHeader'
import { PageState } from '@/shared/ui/PageState'
import { Paginator } from '@/shared/ui/paginator/Paginator'
import {
  applyDateRangeChange,
  normalizeDateRange,
  useAccountingAsyncSelect,
} from './lib/accountingSearch'
import type { AccountingProductLookup } from './BarcodeScannerBar'
import { Grid } from './RegisterTable'
import { isInteractiveClick, useRowNavigate } from './lib/rowNav'
import { kindName, money, read, statusNames, useRegister, type Page } from './api'

const historySortOptions = [
  { value: 'day_desc', label: 'Дата: новіші спочатку' },
  { value: 'day_asc', label: 'Дата: старіші спочатку' },
  { value: 'number_asc', label: 'Номер (А → Я)' },
  { value: 'qty_desc', label: 'Кількість: більше → менше' },
  { value: 'qty_asc', label: 'Кількість: менше → більше' },
  { value: 'total_desc', label: 'Сума: більші спочатку' },
  { value: 'total_asc', label: 'Сума: менші спочатку' },
]
const validHistorySorts = new Set(historySortOptions.map((o) => o.value))
const validHistoryStatuses = new Set(Object.keys(statusNames))

export function buildProductHistoryQueryParams(params: URLSearchParams): URLSearchParams {
  const account = (params.get('account') ?? '').trim()
  const productRef = (params.get('productRef') ?? '').trim()
  const dateRange = normalizeDateRange(params.get('from'), params.get('to'))
  const rawStatus = (params.get('status') ?? '').trim()
  const status = validHistoryStatuses.has(rawStatus) ? rawStatus : ''
  const rawSort = (params.get('sort') ?? '').trim()
  const sort = validHistorySorts.has(rawSort) ? rawSort : 'day_desc'
  const q = (params.get('q') ?? '').trim().slice(0, 160)
  const page = Math.max(1, Math.trunc(Number(params.get('page'))) || 1)

  const next = new URLSearchParams()
  if (account) next.set('account', account)
  if (productRef) next.set('productRef', productRef)
  if (q) next.set('q', q)
  if (dateRange.from) next.set('from', dateRange.from)
  if (dateRange.to) next.set('to', dateRange.to)
  if (status) next.set('status', status)
  if (sort !== 'day_desc') next.set('sort', sort)
  if (page > 1) next.set('page', String(page))
  return next
}

export function ProductHistory() {
  const [params, setParams] = useSearchParams()
  const location = useLocation()
  const navigate = useNavigate()
  const { openDocument } = useRowNavigate()
  const navState = location.state as {
    backTo?: unknown
    backLabel?: unknown
    documentBackground?: unknown
  } | null
  const validBackTo =
    typeof navState?.backTo === 'string' && navState.backTo.startsWith('/') && !navState.backTo.startsWith('//')
      ? navState.backTo
      : null
  const backLabel =
    validBackTo
      ? typeof navState?.backLabel === 'string' && navState.backLabel.trim()
        ? navState.backLabel.trim()
        : validBackTo.startsWith('/finance/documents/')
          ? 'Документ'
          : 'Назад'
      : 'Склад'
  const account = (params.get('account') ?? '').trim()
  const productRef = (params.get('productRef') ?? '').trim()
  const hasTarget = Boolean(account && productRef)
  const dateRange = normalizeDateRange(params.get('from'), params.get('to'))
  const rawStatus = (params.get('status') ?? '').trim()
  const statusParam = validHistoryStatuses.has(rawStatus) ? rawStatus : ''
  const rawSort = (params.get('sort') ?? '').trim()
  const sortValue = validHistorySorts.has(rawSort) ? rawSort : 'day_desc'
  const page = Math.max(1, Math.trunc(Number(params.get('page'))) || 1)

  const apiParams = useMemo(() => buildProductHistoryQueryParams(params), [params])

  const data = useRegister<Page<components['schemas']['ProductMovement']>>(
    'product-history?' + apiParams,
    hasTarget,
  )

  const searchProducts = useCallback(async (q: string, signal: AbortSignal) => {
    const res = await read<AccountingProductLookup[]>('products?search=' + encodeURIComponent(q), { signal })
    return res.response.ok && res.data ? res.data : []
  }, [])
  const productPicker = useAccountingAsyncSelect<AccountingProductLookup>({
    search: searchProducts,
    minLength: 2,
    debounceMs: 250,
    enabled: !hasTarget,
  })
  const pickerOptions = useMemo(
    () =>
      productPicker.items.map((item) => ({
        value: item.id,
        label: item.sku ? `${item.name} (${item.sku})` : item.name,
      })),
    [productPicker.items],
  )

  const updateParams = useCallback(
    (patch: Record<string, string | null>, resetPage = true) => {
      setParams(
        (prev) => {
          const next = new URLSearchParams(prev)
          if (resetPage) next.delete('page')
          for (const [k, v] of Object.entries(patch)) {
            if (v) next.set(k, v)
            else next.delete(k)
          }
          return next
        },
        { replace: true },
      )
    },
    [setParams],
  )

  const commitSearch = useCallback(
    (nextQuery: string) => {
      updateParams({ q: nextQuery.trim() || null })
    },
    [updateParams],
  )
  const searchInput = useDebouncedSearch(params.get('q') ?? '', commitSearch, 300)
  const activeQuery = searchInput.text.trim()

  function changeDate(field: 'from' | 'to', value: string) {
    searchInput.flush()
    const nextRange = applyDateRangeChange(dateRange.from, dateRange.to, field, value)
    updateParams({ from: nextRange.from || null, to: nextRange.to || null })
  }

  const items = data.data?.items ?? []

  const result = data.data
  const productTitle = result?.items[0]?.title
  const header = (
    <PageHeader
      title={productTitle ? `Історія товару · ${productTitle}` : 'Історія товару'}
      heading={
        <div className="console-detail-heading">
          <Tooltip label={`Назад: ${backLabel}`} openDelay={300}>
            <ActionIcon
              component={Link}
              to={validBackTo ?? '/warehouse/stock'}
              state={validBackTo && navState?.documentBackground ? { documentBackground: navState.documentBackground } : undefined}
              variant="subtle"
              color="gray"
              radius="xl"
              size="sm"
              aria-label={`Назад: ${backLabel}`}
              onClick={(event) => {
                const historyIdx = typeof window.history.state?.idx === 'number' ? window.history.state.idx : 0
                if (
                  validBackTo &&
                  historyIdx > 0 &&
                  !event.defaultPrevented &&
                  event.button === 0 &&
                  !event.metaKey &&
                  !event.ctrlKey &&
                  !event.shiftKey &&
                  !event.altKey
                ) {
                  event.preventDefault()
                  navigate(-1)
                }
              }}
            >
              <IconArrowLeft size={16} stroke={1.8} />
            </ActionIcon>
          </Tooltip>
          <h1>{productTitle ? `Історія товару · ${productTitle}` : 'Історія товару'}</h1>
        </div>
      }
    />
  )
  if (!hasTarget) {
    return (
      <Stack gap="sm" className="ledger-workspace">
        {header}
        <section className="ledger-card" aria-label="Вибір товару для перегляду історії">
          <Stack gap="md" p="md" maw={560}>
            <div>
              <Title order={2}>Оберіть товар</Title>
              <Text size="sm" c="dimmed" mt={4}>
                Знайдіть товар за назвою, артикулом або штрихкодом, щоб переглянути всі його надходження, продажі та складські рухи.
              </Text>
            </div>
            <Select
              label="Пошук товару"
              placeholder="Введіть назву, артикул або штрихкод…"
              searchable
              clearable
              filter={serverPassthroughFilter}
              searchValue={productPicker.searchValue}
              onSearchChange={productPicker.onSearchChange}
              data={pickerOptions}
              value={null}
              leftSection={<IconSearch size={16} />}
              rightSection={productPicker.loading ? <Loader size={14} /> : undefined}
              nothingFoundMessage={
                productPicker.loading
                  ? 'Пошук…'
                  : productPicker.searchValue.trim().length < 2
                    ? 'Введіть щонайменше 2 символи'
                    : 'Товарів не знайдено'
              }
              onChange={(selectedId) => {
                if (!selectedId) return
                const picked = productPicker.items.find((item) => item.id === selectedId)
                productPicker.markSelectedLabel(picked ? (picked.sku ? `${picked.name} (${picked.sku})` : picked.name) : '')
                setParams({ account: 'polivalko-native', productRef: selectedId })
              }}
            />
            <Group>
              <Button component={Link} to="/warehouse/stock" variant="default" size="xs">
                Перейти до залишків
              </Button>
            </Group>
          </Stack>
        </section>
      </Stack>
    )
  }

  if (!result) {
    return (
      <>
        {header}
        <PageState kind={data.status === 'ready' ? 'empty' : data.status} onRetry={data.reload} />
      </>
    )
  }
  const hasFilters = Boolean(activeQuery || params.get('q') || statusParam || dateRange.from || dateRange.to || sortValue !== 'day_desc')
  const pager = (
    <Paginator
      page={page}
      pageSize={50}
      totalPages={Math.ceil(result.total / 50)}
      isLoading={data.isFetching}
      onPageChange={(p) => updateParams({ page: p > 1 ? String(p) : null }, false)}
      onRefresh={data.reload}
    />
  )

  return (
    <Stack gap="sm" className="ledger-workspace">
      {header}
      <section className="ledger-card product-history-card">
        <header className="ledger-card-head">
          <Title order={2}>{result.items[0]?.title || 'Історія товару'}</Title>
          <Text size="sm" c="dimmed">
            <ProductCode id={productRef} code={account === 'polivalko-native' ? null : productRef} />Історія товару · Записів · {result.total.toLocaleString('uk-UA')}
          </Text>
        </header>
        <FilterBar
          label="Фільтри історії товару"
          activeCount={[dateRange.from, dateRange.to, statusParam].filter(Boolean).length}
          search={
            <>
              <TextInput
                className="app-filter-wide"
                aria-label="Пошук в історії товару"
                placeholder="Номер документа, склад, артикул або назва…"
                leftSection={<IconSearch size={16} />}
                rightSection={
                  searchInput.text ? (
                    <CloseButton size="sm" aria-label="Очистити пошук" onClick={searchInput.clear} />
                  ) : undefined
                }
                maxLength={160}
                value={searchInput.text}
                onChange={(e) => searchInput.changeText(e.currentTarget.value)}
                onKeyDown={(e) => {
                  if (e.key === 'Enter') searchInput.flush()
                }}
              />
              <Select
                aria-label="Сортування"
                w={215}
                leftSection={<IconArrowsSort size={15} />}
                allowDeselect={false}
                data={historySortOptions}
                value={sortValue}
                onChange={(v) => {
                  searchInput.flush()
                  updateParams({ sort: !v || v === 'day_desc' ? null : v })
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
                    updateParams({ q: null, from: null, to: null, status: null, sort: null, page: null }, false)
                  }}
                >
                  Скинути
                </Button>
              )}
              {pager}
            </>
          }
        >
          <AppDateInput
            label="З дати"
            value={dateRange.from}
            max={dateRange.to || undefined}
            onChange={(value) => changeDate('from', value)}
          />
          <AppDateInput
            label="До дати"
            value={dateRange.to}
            min={dateRange.from || undefined}
            onChange={(value) => changeDate('to', value)}
          />
          <Select
            label="Статус"
            clearable
            placeholder="Усі"
            data={Object.entries(statusNames).map(([value, label]) => ({ value, label }))}
            value={statusParam || null}
            onChange={(v) => {
              searchInput.flush()
              updateParams({ status: v })
            }}
          />
        </FilterBar>
        {items.length ? (
          <>
            <Grid columns={['Дата', 'Документ', 'Сума', 'Кількість', 'Ціна', 'Статус', 'Товар у документі', 'Склад']}>
              {items.map((r) => (
                <Table.Tr
                  key={r.documentId + ':' + r.position}
                  className="app-row-clickable"
                  onClick={(e) => {
                    if (isInteractiveClick(e)) return
                    openDocument(r.documentId)
                  }}
                >
                  <Table.Td className="ledger-number">{r.day || '—'}</Table.Td>
                  <Table.Td>
                    <DocumentLink id={r.documentId}>
                      {kindName(r)} № {r.number || '—'}
                    </DocumentLink>
                  </Table.Td>
                  <Table.Td className="register-money">{money(r.total, r.currency)}</Table.Td>
                  <Table.Td className="ledger-number" style={{ textAlign: 'right' }}>{r.quantity ?? '—'}</Table.Td>
                  <Table.Td className="ledger-number" style={{ textAlign: 'right' }}>{money(r.price)}</Table.Td>
                  <Table.Td>{statusNames[r.status ?? ''] ?? r.status ?? '—'}</Table.Td>
                  <Table.Td>
                    <ProductCode id={productRef} code={account === 'polivalko-native' ? null : productRef} />{r.title} {r.sku}
                  </Table.Td>
                  <Table.Td>{r.store ?? '—'}</Table.Td>
                </Table.Tr>
              ))}
            </Grid>
            <div className="app-table-bottom-pager">{pager}</div>
          </>
        ) : (
          <PageState kind="empty" title="Записів за цими умовами немає" />
        )}
      </section>
    </Stack>
  )
}
