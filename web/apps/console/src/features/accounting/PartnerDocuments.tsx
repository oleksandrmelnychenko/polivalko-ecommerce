import { Button, CloseButton, Group, Select, TextInput, Title } from '@mantine/core'
import { IconArrowsSort, IconFiles, IconFilterOff, IconPrinter, IconSearch } from '@tabler/icons-react'
import { useCallback, useMemo } from 'react'
import { useLocation, useNavigate, useSearchParams } from 'react-router-dom'
import { useApiQuery } from '@/shared/api/useApiQuery'
import { useDebouncedSearch } from '@/shared/lib/useDebouncedSearch'
import type { DataTableSortingState } from '@/shared/ui/data-table/types'
import { FilterBar } from '@/shared/ui/FilterBar'
import { MetricLabel } from '@/shared/ui/MetricCard'
import { PageState } from '@/shared/ui/PageState'
import { Paginator } from '@/shared/ui/paginator/Paginator'
import { normalizePageSize } from '@/shared/ui/paginator/pageSize'
import { applyDateRangeChange, normalizeDateRange } from './lib/accountingSearch'
import { PartnerDocumentsGrid } from './PartnerDocumentsGrid'
import type { OrganizationRequisitesRow } from './OrganizationsPage'
import { printPartnerReconciliationAct } from './printDocuments'
import { kindName, read, statusNames, useRegister, type Doc, type Page } from './api'

// The document register serves 50 records per request. Fetch only the batches intersecting the visible page.
const REGISTER_SIZE = 50

const partnerDocSortOptions = [
  { value: 'day_desc', label: 'Дата: новіші спочатку' },
  { value: 'day_asc', label: 'Дата: старіші спочатку' },
  { value: 'number_asc', label: 'Номер (А → Я)' },
  { value: 'number_desc', label: 'Номер (Я → А)' },
  { value: 'total_desc', label: 'Сума: більші спочатку' },
  { value: 'total_asc', label: 'Сума: менші спочатку' },
]
const validPartnerDocSorts = new Set(partnerDocSortOptions.map((o) => o.value))

function sortParamToTableSorting(sort: string): DataTableSortingState {
  switch (sort) {
    case 'day_asc':
      return [{ id: 'date', desc: false }]
    case 'number_asc':
      return [{ id: 'document', desc: false }]
    case 'number_desc':
      return [{ id: 'document', desc: true }]
    case 'total_desc':
      return [{ id: 'amount', desc: true }]
    case 'total_asc':
      return [{ id: 'amount', desc: false }]
    case 'day_desc':
    default:
      return [{ id: 'date', desc: true }]
  }
}

function tableSortingToSortParam(sorting: DataTableSortingState): string {
  const first = sorting[0]
  if (!first) return 'day_desc'
  if (first.id === 'date') return first.desc ? 'day_desc' : 'day_asc'
  if (first.id === 'document') return first.desc ? 'number_desc' : 'number_asc'
  if (first.id === 'amount') return first.desc ? 'total_desc' : 'total_asc'
  return 'day_desc'
}

async function readDocumentPage(filters: URLSearchParams, page: number, size: number, signal?: AbortSignal) {
  const offset = (page - 1) * size
  const firstBatch = Math.floor(offset / REGISTER_SIZE) + 1
  const batch = (index: number) => read<Page<Doc>>('documents?' + filters + '&page=' + index, { signal })
  const first = await batch(firstBatch)
  if (!first.data) return first
  const { total, items } = first.data
  const lastBatch = Math.ceil(Math.min(total, offset + size) / REGISTER_SIZE)
  const rest = await Promise.all(
    Array.from({ length: Math.max(0, lastBatch - firstBatch) }, (_, i) => batch(firstBatch + i + 1)),
  )
  const records = [...items]
  for (const result of rest) {
    if (!result.data) return result
    records.push(...result.data.items)
  }
  const start = offset % REGISTER_SIZE
  return { response: first.response, data: { total, items: records.slice(start, start + size) } }
}

export function PartnerDocuments({ id }: { id: string }) {
  const location = useLocation()
  const navigate = useNavigate()
  const [params] = useSearchParams()
  const size = normalizePageSize(params.get('pageSize'))
  const page = Math.max(1, Math.trunc(Number(params.get('page'))) || 1)
  const dateRange = normalizeDateRange(params.get('from'), params.get('to'))
  const rawSort = params.get('sort') ?? ''
  const sortValue = validPartnerDocSorts.has(rawSort) ? rawSort : 'day_desc'
  const filters = new URLSearchParams({ partnerId: id })
  if (params.get('q')) filters.set('q', params.get('q')!)
  if (dateRange.from) filters.set('from', dateRange.from)
  if (dateRange.to) filters.set('to', dateRange.to)
  if (params.get('status')) filters.set('status', params.get('status')!)
  if (sortValue !== 'day_desc') filters.set('sort', sortValue)
  const query = useApiQuery(
    'partner-documents:' + filters + ':' + page + ':' + size,
    (signal) => readDocumentPage(filters, page, size, signal),
    { keepPrevious: true },
  )
  const reqs = useRegister<OrganizationRequisitesRow[]>('organizations/requisites')
  const total = query.data?.total
  const items = query.data?.items ?? []

  const updateParams = useCallback(
    (patch: Record<string, string | null>, resetPage = true) => {
      const next = new URLSearchParams(window.location.search)
      if (resetPage) next.delete('page')
      for (const [k, v] of Object.entries(patch)) {
        if (v) next.set(k, v)
        else next.delete(k)
      }
      navigate(
        { pathname: '/finance/partners/' + id, search: next.toString() },
        { replace: true, state: location.state },
      )
    },
    [id, location.state, navigate],
  )

  const commitSearch = useCallback(
    (nextQuery: string) => {
      updateParams({ q: nextQuery.trim() || null })
    },
    [updateParams],
  )
  const searchInput = useDebouncedSearch(params.get('q') ?? '', commitSearch, 300)

  function change(key: string, value: string) {
    if (key !== 'page') searchInput.flush()
    updateParams({ [key]: value || null }, key !== 'page')
  }

  function changeDate(field: 'from' | 'to', value: string) {
    searchInput.flush()
    const nextRange = applyDateRangeChange(dateRange.from, dateRange.to, field, value)
    updateParams({ from: nextRange.from || null, to: nextRange.to || null })
  }

  const tableSorting = useMemo(() => sortParamToTableSorting(sortValue), [sortValue])
  const handleSortingChange = useCallback(
    (nextSorting: DataTableSortingState) => {
      searchInput.flush()
      const nextSort = tableSortingToSortParam(nextSorting)
      updateParams({ sort: nextSort === 'day_desc' ? null : nextSort })
    },
    [searchInput, updateParams],
  )

  function printAct() {
    if (!items.length) return
    const firstOrgName = items.find((d) => d.organization)?.organization ?? null
    const matchedOrg = (reqs.data ?? []).find((o) => firstOrgName && o.title === firstOrgName) ?? (reqs.data ?? [])[0] ?? null
    const partnerTitle = items.find((d) => d.partnerTitle)?.partnerTitle ?? 'Контрагент'
    const periodLabel = dateRange.from || dateRange.to ? `${dateRange.from || 'початок'} — ${dateRange.to || 'поточна дата'}` : 'За всіма показаними документами'
    const rows = items
      .slice()
      .reverse()
      .map((d) => {
        const amt = Number(String(d.amount ?? '0').replace(',', '.')) || 0
        const isDebit = (d.entityType === 'invoice' && d.kind === 'out') || d.entityType === 'supplierReturn'
        return {
          day: d.day ?? '',
          title: `${kindName(d) || 'Документ'} № ${d.number || d.sourceId}`,
          debit: isDebit ? amt : 0,
          credit: isDebit ? 0 : amt,
        }
      })
    printPartnerReconciliationAct({ partnerTitle, org: matchedOrg, periodLabel, rows })
  }

  const hasFilters = Boolean(searchInput.text.trim() || params.get('q') || dateRange.from || dateRange.to || params.get('status') || sortValue !== 'day_desc')

  return (
    <div className="partner-documents">
      <Group justify="space-between" align="center" gap="xs" wrap="wrap" mb="xs">
        <Title order={2}>
          <MetricLabel icon={IconFiles}>Документи контрагента</MetricLabel>
        </Title>
        {items.length > 0 ? (
          <Button size="xs" radius="xl" variant="default" leftSection={<IconPrinter size={14} />} onClick={printAct}>
            Акт звірки (друк)
          </Button>
        ) : null}
      </Group>
      <FilterBar
        label="Фільтри документів контрагента"
        activeCount={[dateRange.from, dateRange.to, params.get('status')].filter(Boolean).length}
        search={
          <>
            <TextInput
              className="app-filter-wide"
              aria-label="Пошук документів"
              placeholder="Номер або організація…"
              leftSection={<IconSearch size={16} stroke={1.7} />}
              rightSection={
                searchInput.text ? (
                  <CloseButton size="sm" aria-label="Очистити пошук" onClick={searchInput.clear} />
                ) : undefined
              }
              value={searchInput.text}
              maxLength={160}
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
              data={partnerDocSortOptions}
              value={sortValue}
              onChange={(v) => change('sort', !v || v === 'day_desc' ? '' : v)}
            />
          </>
        }
        actions={
          <>
            {hasFilters && (
              <Button
                variant="subtle"
                size="xs"
                aria-label="Скинути фільтри"
                leftSection={<IconFilterOff size={15} />}
                onClick={() => {
                  searchInput.clear()
                  updateParams({ q: null, from: null, to: null, status: null, sort: null, page: null }, false)
                }}
              >
                Скинути
              </Button>
            )}
            <span className="app-filter-summary">Знайдено: {total?.toLocaleString('uk-UA') ?? '—'}</span>
            <Paginator
              page={page}
              pageSize={size}
              totalPages={total === undefined ? undefined : Math.ceil(total / size)}
              isLoading={query.isFetching}
              onPageChange={(n) => change('page', n > 1 ? String(n) : '')}
              onPageSizeChange={(n) => change('pageSize', String(n))}
              onRefresh={query.reload}
            />
          </>
        }
      >
        <TextInput
          type="date"
          label="З дати"
          value={dateRange.from}
          max={dateRange.to || undefined}
          onChange={(event) => changeDate('from', event.currentTarget.value)}
        />
        <TextInput
          type="date"
          label="До дати"
          value={dateRange.to}
          min={dateRange.from || undefined}
          onChange={(event) => changeDate('to', event.currentTarget.value)}
        />
        <Select
          label="Статус"
          placeholder="Усі"
          clearable
          data={Object.entries(statusNames).map(([value, label]) => ({ value, label }))}
          value={params.get('status')}
          onChange={(value) => change('status', value ?? '')}
        />
      </FilterBar>
      {query.status === 'error' || query.status === 'forbidden' ? (
        <PageState kind={query.status} onRetry={query.reload} />
      ) : (
        <PartnerDocumentsGrid
          rows={query.data?.items ?? []}
          loading={query.isLoading}
          fetching={query.isFetching}
          sorting={tableSorting}
          onSortingChange={handleSortingChange}
        />
      )}
    </div>
  )
}
