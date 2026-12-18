import { Alert, Button, CloseButton, Group, Pagination, Select, Stack, Table, Text, TextInput } from '@mantine/core'
import type { components } from '@polivalko/shared/api/schema'
import { createSearchIndex, ukCompare, type SearchField } from '@polivalko/shared/lib/searchEngine'
import { IconArrowLeft, IconArrowsExchange, IconArrowsSort, IconBuildingStore, IconFileCheck, IconFilterOff, IconHistory, IconLink, IconSearch } from '@tabler/icons-react'
import { AppEditorModal } from '@/shared/ui/AppEditorModal'
import { MetricLabel } from '@/shared/ui/MetricCard'
import { PartnerDetailLink } from '@/shared/ui/DocumentLink'
import { TableChip } from '@/shared/ui/TableChip'
import './balances.css'
import { Link, useSearchParams } from 'react-router-dom'
import { useCallback, useDeferredValue, useMemo, useState } from 'react'
import { usePermissions } from '@/features/auth'
import { PermissionKeys } from '@/shared/auth/permissionKeys'
import { smartOptionsFilter } from '@/shared/lib/smartSelect'
import { useDebouncedSearch } from '@/shared/lib/useDebouncedSearch'
import { withCsrf } from '@/shared/api/csrf'
import { PageHeader } from '@/shared/ui/PageHeader'
import { PageState } from '@/shared/ui/PageState'
import { Grid } from './RegisterTable'
import { OpeningConfirmation } from './PartnerOpenings'
import { compareDirectional, parseDecimalValue } from './lib/accountingSearch'
import { partnerRole, roleOptions } from './lib/partnerNames'
import { isInteractiveClick, useRowNavigate } from './lib/rowNav'
import { problemMessage } from '@/shared/api/problem'
import { money, read, save, useRegister, type Balance, type Report, type Page, type Partner, type Ref } from './api'

const columns = ['Контрагент', 'Аналітичний рахунок', 'На початок', 'Надходження', 'Видаток', 'Залишок', 'Розбіжність']
const amounts = ['opening', 'incoming', 'outgoing', 'closing', 'difference'] as const
const reportTime = new Intl.DateTimeFormat('uk-UA', { dateStyle: 'medium', timeStyle: 'short', timeZone: 'Europe/Kyiv' })
const reportDay = new Intl.DateTimeFormat('uk-UA', { dateStyle: 'medium', timeZone: 'Europe/Kyiv' })

function reportLabel(report: Report) {
  const raw = report.capturedAt || report.day
  if (!raw) return report.sourceId
  const date = new Date(raw)
  if (Number.isNaN(date.getTime())) return raw
  return (raw.includes('T') ? reportTime : reportDay).format(date)
}

// DNTrade puts same-named partners under one heading, so such rows are linked one by one.
const rowLevel = (r: Balance) => r.rowLinked || (!r.linkedPartner && r.candidateCount > 1)

const zero = (value: string | null) => value != null && /^[-+]?0([.]0+)?$/.test(value)

function Difference({ value }: { value: string | null }) {
  const label = money(value)
  return value !== null && !zero(value) ? <TableChip tone="warning" value={label} title="Є розбіжність" /> : label
}

function Amounts({ row }: { row: Balance }) {
  return amounts.map((k, i) => (
    <Table.Td key={k} data-label={columns[i + 2]} className="register-money">
      {k === 'difference'
        ? <Difference value={row[k]} />
        : (row.sourceAmounts[i]?.split('\n').map((line, n) => <div key={n}>{line}</div>) ?? '—')}
    </Table.Td>
  ))
}

export function Balances() {
  const [params, setParams] = useSearchParams()
  const history =
    params.get('view') === 'reports' ||
    (!params.has('view') && ['report', 'position', 'mode', 'role'].some((k) => params.has(k)))
  return (
    <Stack gap="sm" className="ledger-workspace balance-workspace">
      <PageHeader
        title="Взаєморозрахунки"
        actions={
          history ? (
            <Button
              radius="xl"
              variant="default"
              leftSection={<IconArrowLeft size={16} />}
              onClick={() => setParams({ view: 'current' }, { replace: true })}
            >
              Поточні борги
            </Button>
          ) : (
            <Button
              radius="xl"
              variant="default"
              leftSection={<IconHistory size={16} />}
              onClick={() => setParams({ view: 'reports' }, { replace: true })}
            >
              Звірка перенесення
            </Button>
          )
        }
      />
      {history ? <BalanceReports /> : <CurrentBalances />}
    </Stack>
  )
}

const currentBalanceSortOptions = [
  { value: 'partner_asc', label: 'Контрагент (А → Я)' },
  { value: 'partner_desc', label: 'Контрагент (Я → А)' },
  { value: 'receivable_desc', label: 'До отримання: більше → менше' },
  { value: 'payable_desc', label: 'До сплати: більше → менше' },
  { value: 'org_asc', label: 'Організація (А → Я)' },
]
const validCurrentBalanceSorts = new Set(currentBalanceSortOptions.map((o) => o.value))

function CurrentBalances() {
  const [params, setParams] = useSearchParams()
  const { openPartner } = useRowNavigate()
  const orgs = useRegister<{ organizations: Ref[] }>('references')
  const rawSort = params.get('sort') ?? ''
  const sortValue = validCurrentBalanceSorts.has(rawSort) ? rawSort : 'partner_asc'
  const queryParams = new URLSearchParams(params)
  queryParams.delete('view')
  if (sortValue !== 'partner_asc') queryParams.set('sort', sortValue)
  else queryParams.delete('sort')
  const query = useRegister<Page<components['schemas']['CurrentPartnerBalance']>>('current-balances?' + queryParams)
  const page = Math.max(1, Number(params.get('page')) || 1)
  const updateFilter = useCallback(
    (key: string, value: string | null) => {
      setParams(
        (prev) => {
          const next = new URLSearchParams(prev)
          next.set('view', 'current')
          if (key !== 'page') next.delete('page')
          if (value) next.set(key, value)
          else next.delete(key)
          return next
        },
        { replace: true },
      )
    },
    [setParams],
  )
  const commitSearch = useCallback(
    (nextQuery: string) => {
      updateFilter('q', nextQuery.trim() || null)
    },
    [updateFilter],
  )
  const searchInput = useDebouncedSearch(params.get('q') ?? '', commitSearch, 300)
  function filter(key: string, value: string | null) {
    if (key !== 'page') searchInput.flush()
    updateFilter(key, value)
  }
  const sortedItems = useMemo(() => {
    const items = query.data?.items ?? []
    if (sortValue === 'partner_asc' || items.length <= 1) return items
    return [...items].sort((a, b) => {
      switch (sortValue) {
        case 'partner_desc':
          return compareDirectional(a.partner, b.partner, 'desc') || ukCompare(a.organization, b.organization)
        case 'receivable_desc':
          return compareDirectional(parseDecimalValue(a.receivable), parseDecimalValue(b.receivable), 'desc') || ukCompare(a.partner, b.partner)
        case 'payable_desc':
          return compareDirectional(parseDecimalValue(a.payable), parseDecimalValue(b.payable), 'desc') || ukCompare(a.partner, b.partner)
        case 'org_asc':
          return compareDirectional(a.organization, b.organization, 'asc') || ukCompare(a.partner, b.partner)
        default:
          return 0
      }
    })
  }, [query.data?.items, sortValue])
  const hasFilters = Boolean(searchInput.text.trim() || params.has('q') || params.has('org') || params.has('direction') || sortValue !== 'partner_asc')
  return (
    <section className="ledger-card balance-list" aria-label="Борги за контрагентами">
      <Group align="end" className="ledger-filters">
        <TextInput
          label="Контрагент"
          leftSection={<IconSearch size={16} />}
          rightSection={
            searchInput.text ? (
              <CloseButton size="sm" aria-label="Очистити пошук" onClick={searchInput.clear} />
            ) : undefined
          }
          placeholder="Назва або код"
          maxLength={160}
          value={searchInput.text}
          onChange={(e) => searchInput.changeText(e.currentTarget.value)}
          onKeyDown={(e) => {
            if (e.key === 'Enter') searchInput.flush()
          }}
        />
        <Select
          label="Організація"
          placeholder="Усі"
          clearable
          searchable
          filter={smartOptionsFilter}
          data={[...(orgs.data?.organizations ?? [])].sort((a, b) => ukCompare(a.title, b.title)).map((o) => ({ value: o.id, label: o.title }))}
          value={params.get('org')}
          onChange={(v) => filter('org', v)}
        />
        <Select
          label="Напрям боргу"
          placeholder="Обидва"
          clearable
          data={[
            { value: 'receivable', label: 'До отримання' },
            { value: 'payable', label: 'До сплати' },
          ]}
          value={params.get('direction')}
          onChange={(v) => filter('direction', v)}
        />
        <Select
          label="Сортування"
          w={230}
          leftSection={<IconArrowsSort size={15} />}
          allowDeselect={false}
          data={currentBalanceSortOptions}
          value={sortValue}
          onChange={(v) => filter('sort', !v || v === 'partner_asc' ? null : v)}
        />
        {hasFilters && (
          <Button
            variant="subtle"
            size="sm"
            leftSection={<IconFilterOff size={15} />}
            onClick={() => {
              searchInput.clear()
              setParams({ view: 'current' }, { replace: true })
            }}
          >
            Скинути
          </Button>
        )}
        {query.data && query.status !== 'forbidden' && (
          <span className="app-filter-summary">
            Позицій · {query.data.total.toLocaleString('uk-UA')}
          </span>
        )}
      </Group>
      {query.data && query.status === 'error' && (
          <Alert color="orange" role="alert" title="Не вдалося оновити борги">
            Показано дані попереднього завантаження.{' '}
            <Button variant="default" size="xs" onClick={query.reload}>Повторити</Button>
          </Alert>
        )}
        {query.data && query.status !== 'forbidden' ? (
          query.data.total > 0 ? (
            <>
              {query.data.total > 50 && (
                <div className="app-table-bottom-pager" style={{ borderTop: 0, borderBottom: '1px solid var(--app-line)' }}>
                  <Pagination
                    size="sm"
                    value={page}
                    total={Math.ceil(query.data.total / 50)}
                    onChange={(p) => filter('page', p > 1 ? String(p) : null)}
                  />
                </div>
              )}
              <Grid columns={['Контрагент', 'Організація', 'До отримання', 'До сплати']}>
                {sortedItems.map((r) => (
                  <Table.Tr
                    key={[r.partnerId, r.orgId, r.currency].join(':')}
                    className="app-row-clickable"
                    onClick={(e) => {
                      if (isInteractiveClick(e)) return
                      openPartner(r.partnerId, 'balances')
                    }}
                  >
                    <Table.Td>
                      <PartnerDetailLink id={r.partnerId} section="balances">{r.partner}</PartnerDetailLink>
                    </Table.Td>
                    <Table.Td data-label="Організація">{r.organization}</Table.Td>
                    <Table.Td data-label="До отримання" className="register-money">{money(r.receivable, r.currency)}</Table.Td>
                    <Table.Td data-label="До сплати" className="register-money">{money(r.payable, r.currency)}</Table.Td>
                  </Table.Tr>
                ))}
              </Grid>
              {query.data.total > 50 && (
                <div className="app-table-bottom-pager">
                  <Pagination
                    size="sm"
                    value={page}
                    total={Math.ceil(query.data.total / 50)}
                    onChange={(p) => filter('page', p > 1 ? String(p) : null)}
                  />
                </div>
              )}
            </>
          ) : (
            <PageState
              kind="empty"
              title="Відкритих боргів за цими умовами немає"
              description="Початковий борг з’являється після підтвердження рядка у звірці перенесення."
            />
          )
        ) : (
          <PageState kind={query.status === 'ready' ? 'empty' : query.status} onRetry={query.reload} />
        )}
    </section>
  )
}

const reportSortOptions = [
  { value: 'position_asc', label: 'Порядок у звіті' },
  { value: 'partner_asc', label: 'Контрагент (А → Я)' },
  { value: 'partner_desc', label: 'Контрагент (Я → А)' },
  { value: 'closing_desc', label: 'Залишок: більші спочатку' },
  { value: 'closing_asc', label: 'Залишок: менші спочатку' },
  { value: 'difference_desc', label: 'Розбіжність: більші спочатку' },
]
const validReportSorts = new Set(reportSortOptions.map((o) => o.value))

function BalanceReports() {
  const [params, setParams] = useSearchParams()
  const { openPartner } = useRowNavigate()
  const [linking, setLinking] = useState<Balance | null>(null)
  const [confirming, setConfirming] = useState<Balance | null>(null)
  const { can } = usePermissions()
  const reports = useRegister<Report[]>('balance-reports')
  const id = params.get('report') || reports.data?.[0]?.id
  const report = reports.data?.find((r) => r.id === id)
  const data = useRegister<Balance[]>('balance-reports/' + id, Boolean(id))
  const updateReportParam = useCallback(
    (k: string, v: string) => {
      setParams(
        (prev) => {
          const next = new URLSearchParams(prev)
          next.set('view', 'reports')
          if (k !== 'position') next.delete('position')
          if (v) next.set(k, v)
          else next.delete(k)
          return next
        },
        { replace: true },
      )
    },
    [setParams],
  )
  const commitSearch = useCallback(
    (nextQuery: string) => {
      updateReportParam('q', nextQuery.trim())
    },
    [updateReportParam],
  )
  const searchInput = useDebouncedSearch(params.get('q') ?? '', commitSearch, 300)
  function change(k: string, v: string) {
    searchInput.flush()
    updateReportParam(k, v)
  }
  const term = useDeferredValue(searchInput.text.trim())
  const mode = params.get('mode') || 'all'
  const role = params.get('role') || ''
  const rawSort = params.get('sort') ?? ''
  const sortValue = validReportSorts.has(rawSort) ? rawSort : 'position_asc'
  const [linkingAll, setLinkingAll] = useState(false)
  const position = params.get('position')
  const eligible = useCallback(
    (r: Balance) =>
      !!report?.day &&
      (!report.openingReportId || report.openingReportId === id) &&
      !!r.linkedPartner &&
      !r.openingId &&
      zero(r.difference) &&
      r.closing != null &&
      !zero(r.closing) &&
      r.sourceAmounts.every((v) => v != null && !v.trim().includes('\n')),
    [id, report],
  )
  const balanceSearchIndex = useMemo(
    () =>
      createSearchIndex<Balance>(data.data ?? [], [
        { name: 'partnerName', weight: 10, value: (r) => r.partnerName },
        { name: 'partnerTitle', weight: 10, value: (r) => r.partnerTitle },
        { name: 'account', weight: 7, value: (r) => r.account },
        {
          name: 'sourceId',
          weight: 6,
          isCode: true,
          value: (r) => (r as Balance & { sourceId?: string | null }).sourceId ?? String(r.position),
        },
        {
          name: 'note',
          weight: 5,
          value: (r) => (r as Balance & { note?: string | null }).note,
        },
        { name: 'category', weight: 4, value: (r) => r.partnerCategory },
      ] satisfies readonly SearchField<Balance>[]),
    [data.data],
  )
  const selected = useMemo(() => {
    if (!data.data) return undefined
    const base = data.data.filter(
      (r) =>
        !r.footer &&
        (!position || String(r.position) === position) &&
        (!role || partnerRole(r.partnerCategory) === role) &&
        (mode === 'all' ||
          (mode === 'unavailable' && r.difference === null) ||
          (mode === 'difference' && r.difference !== null && !zero(r.difference)) ||
          (mode === 'unlinked' && !r.linkedPartner) ||
          (mode === 'ambiguous' && !r.linkedPartner && r.candidateCount > 1) ||
          (mode === 'ready' && eligible(r)) ||
          (mode === 'confirmed' && !!r.openingId)),
    )
    const matched = term
      ? (() => {
          const allowed = new Set(base)
          return balanceSearchIndex
            .search(term, { tieBreaker: (a, b) => a.position - b.position })
            .filter((m) => allowed.has(m.item))
            .map((m) => m.item)
        })()
      : base
    if (sortValue === 'position_asc') return matched
    return [...matched].sort((a, b) => {
      switch (sortValue) {
        case 'partner_asc':
          return compareDirectional(a.partnerName || a.partnerTitle, b.partnerName || b.partnerTitle, 'asc') || a.position - b.position
        case 'partner_desc':
          return compareDirectional(a.partnerName || a.partnerTitle, b.partnerName || b.partnerTitle, 'desc') || a.position - b.position
        case 'closing_desc':
          return compareDirectional(parseDecimalValue(a.closing), parseDecimalValue(b.closing), 'desc') || a.position - b.position
        case 'closing_asc':
          return compareDirectional(parseDecimalValue(a.closing), parseDecimalValue(b.closing), 'asc') || a.position - b.position
        case 'difference_desc': {
          const da = parseDecimalValue(a.difference)
          const db = parseDecimalValue(b.difference)
          return compareDirectional(da == null ? null : Math.abs(da), db == null ? null : Math.abs(db), 'desc') || a.position - b.position
        }
        default:
          return a.position - b.position
      }
    })
  }, [balanceSearchIndex, data.data, eligible, mode, position, role, sortValue, term])
  const footer = useMemo(() => data.data?.find((r) => r.footer), [data.data])
  const linkable = useMemo(
    () =>
      new Set(
        (data.data ?? []).filter((r) => !r.footer && !r.linkedPartner && r.candidateCount === 1).map((r) => r.headingPosition),
      ).size,
    [data.data],
  )
  const hasFilters = Boolean(term || params.get('q') || role || mode !== 'all' || position || sortValue !== 'position_asc')
  return (
    <Stack gap="sm">
      {reports.data && reports.data.length > 0 && (
        <Group align="end" className="ledger-card ledger-filters">
          <Select
            label="Звіт на дату"
            searchable
            filter={smartOptionsFilter}
            allowDeselect={false}
            value={id}
            data={reports.data.map((r) => ({ value: r.id, label: reportLabel(r) }))}
            renderOption={({ option }) => (
              <span className="balance-report-option">
                {option.label}
                <small>{reports.data?.find((r) => r.id === option.value)?.sourceId}</small>
              </span>
            )}
            title={report?.sourceId}
            onChange={(v) => change('report', v || '')}
          />
          <TextInput
            label="Контрагент або рахунок"
            leftSection={<IconSearch size={16} />}
            rightSection={
              searchInput.text ? (
                <CloseButton size="sm" aria-label="Очистити пошук" onClick={searchInput.clear} />
              ) : undefined
            }
            value={searchInput.text}
            placeholder="Назва, рахунок або номер рядка"
            onChange={(e) => searchInput.changeText(e.currentTarget.value)}
            onKeyDown={(e) => {
              if (e.key === 'Enter') searchInput.flush()
            }}
          />
          <Select
            label="Роль"
            placeholder="Усі"
            clearable
            value={role || null}
            data={roleOptions}
            onChange={(v) => change('role', v || '')}
          />
          <Select
            label="Звірка"
            allowDeselect={false}
            value={mode}
            onChange={(v) => change('mode', v || 'all')}
            data={[
              { value: 'all', label: 'Усі рядки' },
              { value: 'difference', label: 'Є розбіжність' },
              { value: 'unavailable', label: 'Сума або валюта невідома' },
              { value: 'unlinked', label: 'Потрібна прив’язка' },
              { value: 'ambiguous', label: 'Кілька контрагентів з однаковою назвою' },
              { value: 'ready', label: 'Готові до підтвердження боргу' },
              { value: 'confirmed', label: 'Борг підтверджено' },
            ]}
          />
          <Select
            label="Сортування"
            w={225}
            leftSection={<IconArrowsSort size={15} />}
            allowDeselect={false}
            value={sortValue}
            data={reportSortOptions}
            onChange={(v) => change('sort', !v || v === 'position_asc' ? '' : v)}
          />
          {hasFilters && (
            <Button
              variant="subtle"
              size="sm"
              leftSection={<IconFilterOff size={15} />}
              onClick={() => {
                searchInput.clear()
                const next = new URLSearchParams({ view: 'reports' })
                if (id) next.set('report', id)
                setParams(next, { replace: true })
              }}
            >
              Скинути
            </Button>
          )}
        </Group>
      )}
      {reports.data?.length === 0 ? (
        <PageState kind="empty" title="Звітів про залишки ще немає" />
      ) : !selected ? (
        <PageState
          kind={
            reports.status === 'error' || reports.status === 'forbidden'
              ? reports.status
              : data.status === 'ready'
                ? 'empty'
                : data.status
          }
          onRetry={() => {
            reports.reload()
            data.reload()
          }}
        />
      ) : (
        <>
          {footer && (
            <section className="ledger-card balance-summary">
              <header className="ledger-card-head"><h2><MetricLabel icon={IconArrowsExchange}>Підсумок усього звіту</MetricLabel></h2></header>
              <dl>{amounts.map((key, index) => (
                <div key={key}><dt>{columns[index + 2]}</dt>
                  <dd>{key === 'difference'
                    ? <Difference value={footer.difference} />
                    : (footer.sourceAmounts[index] || '—').split('\n').map((line, i) => <span key={i}>{line}</span>)}</dd>
                </div>
              ))}</dl>
            </section>
          )}
          {report?.openingReportId && (
            <Text size="sm">
              {report.openingReportId === id ? (
                'Цей звіт використовується для початкових боргів.'
              ) : (
                <Link to={'/finance/balances?report=' + report.openingReportId}>
                  Перейти до звіту, вибраного для початкових боргів
                </Link>
              )}
            </Text>
          )}
          <section className="ledger-card balance-list">
            <header className="ledger-card-head">
              <h2><MetricLabel icon={IconFileCheck}>Рядки звіту</MetricLabel></h2>
              <Group gap="xs"><TableChip value={`Рядків · ${selected.length}`} />
              {linkable > 0 && can(PermissionKeys.Accounting.Edit) && (
                <Button size="compact-sm" leftSection={<IconLink size={14} />} onClick={() => setLinkingAll(true)}>
                  Прив’язати єдині збіги · {linkable}
                </Button>
              )}
              {position && (
                <Button size="compact-xs" variant="subtle" onClick={() => change('position', '')}>
                  Показати весь звіт
                </Button>
              )}
              </Group>
            </header>
            {selected.length ? (
              <Grid columns={columns}>
                {selected.map((r) => (
                  <Table.Tr
                    key={r.position}
                    className={r.linkedPartner ? 'app-row-clickable' : undefined}
                    onClick={
                      r.linkedPartner
                        ? (e) => {
                            if (isInteractiveClick(e)) return
                            openPartner(r.linkedPartner!, 'balances')
                          }
                        : undefined
                    }
                  >
                    <Table.Td>
                      {r.linkedPartner ? (
                        <PartnerDetailLink id={r.linkedPartner} section="balances">{r.partnerName || r.partnerTitle}</PartnerDetailLink>
                      ) : (
                        r.partnerName || r.partnerTitle || 'Без назви'
                      )}
                      <div className="balance-row-actions">
                        {!r.linkedPartner && (
                          <TableChip tone={r.candidateCount === 1 ? 'neutral' : 'warning'} value={r.candidateCount === 1
                              ? 'Один збіг у довіднику'
                              : r.candidateCount > 1
                                ? `Збігів за назвою: ${r.candidateCount}`
                                : 'Без зв’язку з довідником'} />
                        )}
                        {r.headingPosition && can(PermissionKeys.Accounting.Edit) && (rowLevel(r) ? !r.openingId : !r.headingConfirmed) && (
                          <Button size="compact-xs" onClick={() => setLinking(r)}>
                            {rowLevel(r)
                              ? r.rowLinked ? 'Змінити прив’язку рядка' : 'Прив’язати рядок'
                              : r.linkedPartner ? 'Змінити прив’язку' : 'Прив’язати'}
                          </Button>
                        )}
                        {r.openingId && (
                          <TableChip tone="success" value="Початковий борг підтверджено" />
                        )}
                        {eligible(r) && can(PermissionKeys.Accounting.BalanceOpening) && (
                          <Button size="compact-xs" onClick={() => setConfirming(r)}>
                            Підтвердити борг
                          </Button>
                        )}
                      </div>
                    </Table.Td>
                    <Table.Td data-label="Аналітичний рахунок">{r.account || '—'}</Table.Td>
                    <Amounts row={r} />
                  </Table.Tr>
                ))}
              </Grid>
            ) : (
              <PageState kind="empty" title="Рядків за цими умовами немає" />
            )}
            <details className="balance-explanation"><summary>Як визначається розбіжність</summary>
              Для рядків у гривнях порівнюємо залишок зі звіту з розрахунком «на початок + видаток − надходження». Суми відображено у валютах джерела.
            </details>
          </section>
        </>
      )}
      {confirming && report && (
        <OpeningConfirmation
          row={confirming}
          report={report}
          close={() => setConfirming(null)}
          saved={() => {
            setConfirming(null)
            reports.reload()
            data.reload()
          }}
        />
      )}
      {id && linkingAll && (
        <LinkCandidates
          report={id}
          count={linkable}
          close={() => setLinkingAll(false)}
          saved={() => {
            setLinkingAll(false)
            data.reload()
          }}
        />
      )}
      {id && linking && (
        <LinkPartner
          report={id}
          row={linking}
          close={() => setLinking(null)}
          saved={() => {
            setLinking(null)
            data.reload()
          }}
        />
      )}
    </Stack>
  )
}

function LinkCandidates({ report, count, close, saved }: {
  report: string
  count: number
  close: () => void
  saved: () => void
}) {
  const [dialog, setDialog] = useState<'open' | 'closed' | 'saved'>('open')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  async function confirm() {
    if (busy) return
    setBusy(true)
    setError('')
    try {
      const result = await save('balance-reports/' + report + '/partner-links', {})
      if (result.response.ok) setDialog('saved')
      else setError(problemMessage(result.error, 'Не вдалося прив’язати контрагентів.'))
    } catch {
      setError('Немає зв’язку із сервером.')
    } finally {
      setBusy(false)
    }
  }
  return (
    <AppEditorModal opened={dialog === 'open'} className="ledger-editor balance-editor"
      onClose={() => { if (!busy) setDialog('closed') }} onExitTransitionEnd={dialog === 'saved' ? saved : close}
      title={<MetricLabel icon={IconLink}>Прив’язати єдині збіги</MetricLabel>}
      footer={<Group gap="xs">
        <Button variant="default" disabled={busy} onClick={() => setDialog('closed')}>Скасувати</Button>
        <Button loading={busy} onClick={confirm}>Прив’язати · {count}</Button>
      </Group>}>
      <section className="ledger-form-block">
        <Text size="sm">
          Кожен контрагент цього звіту, чия назва збігається рівно з однією карткою довідника, буде прив’язаний до неї.
          Рядки з кількома збігами або без збігу залишаться для ручної прив’язки.
        </Text>
        <Text size="sm" c="dimmed">Прив’язку можна змінити, доки за нею не підтверджено початковий борг.</Text>
        {error && <Alert color="red" role="alert">{error}</Alert>}
      </section>
    </AppEditorModal>
  )
}

function LinkPartner({
  report,
  row,
  close,
  saved,
}: {
  report: string
  row: Balance
  close: () => void
  saved: () => void
}) {
  const [dialog, setDialog] = useState<'open' | 'closed' | 'saved'>('open')
  const [committedTerm, setCommittedTerm] = useState(row.partnerTitle || '')
  const [choice, setChoice] = useState<string | null>(row.linkedPartner || row.candidate)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const searchInput = useDebouncedSearch(committedTerm, setCommittedTerm, 250)
  const query = useRegister<Page<Partner>>('partners?q=' + encodeURIComponent(committedTerm.trim()))
  const single = rowLevel(row)
  async function confirm() {
    if (!choice || busy) return
    setBusy(true)
    try {
      const result = await withCsrf((headers) =>
        read<string>(single
          ? 'balance-reports/' + report + '/rows/' + row.position + '/partner'
          : 'balance-reports/' + report + '/partner', {
          method: 'PUT',
          headers: { ...headers, 'Content-Type': 'application/json' },
          body: JSON.stringify(single
            ? { partnerId: choice, previous: row.rowLinked ? row.linkedPartner : null }
            : { headingPosition: row.headingPosition, partnerId: choice, previous: row.linkedPartner }),
        }),
      )
      if (result.response.ok) setDialog('saved')
      else
        setError(
          result.response.status === 409
            ? 'Прив’язку вже змінили. Оновіть сторінку.'
            : 'Не вдалося зберегти прив’язку.',
        )
    } catch {
      setError('Немає зв’язку із сервером.')
    } finally {
      setBusy(false)
    }
  }
  return (
    <AppEditorModal opened={dialog === 'open'} className="ledger-editor balance-editor"
      onClose={() => { if (!busy) setDialog('closed') }} onExitTransitionEnd={dialog === 'saved' ? saved : close}
      title={<MetricLabel icon={IconLink}>Прив’язка до контрагента</MetricLabel>}
      footer={<Group gap="xs">
        <Button variant="default" disabled={busy} onClick={() => setDialog('closed')}>Скасувати</Button>
        <Button disabled={!choice} loading={busy} onClick={confirm}>Зберегти прив’язку</Button>
      </Group>}>
      <section className="ledger-form-block">
        <MetricLabel icon={IconBuildingStore}>{row.partnerName || row.partnerTitle || 'Без назви'}</MetricLabel>
        {single && (
          <Text size="sm" c="dimmed">
            Лише цей рядок: {row.account || '—'} · надходження {row.sourceAmounts[1] ?? '—'} · видаток {row.sourceAmounts[2] ?? '—'}
            {' '}· залишок {row.sourceAmounts[3] ?? '—'}. Решта рядків цього контрагента у звіті не зміниться.
          </Text>
        )}
        <TextInput
          label="Пошук у довіднику"
          leftSection={<IconSearch size={16} />}
          rightSection={
            searchInput.text ? (
              <CloseButton
                size="sm"
                aria-label="Очистити пошук"
                onClick={() => {
                  searchInput.clear()
                  setChoice(null)
                }}
              />
            ) : undefined
          }
          value={searchInput.text}
          onChange={(e) => {
            searchInput.changeText(e.currentTarget.value)
            setChoice(null)
          }}
          onKeyDown={(e) => {
            if (e.key === 'Enter') searchInput.flush()
          }}
        />
        <Select
          label="Контрагент і код"
          searchable
          filter={smartOptionsFilter}
          value={choice}
          onChange={setChoice}
          data={(query.data?.items ?? []).map((p) => ({
            value: p.id,
            label: [p.title, p.note, p.category, p.sourceId].filter(Boolean).join(' · '),
          }))}
        />
        {error && <Alert color="red">{error}</Alert>}
        {query.status === 'error' && <Button variant="default" onClick={query.reload}>Повторити пошук</Button>}
      </section>
    </AppEditorModal>
  )
}
