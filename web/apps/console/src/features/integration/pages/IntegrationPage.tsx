import { ActionIcon, Button, CloseButton, Select, TextInput, Tooltip } from '@mantine/core'
import { IconFilterOff, IconRefresh, IconSearch } from '@tabler/icons-react'
import { useCallback, useMemo, useState } from 'react'
import { searchRecords } from '@polivalko/shared/lib/searchEngine'
import { usePermissions } from '@/features/auth'
import { withCsrf } from '@/shared/api/csrf'
import { problemMessage } from '@/shared/api/problem'
import { useApiQuery } from '@/shared/api/useApiQuery'
import { PermissionKeys } from '@/shared/auth/permissionKeys'
import { notifySummaryStale } from '@/shared/lib/events'
import { smartOptionsFilter } from '@/shared/lib/smartSelect'
import { DataTable } from '@/shared/ui/data-table/DataTable'
import { FilterBar } from '@/shared/ui/FilterBar'
import { ListPage, ListPageBody } from '@/shared/ui/ListPage'
import { notifyError, notifySuccess } from '@/shared/ui/notify'
import { PageHeader } from '@/shared/ui/PageHeader'
import { ScreenTabs, type ScreenTab } from '@/shared/ui/ScreenTabs'
import { getIntegrationStatus, getNovaPoshta, getOutbox, getRuns, retryOutbox, runJob, type OutboxMessage, type SyncJob, type SyncRun, type SyncRunStatus } from '../api/integrationApi'
import { useDetailModal } from '../components/DetailModal'
import { IntegrationSummary } from '../components/IntegrationSummary'
import { JobDetailPane, type RunRequest } from '../components/JobDetailPane'
import { jobsColumns } from '../components/jobsColumns'
import { ListError } from '../components/ListError'
import { outboxColumns } from '../components/outboxColumns'
import { runsColumns } from '../components/runsColumns'
import { messageTypeLabel, runStatusLabel } from '../lib/labels'
import { useIntegrationState, type IntegrationTab } from '../lib/useIntegrationState'
import '@/shared/ui/split/split.css'
import './integration.css'

const jobRowId = (row: SyncJob) => row.job
const runRowId = (row: SyncRun) => row.id
const outboxRowId = (row: OutboxMessage) => row.id

const JOB_COLUMNS = jobsColumns()

const RUN_STATUS_OPTIONS: { value: SyncRunStatus; label: string }[] = (
  Object.entries(runStatusLabel) as [SyncRunStatus, string][]
).map(([value, label]) => ({ value, label }))

const OUTBOX_STATUS_OPTIONS = [
  { value: 'failed', label: 'Не виконано' },
  { value: 'retrying', label: 'Повтор за розкладом' },
]

const NO_CONNECTION = "Немає зв'язку з сервером."

export function IntegrationPage() {
  const { can } = usePermissions()
  const canRun = can(PermissionKeys.Integration.RunJobs)
  const canManageOutbox = can(PermissionKeys.Integration.ManageOutbox)
  const { tab, selectedJob, runJob: runJobFilter, setTab, selectJob, setRunJob } = useIntegrationState(canManageOutbox)
  const detail = useDetailModal()

  const status = useApiQuery('integration-status', () => getIntegrationStatus())
  const runs = useApiQuery(`integration-runs:${runJobFilter}`, () => getRuns(runJobFilter || undefined), { enabled: tab === 'runs', keepPrevious: true })
  const outbox = useApiQuery('integration-outbox', () => getOutbox(), { enabled: canManageOutbox })
  const np = useApiQuery('integration-novaposhta', () => getNovaPoshta())
  const reloadStatus = status.reload
  const reloadOutbox = outbox.reload

  const [requests, setRequests] = useState<Record<string, RunRequest>>({})
  const [retrying, setRetrying] = useState<string | null>(null)
  const [refreshKey, setRefreshKey] = useState(0)
  const [runsSearch, setRunsSearch] = useState('')
  const [runsStatusFilter, setRunsStatusFilter] = useState<string | null>(null)
  const [outboxSearch, setOutboxSearch] = useState('')
  const [outboxStatusFilter, setOutboxStatusFilter] = useState<string | null>(null)

  const jobs = useMemo(() => {
    const data = status.data
    if (!data) return []
    if (data.navkoloMode !== 'Disabled') return data.jobs
    return data.jobs.filter(({ job }) => job !== 'navkolo.price-stock' && job !== 'navkolo.catalog')
  }, [status.data])
  const titles = useMemo(() => new Map(status.data?.jobs.map((item) => [item.job, item.title])), [status.data])
  const selected = jobs.find((item) => item.job === selectedJob) ?? jobs[0] ?? null
  const selectedId = selected?.job ?? null
  const rowClassName = useCallback((row: SyncJob) => (row.job === selectedId ? 'app-split-row-active' : undefined), [selectedId])
  const pickJob = useCallback((row: SyncJob) => selectJob(row.job), [selectJob])

  const run = useCallback(
    async (name: string) => {
      setRequests((current) => ({ ...current, [name]: { busy: true } }))
      let next: RunRequest
      try {
        const result = await withCsrf((headers) => runJob(headers, name))
        next = result.response.ok ? { accepted: true } : { error: problemMessage(result.error, 'Завдання не запущено.') }
        if (result.response.ok) reloadStatus()
      } catch {
        next = { error: NO_CONNECTION }
      }
      setRequests((current) => ({ ...current, [name]: next }))
    },
    [reloadStatus],
  )

  const retry = useCallback(
    async (message: OutboxMessage) => {
      setRetrying(message.id)
      const label = messageTypeLabel[message.type] ?? message.type
      try {
        const result = await withCsrf((headers) => retryOutbox(headers, message.id))
        if (result.response.ok) {
          notifySuccess(`«${label}» знову в черзі. Фонова служба виконає операцію протягом хвилини.`)
          reloadOutbox()
          reloadStatus()
          notifySummaryStale()
        } else {
          notifyError(problemMessage(result.error, 'Операцію не повторено.'))
        }
      } catch {
        notifyError(NO_CONNECTION)
      }
      setRetrying(null)
    },
    [reloadOutbox, reloadStatus],
  )

  const runColumns = useMemo(() => runsColumns({ titles, onExpand: detail.show }), [titles, detail.show])
  const messageColumns = useMemo(() => outboxColumns({ busy: retrying, onRetry: (message) => void retry(message), onExpand: detail.show }), [retrying, retry, detail.show])
  const openOutbox = useCallback(() => setTab('outbox'), [setTab])

  function refresh() {
    status.reload()
    if (tab === 'jobs') {
      setRequests({})
      setRefreshKey((value) => value + 1)
      np.reload()
    } else if (tab === 'runs') runs.reload()
    else outbox.reload()
  }

  const refreshing = status.isFetching || (tab === 'runs' ? runs.isFetching : tab === 'outbox' ? outbox.isFetching : np.isFetching)

  const failedOutbox = (outbox.data ?? []).some((message) => message.status === 'failed')
  const tabs: ScreenTab<IntegrationTab>[] = [
    { value: 'jobs', label: 'Фонові завдання', count: status.data ? jobs.length : null, hot: jobs.some((item) => item.consecutiveFailures > 0) },
    { value: 'runs', label: 'Журнал запусків' },
    ...(canManageOutbox ? [{ value: 'outbox' as const, label: 'Черга операцій', count: outbox.data ? outbox.data.length : null, hot: failedOutbox }] : []),
  ]

  const jobOptions = useMemo(() => {
    const options = jobs.map((item) => ({ value: item.job, label: item.title }))
    if (runJobFilter && !options.some((item) => item.value === runJobFilter)) {
      options.push({ value: runJobFilter, label: titles.get(runJobFilter) ?? runJobFilter })
    }
    return options
  }, [jobs, runJobFilter, titles])

  const statusFailed = status.status === 'error' || status.status === 'forbidden'
  const runsFailed = runs.status === 'error' || runs.status === 'forbidden'
  const outboxFailed = outbox.status === 'error' || outbox.status === 'forbidden'

  const filteredRuns = useMemo(() => {
    if (runsFailed) return []
    const base = runs.data ?? []
    const byStatus = runsStatusFilter ? base.filter((row) => row.status === runsStatusFilter) : base
    if (!runsSearch.trim()) return byStatus
    return searchRecords(byStatus, runsSearch, {
      fields: [
        { name: 'jobTitle', weight: 9, value: (row) => titles.get(row.job) ?? row.job },
        { name: 'jobCode', weight: 8, isCode: true, value: (row) => row.job },
        { name: 'startedBy', weight: 7, value: (row) => row.startedBy },
        { name: 'summary', weight: 6, value: (row) => row.summary },
        { name: 'status', weight: 5, value: (row) => runStatusLabel[row.status] ?? row.status },
        { name: 'errors', weight: 5, value: (row) => row.errors?.map((e) => e.message) },
      ],
    }).map((hit) => hit.item)
  }, [runs.data, runsFailed, runsSearch, runsStatusFilter, titles])

  const filteredOutbox = useMemo(() => {
    if (outboxFailed) return []
    const base = outbox.data ?? []
    const byStatus =
      outboxStatusFilter === 'failed'
        ? base.filter((row) => row.status === 'failed')
        : outboxStatusFilter === 'retrying'
          ? base.filter((row) => row.status !== 'failed')
          : base
    if (!outboxSearch.trim()) return byStatus
    return searchRecords(byStatus, outboxSearch, {
      fields: [
        { name: 'label', weight: 9, value: (row) => messageTypeLabel[row.type] ?? row.type },
        { name: 'type', weight: 8, isCode: true, value: (row) => row.type },
        { name: 'lastError', weight: 7, value: (row) => row.lastError },
        { name: 'id', weight: 6, isCode: true, value: (row) => row.id },
        { name: 'status', weight: 4, value: (row) => (row.status === 'failed' ? 'Не виконано' : 'Повтор за розкладом') },
      ],
    }).map((hit) => hit.item)
  }, [outbox.data, outboxFailed, outboxSearch, outboxStatusFilter])

  const runsFiltered = Boolean(runJobFilter || runsSearch.trim() || runsStatusFilter)
  const outboxFiltered = Boolean(outboxSearch.trim() || outboxStatusFilter)

  return (
    <ListPage>
      <PageHeader
        title="Інтеграції"
        actions={
          <Button size="xs" variant="default" leftSection={<IconRefresh size={16} stroke={1.8} />} loading={refreshing} onClick={refresh}>
            Оновити
          </Button>
        }
      />

      {status.data ? <IntegrationSummary status={status.data} jobs={jobs} onOpenJob={selectJob} onOpenOutbox={canManageOutbox ? openOutbox : undefined} /> : null}

      <ScreenTabs tabs={tabs} value={tab} label="Розділи інтеграцій" onChange={setTab} />

      {tab === 'runs' ? (
        <FilterBar
          label="Фільтр запусків"
          activeCount={(runJobFilter ? 1 : 0) + (runsStatusFilter ? 1 : 0)}
          search={
            <TextInput
              className="app-filter-wide"
              label="Пошук"
              placeholder="Завдання, автор, підсумок або помилка"
              value={runsSearch}
              leftSection={<IconSearch size={16} stroke={1.7} />}
              rightSection={
                runsSearch ? (
                  <CloseButton size="sm" aria-label="Очистити пошук" onClick={() => setRunsSearch('')} />
                ) : null
              }
              autoComplete="off"
              spellCheck={false}
              onChange={(event) => setRunsSearch(event.currentTarget.value)}
            />
          }
          actions={
            runsFiltered ? (
              <Tooltip label="Скинути фільтри">
                <ActionIcon
                  variant="default"
                  aria-label="Скинути фільтри"
                  onClick={() => {
                    setRunsSearch('')
                    setRunsStatusFilter(null)
                    if (runJobFilter) setRunJob(null)
                  }}
                >
                  <IconFilterOff size={17} stroke={1.7} />
                </ActionIcon>
              </Tooltip>
            ) : null
          }
        >
          <Select
            className="integration-job-filter"
            label="Завдання"
            placeholder="Усі"
            searchable
            filter={smartOptionsFilter}
            data={jobOptions}
            value={runJobFilter || null}
            clearable
            onChange={(value) => setRunJob(value)}
          />
          <Select
            label="Результат"
            placeholder="Усі"
            searchable
            filter={smartOptionsFilter}
            data={RUN_STATUS_OPTIONS}
            value={runsStatusFilter}
            clearable
            onChange={setRunsStatusFilter}
          />
        </FilterBar>
      ) : null}

      {tab === 'outbox' && canManageOutbox ? (
        <FilterBar
          label="Фільтр черги операцій"
          activeCount={outboxStatusFilter ? 1 : 0}
          search={
            <TextInput
              className="app-filter-wide"
              label="Пошук"
              placeholder="Тип операції, ID або текст помилки"
              value={outboxSearch}
              leftSection={<IconSearch size={16} stroke={1.7} />}
              rightSection={
                outboxSearch ? (
                  <CloseButton size="sm" aria-label="Очистити пошук" onClick={() => setOutboxSearch('')} />
                ) : null
              }
              autoComplete="off"
              spellCheck={false}
              onChange={(event) => setOutboxSearch(event.currentTarget.value)}
            />
          }
          actions={
            outboxFiltered ? (
              <Tooltip label="Скинути фільтри">
                <ActionIcon
                  variant="default"
                  aria-label="Скинути фільтри"
                  onClick={() => {
                    setOutboxSearch('')
                    setOutboxStatusFilter(null)
                  }}
                >
                  <IconFilterOff size={17} stroke={1.7} />
                </ActionIcon>
              </Tooltip>
            ) : null
          }
        >
          <Select
            label="Стан"
            placeholder="Усі"
            searchable
            filter={smartOptionsFilter}
            data={OUTBOX_STATUS_OPTIONS}
            value={outboxStatusFilter}
            clearable
            onChange={setOutboxStatusFilter}
          />
        </FilterBar>
      ) : null}

      <ListPageBody>
        {tab === 'jobs' ? (
          <div className="app-split-layout">
            <div className="app-split-list">
              <DataTable
                ariaLabel="Фонові завдання"
                columns={JOB_COLUMNS}
                data={statusFailed ? [] : jobs}
                getRowId={jobRowId}
                isLoading={status.isLoading}
                isFetching={status.isFetching}
                minWidth={485}
                height="100%"
                onRowClick={pickJob}
                rowClassName={rowClassName}
                emptyText={statusFailed ? <ListError problem={status.problem} onRetry={status.reload} /> : 'Завдань немає.'}
              />
            </div>
            <JobDetailPane
              job={selected}
              request={selected ? requests[selected.job] : undefined}
              canRun={canRun}
              np={np}
              refreshKey={refreshKey}
              onRun={(name) => void run(name)}
              onExpand={detail.show}
              onOpenRuns={setRunJob}
            />
          </div>
        ) : null}
        {tab === 'runs' ? (
          <DataTable
            ariaLabel="Журнал запусків"
            columns={runColumns}
            data={filteredRuns}
            getRowId={runRowId}
            isLoading={runs.isLoading}
            isFetching={runs.isFetching}
            minWidth={1280}
            height="100%"
            emptyText={
              runsFailed ? (
                <ListError problem={runs.problem} onRetry={runs.reload} />
              ) : runsFiltered ? (
                'За цими фільтрами запусків не знайдено.'
              ) : (
                'Запусків ще не було.'
              )
            }
          />
        ) : null}
        {tab === 'outbox' && canManageOutbox ? (
          <DataTable
            ariaLabel="Черга операцій"
            columns={messageColumns}
            data={filteredOutbox}
            getRowId={outboxRowId}
            isLoading={outbox.isLoading}
            isFetching={outbox.isFetching}
            minWidth={1240}
            height="100%"
            emptyText={
              outboxFailed ? (
                <ListError problem={outbox.problem} onRetry={outbox.reload} />
              ) : outboxFiltered ? (
                'За цими фільтрами операцій не знайдено.'
              ) : (
                'Невдалих і відкладених операцій немає.'
              )
            }
          />
        ) : null}
      </ListPageBody>

      {detail.modal}
    </ListPage>
  )
}
