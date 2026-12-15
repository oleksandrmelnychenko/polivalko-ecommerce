import { Button, CloseButton, Group, Modal, Select, Stack, Text, TextInput, Title } from '@mantine/core'
import { IconArrowsSort, IconFiles, IconFilterOff, IconPrinter, IconSearch } from '@tabler/icons-react'
import { useCallback, useEffect, useMemo, useState } from 'react'
import { useLocation, useNavigate, useSearchParams } from 'react-router-dom'
import { problemMessage } from '@/shared/api/problem'
import { useApiQuery } from '@/shared/api/useApiQuery'
import { useDebouncedSearch } from '@/shared/lib/useDebouncedSearch'
import type { DataTableSortingState } from '@/shared/ui/data-table/types'
import { AppDateInput } from '@/shared/ui/AppDateInput'
import { FilterBar } from '@/shared/ui/FilterBar'
import { MetricLabel } from '@/shared/ui/MetricCard'
import { notifyError, notifyInfo } from '@/shared/ui/notify'
import { PageState } from '@/shared/ui/PageState'
import { Paginator } from '@/shared/ui/paginator/Paginator'
import { normalizePageSize } from '@/shared/ui/paginator/pageSize'
import { applyDateRangeChange, normalizeDateRange } from './lib/accountingSearch'
import { PartnerDocumentsGrid } from './PartnerDocumentsGrid'
import type { OrganizationRequisitesRow } from './OrganizationsPage'
import type { PartnerReconciliationActParams } from './printDocuments'
import {
  ACCOUNTING_DOCUMENT_CHANGED,
  currencyLabel,
  money,
  read,
  statusNames,
  useRegister,
  type Doc,
  type Page,
} from './api'

export type PartnerReconciliationRow = {
  day: string
  title: string
  debit: string
  credit: string
}

export type PartnerReconciliationSection = {
  orgId: string | null
  organization: string
  currency: string
  openingBalance: string
  totalDebit: string
  totalCredit: string
  closingBalance: string
  rows: PartnerReconciliationRow[]
}

export type PartnerReconciliationResponse = {
  partnerId: string
  partnerTitle: string
  from: string | null
  to: string | null
  sections: PartnerReconciliationSection[]
}

export function buildReconciliationPath(partnerId: string, from: string, to: string): string {
  const qs = new URLSearchParams()
  if (from) qs.set('from', from)
  if (to) qs.set('to', to)
  const suffix = qs.toString()
  return `partners/${partnerId}/reconciliation${suffix ? '?' + suffix : ''}`
}

export function buildReconciliationActParams(
  reconciliation: PartnerReconciliationResponse,
  section: PartnerReconciliationSection,
  requisites: OrganizationRequisitesRow[],
): PartnerReconciliationActParams {
  const matchedOrg =
    (section.orgId ? requisites.find((o) => o.orgId === section.orgId) : undefined) ??
    (section.organization ? requisites.find((o) => o.title === section.organization) : undefined) ??
    null
  const periodLabel =
    reconciliation.from && reconciliation.to
      ? `${reconciliation.from} — ${reconciliation.to}`
      : reconciliation.from
        ? `з ${reconciliation.from}`
        : reconciliation.to
          ? `по ${reconciliation.to}`
          : 'За весь період'
  return {
    partnerTitle: reconciliation.partnerTitle || 'Контрагент',
    org: matchedOrg,
    organizationTitle: section.organization || null,
    periodLabel,
    currency: section.currency || 'UAH',
    openingBalance: Number(String(section.openingBalance ?? '0').replace(',', '.')) || 0,
    showOpeningRow: Boolean(reconciliation.from),
    rows: section.rows.map((r) => ({
      day: r.day ?? '',
      title: r.title ?? 'Документ',
      debit: Number(String(r.debit ?? '0').replace(',', '.')) || 0,
      credit: Number(String(r.credit ?? '0').replace(',', '.')) || 0,
    })),
  }
}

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
const partnerDocStatusOptions = Object.entries(statusNames).map(([value, label]) => ({ value, label }))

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
  const { reload } = query
  useEffect(() => {
    window.addEventListener(ACCOUNTING_DOCUMENT_CHANGED, reload)
    return () => window.removeEventListener(ACCOUNTING_DOCUMENT_CHANGED, reload)
  }, [reload])
  const reqs = useRegister<OrganizationRequisitesRow[]>('organizations/requisites')
  const [printingAct, setPrintingAct] = useState(false)
  const [actPicker, setActPicker] = useState<PartnerReconciliationResponse | null>(null)
  const total = query.data?.total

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

  async function printSection(reconciliation: PartnerReconciliationResponse, section: PartnerReconciliationSection) {
    const { printPartnerReconciliationAct } = await import('./printDocuments')
    printPartnerReconciliationAct(buildReconciliationActParams(reconciliation, section, reqs.data ?? []))
  }

  async function printAct() {
    if (printingAct) return
    setPrintingAct(true)
    try {
      const res = await read<PartnerReconciliationResponse>(
        buildReconciliationPath(id, dateRange.from, dateRange.to),
      )
      if (!res.response.ok || !res.data) {
        notifyError(problemMessage(res.error, 'Не вдалося сформувати акт звірки.'))
        return
      }
      if (res.data.sections.length === 0) {
        notifyInfo('За обраний період немає проведених розрахункових операцій для акта звірки.')
        return
      }
      if (res.data.sections.length === 1) {
        await printSection(res.data, res.data.sections[0])
        return
      }
      setActPicker(res.data)
    } catch {
      notifyError('Немає зв’язку із сервером.')
    } finally {
      setPrintingAct(false)
    }
  }

  const hasFilters = Boolean(searchInput.text.trim() || params.get('q') || dateRange.from || dateRange.to || params.get('status') || sortValue !== 'day_desc')
  const pager = (
    <Paginator
      page={page}
      pageSize={size}
      totalPages={total === undefined ? undefined : Math.ceil(total / size)}
      isLoading={query.isFetching}
      onPageChange={(n) => change('page', n > 1 ? String(n) : '')}
      onPageSizeChange={(n) => change('pageSize', String(n))}
      onRefresh={query.reload}
    />
  )

  return (
    <div className="partner-documents">
      <Group justify="space-between" align="center" gap="xs" wrap="wrap" mb="xs">
        <Title order={2}>
          <MetricLabel icon={IconFiles}>Документи контрагента</MetricLabel>
        </Title>
        {query.status !== 'forbidden' ? (
          <Button
            size="xs"
            radius="xl"
            variant="default"
            leftSection={<IconPrinter size={14} />}
            loading={printingAct}
            onClick={() => void printAct()}
          >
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
          placeholder="Усі"
          clearable
          data={partnerDocStatusOptions}
          value={params.get('status')}
          onChange={(value) => change('status', value ?? '')}
        />
      </FilterBar>
      {query.status === 'error' || query.status === 'forbidden' ? (
        <PageState kind={query.status} onRetry={query.reload} />
      ) : (
        <>
          <PartnerDocumentsGrid
            rows={query.data?.items ?? []}
            loading={query.isLoading}
            fetching={query.isFetching}
            sorting={tableSorting}
            onSortingChange={handleSortingChange}
          />
          <div className="app-table-bottom-pager">{pager}</div>
        </>
      )}
      <Modal
        opened={actPicker !== null}
        onClose={() => setActPicker(null)}
        title="Оберіть організацію та валюту для акта звірки"
        size="md"
      >
        {actPicker && (
          <Stack gap="sm">
            <Text size="sm" c="dimmed">
              У контрагента є розрахунки за кількома організаціями або валютами. Акт звірки формується окремо для кожної пари.
            </Text>
            {actPicker.sections.map((section) => (
              <Group
                key={`${section.orgId ?? section.organization}:${section.currency}`}
                justify="space-between"
                align="center"
                wrap="nowrap"
                p="xs"
                style={{ border: '1px solid var(--mantine-color-default-border)', borderRadius: 8 }}
              >
                <div>
                  <Text size="sm" fw={600}>
                    {section.organization || 'Без організації'} · {currencyLabel(section.currency) || section.currency}
                  </Text>
                  <Text size="xs" c="dimmed">
                    Операцій · {section.rows.length} · Кінцеве сальдо: {money(section.closingBalance, section.currency)}
                  </Text>
                </div>
                <Button
                  size="xs"
                  radius="xl"
                  variant="default"
                  leftSection={<IconPrinter size={14} />}
                  onClick={() => {
                    void printSection(actPicker, section)
                    setActPicker(null)
                  }}
                >
                  Друк
                </Button>
              </Group>
            ))}
          </Stack>
        )}
      </Modal>
    </div>
  )
}
