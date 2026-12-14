import { IconFilterOff, IconSearch } from '@tabler/icons-react'
import { SalesRegister } from '@/shared/sales/SalesRegister'
import { ActionIcon, Button, CloseButton, Select, Stack, Text, TextInput, Tooltip } from '@mantine/core'
import { useCallback, useMemo, useState } from 'react'
import { useMediaQuery } from '@mantine/hooks'
import { useSearchParams } from 'react-router-dom'
import { usePermissions } from '@/features/auth'
import { withCsrf } from '@/shared/api/csrf'
import { NETWORK_ERROR, problemMessage } from '@/shared/api/problem'
import { useApiQuery } from '@/shared/api/useApiQuery'
import { PermissionKeys } from '@/shared/auth/permissionKeys'
import { notifySummaryStale } from '@/shared/lib/events'
import { useDebouncedSearch } from '@/shared/lib/useDebouncedSearch'
import { DataTable } from '@/shared/ui/data-table/DataTable'
import type { DataTableSortingState } from '@/shared/ui/data-table/types'
import { DateRangeFilter } from '@/shared/ui/DateRangeFilter'
import { FilterBar } from '@/shared/ui/FilterBar'
import { ListPage, ListPageBody } from '@/shared/ui/ListPage'
import { notifyError } from '@/shared/ui/notify'
import { PageHeader } from '@/shared/ui/PageHeader'
import { PageState } from '@/shared/ui/PageState'
import { AppEditorModal } from '@/shared/ui/AppEditorModal'
import { Paginator } from '@/shared/ui/paginator/Paginator'
import { changeServiceRequestStatus, getServiceRequest, getServiceRequestCounts, getServiceRequests, type RequestStatus, type ServiceRequest } from '../api/requestsApi'
import { RequestDetailPane } from '../components/RequestDetailPane'
import { requestsColumns } from '../components/requestsColumns'
import { hasActiveRequestFilters, sortingToSort, sortToSorting, useRequestsState } from '../lib/useRequestsState'
import '@/shared/ui/split/split.css'
import '@/shared/sales/sales-list.css'
import './requests.css'

const getRowId = (row: ServiceRequest) => row.id
const countFormat = new Intl.NumberFormat('uk-UA')
const REQUEST_STATUSES: Array<{ value: RequestStatus | ''; label: string }> = [
  { value: '', label: 'Усі заявки' },
  { value: 'new', label: 'Нові' },
  { value: 'inProgress', label: 'В роботі' },
  { value: 'done', label: 'Виконані' },
]

export function RequestsPage() {
  const { can } = usePermissions()
  const canChange = can(PermissionKeys.Requests.ChangeStatus)
  const canViewOrders = can(PermissionKeys.Orders.View)
  const { state, update, reset } = useRequestsState()
  const countFilters = useMemo(
    () => ({ q: state.q.trim() || undefined, from: state.from || undefined, to: state.to || undefined }),
    [state.from, state.q, state.to],
  )
  const query = useMemo(
    () => ({
      ...countFilters,
      status: state.status || undefined,
      sort: state.sort === 'newest' ? undefined : state.sort,
      page: state.page,
      pageSize: state.pageSize,
    }),
    [countFilters, state.page, state.pageSize, state.sort, state.status],
  )
  const requests = useApiQuery(
    `requests:${JSON.stringify(query)}`,
    (signal) => getServiceRequests(query, signal),
    { keepPrevious: true },
  )
  const counts = useApiQuery(
    `requests-counts:${JSON.stringify(countFilters)}`,
    (signal) => getServiceRequestCounts(countFilters, signal),
    { keepPrevious: true },
  )
  const filtered = hasActiveRequestFilters(state)
  const commitQ = useCallback((value: string) => update({ q: value }), [update])
  const { text: searchText, changeText, clear: clearSearch, flush: flushSearch, cancel: cancelSearch } = useDebouncedSearch(
    state.q,
    commitQ,
    300,
  )
  const sorting = useMemo(() => sortToSorting(state.sort), [state.sort])
  const onSortingChange = useCallback((next: DataTableSortingState) => update({ sort: sortingToSort(next) }), [update])
  const [pending, setPending] = useState<{ id: string; status: RequestStatus } | null>(null)
  const [snapshot, setSnapshot] = useState<ServiceRequest | null>(null)
  const [params, setParams] = useSearchParams()
  const pickedId = params.get('id')

  const page = requests.data
  const failed = requests.status === 'error' || requests.status === 'forbidden'
  const rows = useMemo(() => (failed ? [] : (page?.items ?? [])), [failed, page])
  const local = rows.find((row) => row.id === pickedId) ?? (snapshot?.id === pickedId ? snapshot : null)
  const lookup = useApiQuery(`request:${pickedId}`, (signal) => getServiceRequest(pickedId!, signal), { enabled: Boolean(pickedId && !local && requests.status !== 'forbidden') })
  const selected = local ?? (lookup.status === 'ready' && lookup.data?.id === pickedId ? lookup.data : null)
  const detail = selected ?? snapshot
  const compact = useMediaQuery('(max-width: 48em)')

  const setRequestId = useCallback((id: string | null) => {
    // A filter navigation may already be in the URL while the table still renders its previous rows.
    const next = new URLSearchParams(window.location.search)
    if (id) next.set('id', id)
    else next.delete('id')
    setParams(next, { replace: true })
  }, [setParams])

  const select = useCallback((row: ServiceRequest) => {
    setSnapshot(row)
    setRequestId(row.id)
  }, [setRequestId])
  const columns = useMemo(() => requestsColumns(select, compact === true), [select, compact])

  function close() {
    if (pending) return
    if (selected) setSnapshot(selected)
    setRequestId(null)
  }

  function reloadAll() {
    requests.reload()
    counts.reload()
    notifySummaryStale()
  }

  async function changeStatus(row: ServiceRequest, status: RequestStatus) {
    setPending({ id: row.id, status })
    try {
      const result = await withCsrf((headers) => changeServiceRequestStatus(headers, row.id, status))
      if (result.data) {
        const next = result.data
        setSnapshot(next)
        if (page) requests.setData({ ...page, items: page.items.map((item) => (item.id === next.id ? next : item)) })
        lookup.setData(next)
        reloadAll()
      } else {
        notifyError(problemMessage(result.error, 'Статус не змінено.'))
      }
    } catch {
      notifyError(NETWORK_ERROR)
    } finally {
      setPending(null)
    }
  }

  const emptyText = failed ? (
    <Stack align="center" gap={8}>
      <Text size="sm">{problemMessage(requests.problem, 'Не вдалося завантажити дані.')}</Text>
      <Button size="xs" variant="default" onClick={requests.reload}>
        Спробувати ще раз
      </Button>
    </Stack>
  ) : filtered || state.status ? (
    'За цими умовами заявок немає.'
  ) : (
    'Заявок немає. Вони приходять з форми на сторінці послуг.'
  )

  const statusCounts = useMemo(() => {
    const map = new Map<string, number>()
    if (counts.status !== 'ready' || !counts.data) return map
    map.set('', counts.data.all)
    map.set('new', counts.data.byStatus.new)
    map.set('inProgress', counts.data.byStatus.inProgress)
    map.set('done', counts.data.byStatus.done)
    return map
  }, [counts.data, counts.status])

  const statusOptions = useMemo(
    () =>
      REQUEST_STATUSES.map(({ value, label }) => {
        const count = counts.status === 'ready' && counts.data ? (statusCounts.get(value) ?? 0) : null
        return { value, label: count !== null ? `${label} (${count})` : label }
      }),
    [counts.data, counts.status, statusCounts],
  )

  return (
    <ListPage className="sales-list-page requests-list-page">
      <PageHeader title="Заявки на послуги" />

      <SalesRegister ariaLabel="Заявки на послуги">
        <FilterBar
          label="Фільтри заявок"
          activeCount={[state.from, state.to].filter(Boolean).length}
          search={
            <>
              <Select
                className="app-status-select"
                aria-label="Статус заявки"
                allowDeselect={false}
                data={statusOptions}
                value={state.status}
                onChange={(value) => {
                  flushSearch()
                  update({ status: (value ?? '') as RequestStatus | '' })
                }}
                renderOption={({ option }) => {
                  const base = REQUEST_STATUSES.find((item) => item.value === option.value)
                  const count = counts.status === 'ready' && counts.data ? (statusCounts.get(option.value) ?? 0) : null
                  return (
                    <div className="app-status-option">
                      <span>{base?.label ?? option.label}</span>
                      {count !== null ? <span className="app-status-option-count">{count}</span> : null}
                    </div>
                  )
                }}
              />
              <TextInput
                className="app-filter-wide"
                aria-label="Пошук заявок"
                placeholder="Ім’я, телефон, послуга або коментар…"
                value={searchText}
                leftSection={<IconSearch size={16} stroke={1.7} />}
                rightSection={searchText ? <CloseButton size="sm" aria-label="Очистити пошук" onClick={clearSearch} /> : null}
                autoComplete="off"
                spellCheck={false}
                onChange={(event) => changeText(event.currentTarget.value)}
                onKeyDown={(event) => {
                  if (event.key === 'Enter') flushSearch()
                }}
              />
            </>
          }
          actions={
            <>
              {filtered ? (
                <Tooltip label="Скинути фільтри">
                  <ActionIcon
                    variant="default"
                    aria-label="Скинути фільтри"
                    onClick={() => {
                      cancelSearch()
                      reset()
                    }}
                  >
                    <IconFilterOff size={17} stroke={1.7} />
                  </ActionIcon>
                </Tooltip>
              ) : null}
              {page ? <span className="app-filter-summary">Знайдено: {countFormat.format(page.totalItems)}</span> : null}
              <Paginator
                page={state.page}
                pageSize={state.pageSize}
                totalPages={page?.totalPages}
                isLoading={requests.isFetching}
                onPageChange={(next) => update({ page: next })}
                onPageSizeChange={(size) => update({ pageSize: size })}
                onRefresh={reloadAll}
              />
            </>
          }
        >
          <DateRangeFilter
            hideLabel
            className="app-filter-range"
            from={state.from}
            to={state.to}
            onChange={(range) => {
              flushSearch()
              update(range)
            }}
          />
        </FilterBar>

        <ListPageBody>
          <DataTable
            ariaLabel="Заявки на послуги"
            columns={columns}
            data={rows}
            getRowId={getRowId}
            isLoading={requests.isLoading}
            isFetching={requests.isFetching}
            minWidth={compact ? 255 : 670}
            height="100%"
            manualSorting
            sorting={sorting}
            onSortingChange={onSortingChange}
            onRowClick={select}
            emptyText={emptyText}
          />
        </ListPageBody>
      </SalesRegister>

      {pickedId && !selected && requests.status !== 'forbidden' && (
        <AppEditorModal opened title="Заявка на послугу" onClose={close}>
          <PageState kind={lookup.status === 'ready' ? 'empty' : lookup.status}
            title={lookup.problem?.status === 404 ? 'Заявку не знайдено' : undefined}
            onRetry={lookup.status === 'error' && lookup.problem?.status !== 404 ? lookup.reload : undefined} />
        </AppEditorModal>
      )}
      {detail && requests.status !== 'forbidden' && (
        <RequestDetailPane
          opened={Boolean(selected)}
          request={detail}
          canChange={canChange}
          canViewOrders={canViewOrders}
          pendingStatus={pending?.id === detail.id ? pending.status : undefined}
          onClose={close}
          onChangeStatus={(row, status) => void changeStatus(row, status)}
        />
      )}
    </ListPage>
  )
}
