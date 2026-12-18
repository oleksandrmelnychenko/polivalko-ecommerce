import { Alert, Button, Checkbox, CloseButton, Group, Menu, NumberInput, Select, Stack, Table, Text, TextInput } from '@mantine/core'
import {
  IconArchive,
  IconArrowsSort,
  IconBuilding,
  IconArrowMerge,
  IconChevronDown,
  IconDiscount,
  IconFileDescription,
  IconFilterOff,
  IconPencil,
  IconPhone,
  IconPlus,
  IconSparkles,
  IconScale,
  IconSearch,
  IconTrash,
  IconUser,
  IconUsers,
} from '@tabler/icons-react'
import { lazy, Suspense, useCallback, useDeferredValue, useEffect, useMemo, useState } from 'react'
import { Link, useLocation, useNavigate, useSearchParams } from 'react-router-dom'
import type { components } from '@polivalko/shared/api/schema'
import { createSearchIndex, ukCompare, type SearchField } from '@polivalko/shared/lib/searchEngine'
import { usePermissions } from '@/features/auth'
import { problemMessage } from '@/shared/api/problem'
import { useApiQuery } from '@/shared/api/useApiQuery'
import { PermissionKeys } from '@/shared/auth/permissionKeys'
import { smartOptionsFilter } from '@/shared/lib/smartSelect'
import { useDebouncedSearch } from '@/shared/lib/useDebouncedSearch'
import { useOverlayDocumentTitle } from '@/shared/lib/useDocumentTitle'
import { useRouteModal } from '@/shared/lib/useRouteModal'
import { FilterBar } from '@/shared/ui/FilterBar'
import { MetricLabel } from '@/shared/ui/MetricCard'
import { notifyError } from '@/shared/ui/notify'
import { PageHeader } from '@/shared/ui/PageHeader'
import { PageState } from '@/shared/ui/PageState'
import { AppEditorModal } from '@/shared/ui/AppEditorModal'
import { PartnerDetailLink } from '@/shared/ui/DocumentLink'
import { TableChip } from '@/shared/ui/TableChip'
import { Paginator } from '@/shared/ui/paginator/Paginator'
import { normalizePageSize } from '@/shared/ui/paginator/pageSize'
import { compareDirectional } from './lib/accountingSearch'
import { duplicateKey, partnerRole } from './lib/partnerNames'
import { isInteractiveClick, useRowNavigate } from './lib/rowNav'
import { namesToClean, PARTNER_NAMES_CHANGED, PartnerNameCleanup, PartnerNameEditor } from './PartnerNames'
import { Grid } from './RegisterTable'
import { currencyLabel, money, read, save, useRegister, type Page, type Partner, type PartnerCard } from './api'

const EditRegister = lazy(() => import('./EditRegister').then((m) => ({ default: m.EditRegister })))
const PartnerDocuments = lazy(() => import('./PartnerDocuments').then((m) => ({ default: m.PartnerDocuments })))
const PartnerMergeDialog = lazy(() => import('./PartnerMerges').then((m) => ({ default: m.PartnerMergeDialog })))
const PartnerReconciliation = lazy(() => import('./PartnerReconciliation').then((m) => ({ default: m.PartnerReconciliation })))
const PartnerOffsets = lazy(() => import('./PartnerOffsets').then((m) => ({ default: m.PartnerOffsets })))
const SupplierOffersPanel = lazy(() => import('./SupplierOffersPanel').then((m) => ({ default: m.SupplierOffersPanel })))
const PartnerOpeningList = lazy(() => import('./PartnerOpenings').then((m) => ({ default: m.PartnerOpeningList })))

type DistinctPair = components['schemas']['DistinctPair']
import { PartnerCleanupDialog, type CleanupSelection } from './PartnerCleanupDialog'
import './partners.css'

const directory = '/finance/partners'
const checks = [
  { value: 'cleanup', label: 'Назва потребує впорядкування' },
  { value: 'duplicates', label: 'Можливі дублікати' },
]
const kindLabel = (kind: Partner['kind']) =>
  ({ juridical: 'Юридична особа', individual: 'Фізична особа' })[kind ?? ''] ?? (kind || '—')

const partnerBaseSortOptions = [
  { value: 'title_asc', label: 'Назва (А → Я)' },
  { value: 'title_desc', label: 'Назва (Я → А)' },
  { value: 'category_asc', label: 'Категорія (А → Я)' },
  { value: 'category_desc', label: 'Категорія (Я → А)' },
  { value: 'kind_asc', label: 'Вид (А → Я)' },
  { value: 'kind_desc', label: 'Вид (Я → А)' },
]
const validPartnerSorts = new Set([...partnerBaseSortOptions.map((o) => o.value), 'relevance'])

const DIRECTORY_PAGE_SIZE = 200

async function loadDirectory(archived: boolean, signal?: AbortSignal) {
  const path = 'partners?archived=' + archived + '&pageSize=' + DIRECTORY_PAGE_SIZE
  const first = await read<Page<Partner>>(path, { signal })
  if (!first.data) return { ...first, data: undefined }
  const records = new Map(first.data.items.map((row) => [row.id, row]))
  const batchSize = first.data.items.length || DIRECTORY_PAGE_SIZE
  const pages = Math.ceil(first.data.total / batchSize)
  for (let page = 2; page <= pages; page += 4) {
    const batch = await Promise.all(
      Array.from({ length: Math.min(4, pages - page + 1) }, (_, index) =>
        read<Page<Partner>>(path + '&page=' + (page + index), { signal }),
      ),
    )
    for (const result of batch) {
      if (!result.data) return { ...result, data: undefined }
      for (const row of result.data.items) records.set(row.id, row)
    }
  }
  return { response: first.response, data: [...records.values()] }
}

function PartnerMark({ kind }: { kind: Partner['kind'] }) {
  const Icon = kind === 'individual' ? IconUser : kind === 'juridical' ? IconBuilding : IconUsers
  return (
    <span className="partner-mark">
      <Icon size={17} stroke={1.7} aria-hidden />
    </span>
  )
}

export function PartnersDirectory({ id, overlayState }: { id?: string; overlayState?: unknown }) {
  return id ? <PartnerProfile key={id} id={id} overlayState={overlayState} /> : <DirectoryList />
}

function DirectoryList() {
  const [list] = useSearchParams()
  const navigate = useNavigate()
  const { openPartner } = useRowNavigate()
  const [adding, setAdding] = useState(false)
  const [cleaning, setCleaning] = useState(false)
  const [merging, setMerging] = useState<Partner[] | null>(null)
  const { can } = usePermissions()
  const archived = list.get('archived') === 'true'
  const editable = can(PermissionKeys.Accounting.Edit)
  const [cleanup, setCleanup] = useState<CleanupSelection | null>(null)
  const [selection, setSelection] = useState<string[]>([])
  const query = useApiQuery('partner-directory:' + archived, signal => loadDirectory(archived, signal), { staleTime: 180_000 })
  const { reload } = query
  useEffect(() => {
    window.addEventListener(PARTNER_NAMES_CHANGED, reload)
    return () => window.removeEventListener(PARTNER_NAMES_CHANGED, reload)
  }, [reload])
  const search = list.get('q') ?? ''
  const category = list.get('category') ?? ''
  const kind = list.get('kind') ?? ''
  const role = list.get('role') ?? ''
  const check = list.get('check') ?? ''
  const rawSort = list.get('sort') ?? ''
  const size = normalizePageSize(list.get('pageSize'))

  const update = useCallback(
    (values: Record<string, string>) => {
      setSelection([])
      const next = new URLSearchParams(window.location.search)
      if (!('page' in values)) next.delete('page')
      for (const [key, value] of Object.entries(values)) {
        if (value) next.set(key, value)
        else next.delete(key)
      }
      navigate({ pathname: directory, search: next.toString() }, { replace: true })
    },
    [navigate],
  )
  const commitSearch = useCallback(
    (nextQuery: string) => {
      const trimmed = nextQuery.trim()
      update(trimmed ? { q: trimmed } : { q: '', ...(rawSort === 'relevance' ? { sort: '' } : {}) })
    },
    [rawSort, update],
  )
  const searchInput = useDebouncedSearch(search, commitSearch, 300)
  const activeQuery = useDeferredValue(searchInput.text.trim())
  const sortValue = validPartnerSorts.has(rawSort)
    ? rawSort === 'relevance' && !activeQuery
      ? 'title_asc'
      : rawSort
    : activeQuery
      ? 'relevance'
      : 'title_asc'
  const partnerSortOptions = useMemo(
    () =>
      activeQuery || sortValue === 'relevance'
        ? [{ value: 'relevance', label: 'За релевантністю' }, ...partnerBaseSortOptions]
        : partnerBaseSortOptions,
    [activeQuery, sortValue],
  )

  const rows = useMemo(() => query.data ?? [], [query.data])
  const keys = useMemo(() => new Map(rows.map((row) => [row.id, duplicateKey(row.title)])), [rows])
  const distinct = useRegister<DistinctPair[]>('partners/distinct')
  const { reload: reloadDistinct } = distinct
  useEffect(() => {
    window.addEventListener(PARTNER_NAMES_CHANGED, reloadDistinct)
    return () => window.removeEventListener(PARTNER_NAMES_CHANGED, reloadDistinct)
  }, [reloadDistinct])
  const namesakes = useMemo(() => new Set((distinct.data ?? []).flatMap((p) =>
    [p.firstId + ':' + p.secondId, p.secondId + ':' + p.firstId])), [distinct.data])
  const byKey = useMemo(() => {
    const groups = new Map<string, Partner[]>()
    for (const row of rows) {
      const key = keys.get(row.id) ?? ''
      const list = groups.get(key)
      if (list) list.push(row)
      else groups.set(key, [row])
    }
    return groups
  }, [rows, keys])
  const unclean = useMemo(() => new Set(namesToClean(rows).map(({ row }) => row.id)), [rows])
  // A card is a likely duplicate while another card has the same name and nobody confirmed they are different.
  const duplicate = useCallback(
    (row: Partner) =>
      (byKey.get(keys.get(row.id) ?? '') ?? []).some((other) => other.id !== row.id && !namesakes.has(row.id + ':' + other.id)),
    [byKey, keys, namesakes],
  )
  const [markingDistinct, setMarkingDistinct] = useState<string | null>(null)
  async function markDistinct(cards: Partner[]) {
    setMarkingDistinct(cards[0].id)
    try {
      const result = await save('partners/distinct', { ids: cards.map((c) => c.id) })
      if (result.response.ok) window.dispatchEvent(new Event(PARTNER_NAMES_CHANGED))
      else notifyError(problemMessage(result.error, 'Не вдалося позначити картки як різні.'))
    } catch {
      notifyError('Немає зв’язку із сервером. Спробуйте ще раз.')
    } finally {
      setMarkingDistinct(null)
    }
  }
  const activeRoleTab = role === 'supplier' || role === 'client' || role === 'other' ? role : 'all'
  const categories = useMemo(
    () =>
      [
        ...new Set(
          rows
            .filter((row) => activeRoleTab === 'all' || partnerRole(row.category) === activeRoleTab)
            .flatMap((row) => (row.category ? [row.category] : [])),
        ),
      ].sort((a, b) => ukCompare(a, b)),
    [activeRoleTab, rows],
  )
  const kindOptions = useMemo(
    () =>
      [...new Set(rows.flatMap((row) => (row.kind ? [row.kind] : [])))]
        .sort((a, b) => ukCompare(kindLabel(a), kindLabel(b)))
        .map((value) => ({ value, label: kindLabel(value) })),
    [rows],
  )
  const title = role === 'supplier' ? 'Постачальники' : role === 'client' ? 'Клієнти' : 'Контрагенти'
  const partnerSearchIndex = useMemo(
    () =>
      createSearchIndex<Partner>(rows, [
        { name: 'title', weight: 10, value: (row) => row.title },
        { name: 'phone', weight: 10, isCode: true, value: (row) => row.phone ?? '' },
        { name: 'sourceId', weight: 9, isCode: true, value: (row) => row.sourceId },
        { name: 'sourceTitle', weight: 7, value: (row) => row.sourceTitle },
        { name: 'note', weight: 5, value: (row) => row.note },
        { name: 'category', weight: 4, value: (row) => row.category },
        { name: 'kind', weight: 3, value: (row) => [row.kind, kindLabel(row.kind)] },
      ] satisfies readonly SearchField<Partner>[]),
    [rows],
  )
  const filtered = useMemo(() => {
    const base = rows.filter(
      (row) =>
        (!kind || row.kind === kind) &&
        (!category || row.category === category) &&
        (!role || partnerRole(row.category) === role) &&
        (check !== 'cleanup' || unclean.has(row.id)) &&
        (check !== 'duplicates' || duplicate(row)),
    )
    const matched = activeQuery
      ? (() => {
          const allowedIds = new Set(base.map((row) => row.id))
          return partnerSearchIndex
            .search(activeQuery, {
              tieBreaker: (a, b) => ukCompare(a.title, b.title) || a.id.localeCompare(b.id),
            })
            .filter((m) => allowedIds.has(m.item.id))
            .map((m) => m.item)
        })()
      : [...base]

    if (check === 'duplicates' && !rawSort) {
      return matched.sort(
        (a, b) => ukCompare(keys.get(a.id), keys.get(b.id)) || ukCompare(a.title, b.title) || a.id.localeCompare(b.id),
      )
    }
    if (sortValue === 'relevance') return matched
    return matched.sort((a, b) => {
      switch (sortValue) {
        case 'title_desc':
          return compareDirectional(a.title, b.title, 'desc') || a.id.localeCompare(b.id)
        case 'category_asc':
          return compareDirectional(a.category, b.category, 'asc') || ukCompare(a.title, b.title) || a.id.localeCompare(b.id)
        case 'category_desc':
          return compareDirectional(a.category, b.category, 'desc') || ukCompare(a.title, b.title) || a.id.localeCompare(b.id)
        case 'kind_asc':
          return compareDirectional(kindLabel(a.kind), kindLabel(b.kind), 'asc') || ukCompare(a.title, b.title) || a.id.localeCompare(b.id)
        case 'kind_desc':
          return compareDirectional(kindLabel(a.kind), kindLabel(b.kind), 'desc') || ukCompare(a.title, b.title) || a.id.localeCompare(b.id)
        case 'title_asc':
        default:
          return compareDirectional(a.title, b.title, 'asc') || a.id.localeCompare(b.id)
      }
    })
  }, [activeQuery, category, check, duplicate, keys, kind, partnerSearchIndex, rawSort, role, rows, sortValue, unclean])
  const duplicateGroups = useMemo(() => {
    const map = new Map<string, Partner[]>()
    if (check !== 'duplicates') return map
    for (const r of filtered) {
      if (!duplicate(r)) continue
      const key = keys.get(r.id) ?? ''
      const list = map.get(key)
      if (list) list.push(r)
      else map.set(key, [r])
    }
    return map
  }, [check, duplicate, filtered, keys])
  const group = (row: Partner) => duplicateGroups.get(keys.get(row.id) ?? '') ?? []
  const pages = Math.max(1, Math.ceil(filtered.length / size))
  const requestedPage = Math.trunc(Number(list.get('page'))) || 1
  const page = Math.min(pages, Math.max(1, requestedPage))
  const visible = filtered.slice((page - 1) * size, page * size)
  const selectable = visible.filter(row => archived || row.title.trim().toLowerCase() !== 'кінцевий споживач')
  const selected = selectable.filter(row => selection.includes(row.id))
  const hasFilters = Boolean(kind || category || activeQuery || search || check || rawSort)
  const pager = (
    <Paginator
      page={page}
      pageSize={size}
      totalPages={pages}
      isLoading={query.isFetching}
      onPageChange={(n) => update({ page: n > 1 ? String(n) : '' })}
      onPageSizeChange={(n) => update({ pageSize: String(n) })}
      onRefresh={query.reload}
    />
  )

  return (
    <div className="partners-workspace ledger-workspace partner-directory doc-register">
      <PageHeader
        title={title}
        actions={
          editable && !archived ? (
            <Group gap={6} wrap="nowrap">
              {unclean.size > 0 && (
                <Button radius="xl" variant="default" aria-label={`Упорядкування назв · ${unclean.size}`} leftSection={<IconSparkles size={15} />} onClick={() => setCleaning(true)}>
                  Упорядкування назв · {unclean.size}
                </Button>
              )}
              <Button radius="xl" aria-label="Додати контрагента" leftSection={<IconPlus size={15} />} onClick={() => setAdding(true)}>
                Додати контрагента
              </Button>
            </Group>
          ) : undefined
        }
      />
      <section className="ledger-card partner-list" aria-label={title}>
      <FilterBar
        activeCount={[kind, category, check].filter(Boolean).length}
        search={
          <>
            <TextInput
              className="app-filter-wide"
              aria-label="Пошук контрагента"
              placeholder="Назва, телефон, код, примітка, категорія…"
              value={searchInput.text}
              leftSection={<IconSearch size={16} stroke={1.7} />}
              rightSection={
                searchInput.text ? (
                  <CloseButton size="sm" aria-label="Очистити пошук" onClick={searchInput.clear} />
                ) : undefined
              }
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
              data={partnerSortOptions}
              value={sortValue}
              onChange={(v) => {
                searchInput.flush()
                const defaultSort = activeQuery ? 'relevance' : 'title_asc'
                update({ sort: !v || v === defaultSort ? '' : v })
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
                aria-label="Скинути фільтри"
                leftSection={<IconFilterOff size={15} />}
                onClick={() => {
                  searchInput.clear()
                  update({ q: '', kind: '', category: '', check: '', sort: '' })
                }}
              >
                Скинути
              </Button>
            )}
            {query.data && (
              <span className="app-filter-summary">Знайдено: {filtered.length.toLocaleString('uk-UA')}</span>
            )}
            {pager}
          </>
        }
      >
        <Select
          label="Перевірка"
          placeholder="Без перевірки"
          clearable
          value={check || null}
          data={checks}
          onChange={(value) => {
            searchInput.flush()
            update({ check: value ?? '' })
          }}
        />
        <Select
          label="Вид"
          placeholder="Усі види"
          clearable
          value={kind || null}
          data={kindOptions}
          onChange={(value) => {
            searchInput.flush()
            update({ kind: value ?? '' })
          }}
        />
        <Select
          label="Категорія"
          placeholder="Усі категорії"
          searchable
          filter={smartOptionsFilter}
          clearable
          value={category || null}
          data={categories}
          onChange={(value) => {
            searchInput.flush()
            update({ category: value ?? '' })
          }}
        />
      </FilterBar>
        <Group gap="xs" className="partner-cleanup-bar">
          <Button size="xs" variant={archived ? 'filled' : 'default'} aria-pressed={archived}
            onClick={() => update({ archived: archived ? '' : 'true', check: '' })}>
            {archived ? 'З архіву до активних' : 'Архів'}
          </Button>
          {editable && selectable.length > 0 && (
            <Checkbox size="sm" label="Уся сторінка" checked={selected.length === selectable.length}
              indeterminate={selected.length > 0 && selected.length < selectable.length}
              onChange={e => setSelection(e.currentTarget.checked ? selectable.map(row => row.id) : [])} />
          )}
          {editable && selected.length > 0 && <>
            {!archived && <Button size="xs" variant="default" onClick={() => setCleanup({ cards: selected, action: 'archive' })}>Архівувати</Button>}
            <Button size="xs" variant="light" color={archived ? undefined : 'red'}
              onClick={() => setCleanup({ cards: selected, action: archived ? 'restore' : 'remove' })}>
              {archived ? 'Відновити' : 'Видалити'} ({selected.length})
            </Button>
          </>}
        </Group>
        {query.status !== 'ready' ? (
          <PageState kind={query.status} onRetry={query.reload} />
        ) : !visible.length ? (
          <PageState kind="empty" title="Контрагентів не знайдено" />
        ) : (
          <>
            <table className="partner-table">
              <thead>
                <tr>
                  <th scope="col">Контрагент</th>
                  <th scope="col">Телефон</th>
                  <th scope="col">Знижка</th>
                  <th scope="col">Категорія</th>
                  <th scope="col">Вид</th>
                  {editable && <th scope="col">Дії</th>}
                </tr>
              </thead>
              <tbody>
                {visible.map((row) => (
                  <tr
                    key={row.id}
                    className="app-row-clickable"
                    onClick={(e) => {
                      if (isInteractiveClick(e)) return
                      openPartner(row.id)
                    }}
                  >
                    <td>
                      <Group gap="xs" wrap="nowrap">
                        {editable && selectable.includes(row) && (
                          <Checkbox aria-label={'Вибрати ' + row.title} checked={selection.includes(row.id)}
                            onClick={e => e.stopPropagation()}
                            onChange={() => setSelection(prev => prev.includes(row.id) ? prev.filter(id => id !== row.id) : [...prev, row.id])} />
                        )}
                      <PartnerDetailLink
                        className="partner-person"
                        id={row.id}
                      >
                        <PartnerMark kind={row.kind} />
                        <span className="partner-name">
                          <strong>{row.title}</strong>
                          {row.note && <small>{row.note}</small>}
                        </span>
                      </PartnerDetailLink>
                      </Group>
                      {!archived && duplicate(row) && <TableChip tone="warning" value="Можливий дублікат" />}
                      {!archived && check === 'duplicates' && can(PermissionKeys.Accounting.Edit) && duplicate(row) && (() => {
                        const members = group(row)
                        if (members[0]?.id !== row.id) return null
                        return (
                          <>
                            <Button size="compact-xs" variant="default" leftSection={<IconArrowMerge size={13} />} ml={6}
                              onClick={() => setMerging(members)}>
                              Об’єднати групу
                            </Button>
                            <Button size="compact-xs" variant="subtle" ml={4} loading={markingDistinct === row.id}
                              title="Однакова назва, але це різні контрагенти" onClick={() => markDistinct(members)}>
                              Це різні
                            </Button>
                          </>
                        )
                      })()}
                    </td>
                    <td data-label="Телефон">
                      {row.phone ? (
                        <Text size="xs" ff="monospace" style={{ whiteSpace: 'nowrap' }}>{row.phone}</Text>
                      ) : (
                        <Text size="xs" c="dimmed">—</Text>
                      )}
                    </td>
                    <td data-label="Знижка">
                      {row.discountPercent && row.discountPercent > 0 ? (
                        <TableChip tone="success" value={`${row.discountPercent}%`} />
                      ) : (
                        <Text size="xs" c="dimmed">—</Text>
                      )}
                    </td>
                    <td data-label="Категорія">
                      {row.category ? (
                        <TableChip tone={row.category === 'Постачальники' ? 'document' : 'neutral'} value={row.category} />
                      ) : (
                        <Text size="xs" c="dimmed">—</Text>
                      )}
                    </td>
                    <td data-label="Вид">{kindLabel(row.kind)}</td>
                    {editable && <td className="partner-cleanup-action">
                      {selectable.includes(row) ? (
                        <Button size="xs" variant="subtle" color={archived ? undefined : 'red'}
                          aria-label={(archived ? 'Відновити ' : 'Видалити ') + row.title}
                          onClick={() => setCleanup({ cards: [row], action: archived ? 'restore' : 'remove' })}>
                          {archived ? 'Відновити' : 'Видалити'}
                        </Button>
                      ) : <Text size="xs" c="dimmed">Системна</Text>}
                    </td>}
                  </tr>
                ))}
              </tbody>
            </table>
            <div className="app-table-bottom-pager">{pager}</div>
          </>
        )}
      </section>
      {cleanup && <PartnerCleanupDialog selection={cleanup} close={() => setCleanup(null)}
        saved={() => { setSelection([]); setCleanup(null) }} />}
      <Suspense fallback={null}>
        {merging && (
          <PartnerMergeDialog initial={merging} close={() => setMerging(null)} saved={() => setMerging(null)} />
        )}
        {adding && (
          <EditRegister
            kind="partner"
            onClose={() => setAdding(false)}
            onSaved={() => {
              setAdding(false)
              query.reload()
            }}
          />
        )}
      </Suspense>
      {cleaning && (
        <PartnerNameCleanup
          rows={rows}
          close={() => setCleaning(false)}
          saved={() => {
            setCleaning(false)
            query.reload()
          }}
        />
      )}
    </div>
  )
}

function PartnerProfile({ id, overlayState }: { id: string; overlayState?: unknown }) {
  const { can } = usePermissions()
  const location = useLocation()
  const navState = (overlayState ?? location.state) as { documentBackground?: unknown; marketSearch?: unknown; balanceSearch?: unknown } | null
  const navigate = useNavigate()
  const [operationOpen, setOperationOpen] = useState(false)
  const [renaming, setRenaming] = useState(false)
  const [editingProfile, setEditingProfile] = useState(false)
  const [merging, setMerging] = useState(false)
  const [unmerging, setUnmerging] = useState<string | null>(null)
  const [mergeError, setMergeError] = useState('')
  const [balanceTick, setBalanceTick] = useState(0)
  const [balancePeriod, setBalancePeriod] = useState({ from: '', to: '' })
  const [cleanup, setCleanup] = useState<CleanupSelection | null>(null)
  const dialog = !!cleanup || operationOpen || renaming || editingProfile || merging
  const [params] = useSearchParams()
  async function undoDistinct(other: string) {
    if (unmerging) return
    setUnmerging(other)
    setMergeError('')
    try {
      const result = await save('partners/distinct/remove', { ids: [id, other] })
      if (!result.response.ok) setMergeError('Не вдалося зняти позначку.')
      else {
        window.dispatchEvent(new Event(PARTNER_NAMES_CHANGED))
        detail.reload()
      }
    } catch {
      setMergeError('Немає зв’язку із сервером.')
    } finally {
      setUnmerging(null)
    }
  }
  async function unmerge(card: string) {
    if (unmerging) return
    setUnmerging(card)
    setMergeError('')
    try {
      const { unmergePartner } = await import('./PartnerMerges')
      const message = await unmergePartner(card)
      if (message) setMergeError(message)
      else detail.reload()
    } catch {
      setMergeError('Немає зв’язку із сервером. Повторіть скасування.')
    } finally {
      setUnmerging(null)
    }
  }
  const section = params.get('section')
  const active = section === 'balances' || section === 'agreements' || section === 'offers' ? section : 'documents'
  const detail = useRegister<PartnerCard>('partners/' + id)
  const positions = useRegister<components['schemas']['PartnerPosition'][]>('partners/' + id + '/positions', active === 'balances')
  const partner = detail.data?.partner
  const canEditPartner = can(PermissionKeys.Accounting.Edit) && !partner?.mergedInto && partner?.title.trim().toLowerCase() !== 'кінцевий споживач'
  const canPrepareOffer = !detail.data?.archived && can(PermissionKeys.Analytics.ViewProducts) && can(PermissionKeys.Accounting.Edit)
  useOverlayDocumentTitle(partner?.title || 'Картка контрагента')
  const leavePartner = useCallback(() => {
    if (navState?.documentBackground || navState?.marketSearch != null || navState?.balanceSearch != null) navigate(-1)
    else navigate(directory, { replace: true })
  }, [navState?.balanceSearch, navState?.documentBackground, navState?.marketSearch, navigate])
  const { opened, close: closeModal, onExitTransitionEnd } = useRouteModal(leavePartner)
  return (
    <AppEditorModal opened={opened} onClose={closeModal} size="wide" className="ledger-editor partner-modal"
      closeOnEscape={!dialog} closeOnClickOutside={!dialog} trapFocus={!dialog}
      title={<MetricLabel icon={IconUsers}>{partner?.title || 'Картка контрагента'}</MetricLabel>}
      onExitTransitionEnd={onExitTransitionEnd}>
    <div className="partners-page ledger-workspace">
      {!detail.data || !partner ? (
        <PageState kind={detail.status === 'ready' ? 'empty' : detail.status} onRetry={detail.reload} />
      ) : (
        <>
          <header className="ledger-card partner-identity">
            <PartnerMark kind={partner.kind} />
            <div className="partner-meta">
              {partner.kind && <span>{kindLabel(partner.kind)}</span>}
              {partner.category && (
                <TableChip tone={partner.category === 'Постачальники' ? 'document' : 'neutral'} value={partner.category} />
              )}
              {partner.phone && (
                <TableChip tone="neutral" value={partner.phone} />
              )}
              {partner.discountPercent && partner.discountPercent > 0 ? (
                <TableChip tone="success" value={`Знижка ${partner.discountPercent}%`} />
              ) : null}
            </div>
            {partner.note && <Text size="sm" className="partner-note">{partner.note}</Text>}
            {detail.data.archived && <TableChip tone="warning" value="В архіві" />}
            {(canEditPartner || canPrepareOffer) && (
              <div className="partner-actions">
                {canPrepareOffer && (
                  <Button component={Link} size="xs" to={'/analytics/business?tab=offers&partner=' + id}>Підготувати пропозицію</Button>
                )}
                {canEditPartner && (detail.data.archived ? (
                  <Button size="xs" onClick={() => setCleanup({ cards: [partner], action: 'restore' })}>Відновити</Button>
                ) : (
                  <Menu position="bottom-end" width={220}>
                    <Menu.Target>
                      <Button size="xs" variant="default" rightSection={<IconChevronDown size={14} />}>Дії</Button>
                    </Menu.Target>
                    <Menu.Dropdown>
                      <Menu.Item leftSection={<IconPhone size={14} />} onClick={() => setEditingProfile(true)}>
                        Телефон і знижка
                      </Menu.Item>
                      <Menu.Item leftSection={<IconPencil size={14} />} onClick={() => setRenaming(true)}>
                        Змінити назву
                      </Menu.Item>
                      <Menu.Item leftSection={<IconArrowMerge size={14} />} onClick={() => setMerging(true)}>
                        Приєднати дублікат
                      </Menu.Item>
                      <Menu.Divider />
                      <Menu.Item leftSection={<IconArchive size={14} />} onClick={() => setCleanup({ cards: [partner], action: 'archive' })}>
                        Архівувати
                      </Menu.Item>
                      <Menu.Item color="red" leftSection={<IconTrash size={14} />} onClick={() => setCleanup({ cards: [partner], action: 'remove' })}>
                        Видалити
                      </Menu.Item>
                    </Menu.Dropdown>
                  </Menu>
                ))}
              </div>
            )}
          </header>
          {partner.mergedInto && (
            <Alert color="yellow" className="partner-merged" title="Картку об’єднано з іншою">
              Документи, борги й прив’язки цієї картки рахуються на основній.{' '}
              <PartnerDetailLink id={partner.mergedInto}>Відкрити основну картку</PartnerDetailLink>
              {can(PermissionKeys.Accounting.Edit) && (
                <Button size="compact-xs" variant="default" ml="sm" loading={unmerging === partner.id}
                  onClick={() => unmerge(partner.id)}>Скасувати об’єднання</Button>
              )}
            </Alert>
          )}
          {detail.data.merged.length > 0 && (
            <section className="ledger-card partner-block partner-merged-list">
              <h2><MetricLabel icon={IconArrowMerge}>Об’єднані картки · {detail.data.merged.length}</MetricLabel></h2>
              {detail.data.merged.map((m) => (
                <Group key={m.id} gap="sm" justify="space-between" wrap="nowrap">
                  <span className="partner-name">
                    <strong>{m.title}</strong>
                    <small>{[m.sourceTitle?.trim() !== m.title ? m.sourceTitle?.trim() : null, m.category, m.sourceId].filter(Boolean).join(' · ')}</small>
                  </span>
                  {!detail.data?.archived && can(PermissionKeys.Accounting.Edit) && (
                    <Button size="compact-xs" variant="default" loading={unmerging === m.id} onClick={() => unmerge(m.id)}>
                      Скасувати об’єднання
                    </Button>
                  )}
                </Group>
              ))}
              <Text size="xs" c="dimmed">
                Скасування повертає на картку лише те, що перейшло під час об’єднання. Нове, створене вже на основній картці, лишається на ній.
              </Text>
            </section>
          )}
          {detail.data.distinctFrom.length > 0 && (
            <section className="ledger-card partner-block partner-merged-list">
              <h2><MetricLabel icon={IconUsers}>Інші контрагенти із такою самою назвою · {detail.data.distinctFrom.length}</MetricLabel></h2>
              {detail.data.distinctFrom.map((m) => (
                <Group key={m.id} gap="sm" justify="space-between" wrap="nowrap">
                  <PartnerDetailLink id={m.id} className="partner-name">
                    <strong>{m.title}</strong>
                    <small>{[m.note, m.category, m.sourceId].filter(Boolean).join(' · ')}</small>
                  </PartnerDetailLink>
                  {can(PermissionKeys.Accounting.Edit) && (
                    <Button size="compact-xs" variant="default" loading={unmerging === m.id}
                      title="Знову вважати можливим дублікатом" onClick={() => undoDistinct(m.id)}>
                      Зняти позначку
                    </Button>
                  )}
                </Group>
              ))}
            </section>
          )}
          {mergeError && <Alert color="red" role="alert">{mergeError}</Alert>}
          <nav className="partner-sections" aria-label="Розділи картки контрагента">
            {Object.entries({ documents: 'Документи', offers: 'Прайс і залишки', balances: 'Взаєморозрахунки', agreements: 'Договори' }).map(([key, label]) => {
              const next = new URLSearchParams(params)
              if (key === 'documents') next.delete('section')
              else next.set('section', key)
              return <Link key={key} replace preventScrollReset to={{ pathname: '/finance/partners/' + id, search: next.toString() }} state={navState}
                aria-current={active === key ? 'page' : undefined}>{label}</Link>
            })}
          </nav>
          {active === 'documents' && (
            <section className="ledger-card partner-block">
              <Suspense fallback={<PageState kind="loading" />}>
                <PartnerDocuments id={id} />
              </Suspense>
            </section>
          )}
          {active === 'offers' && (
            <section className="ledger-card partner-block">
              <Suspense fallback={<PageState kind="loading" />}>
                <SupplierOffersPanel partnerId={id} disabled={Boolean(partner.mergedInto || detail.data.archived)} onDialogChange={setOperationOpen} />
              </Suspense>
            </section>
          )}
          {active === 'balances' && <>
            <section className="ledger-card partner-block partner-positions-list">
              <header className="partner-balance-heading">
                <h2><MetricLabel icon={IconScale}>Поточні залишки</MetricLabel></h2>
              </header>
              {!positions.data ? (
                <PageState
                  kind={positions.status === 'ready' ? 'empty' : positions.status}
                  onRetry={positions.reload}
                />
              ) : positions.data.length ? (
                <Grid columns={['Організація', 'До отримання', 'До сплати']}>
                  {positions.data.map((p) => (
                    <Table.Tr key={JSON.stringify([p.organization, p.currency])}>
                      <Table.Td>{p.organization}</Table.Td>
                      <Table.Td data-label="До отримання" className="register-money">{money(p.receivable, p.currency)}</Table.Td>
                      <Table.Td data-label="До сплати" className="register-money">{money(p.payable, p.currency)}</Table.Td>
                    </Table.Tr>
                  ))}
                </Grid>
              ) : (
                <p className="partner-balance-empty">Облікових залишків немає.</p>
              )}
            </section>
            <Suspense fallback={<PageState kind="loading" />}>
              <PartnerReconciliation key={balanceTick} id={id} period={balancePeriod} onPeriodChange={setBalancePeriod} />
            </Suspense>
            <Suspense fallback={null}>
              <section className="ledger-card partner-block">
                <PartnerOffsets
                  key={'offsets-' + balanceTick}
                  partnerId={id}
                  refresh={() => {
                    positions.reload()
                    setBalanceTick((n) => n + 1)
                  }}
                  onDialogChange={setOperationOpen}
                />
              </section>
              <section className="ledger-card partner-block">
                <PartnerOpeningList
                  key={'openings-' + balanceTick}
                  partnerId={id}
                  refresh={() => {
                    positions.reload()
                    setBalanceTick((n) => n + 1)
                  }}
                  onDialogChange={setOperationOpen}
                />
              </section>
            </Suspense>
          </>}
          {active === 'agreements' && (
            <section className="ledger-card partner-block">
              <h2>
                <MetricLabel icon={IconFileDescription}>Договори · {detail.data.agreements.length}</MetricLabel>
              </h2>
              {detail.data.agreements.length ? (
                <Grid columns={['Договір', 'Валюта', 'Код договору']}>
                  {detail.data.agreements.map((a, i) => (
                    <Table.Tr key={i}>
                      <Table.Td>{a.title || '—'}</Table.Td>
                      <Table.Td data-label="Валюта">{currencyLabel(a.currency) || '—'}</Table.Td>
                      <Table.Td data-label="Код договору" className="partner-code">{a.id || '—'}</Table.Td>
                    </Table.Tr>
                  ))}
                </Grid>
              ) : (
                <p>Договорів немає.</p>
              )}
            </section>
          )}
        </>
      )}
      {cleanup && <PartnerCleanupDialog selection={cleanup} close={() => setCleanup(null)}
        saved={() => { setCleanup(null); closeModal() }} />}
      {merging && partner && (
        <Suspense fallback={null}>
          <PartnerMergeDialog
            initial={[partner]}
            mainId={partner.id}
            close={() => setMerging(false)}
            saved={() => {
              setMerging(false)
              detail.reload()
            }}
          />
        </Suspense>
      )}
      {renaming && partner && (
        <PartnerNameEditor
          partner={partner}
          close={() => setRenaming(false)}
          saved={() => {
            setRenaming(false)
            detail.reload()
          }}
        />
      )}
      {editingProfile && partner && (
        <PartnerLoyaltyEditor
          partner={partner}
          close={() => setEditingProfile(false)}
          saved={() => {
            setEditingProfile(false)
            window.dispatchEvent(new Event(PARTNER_NAMES_CHANGED))
            detail.reload()
          }}
        />
      )}
    </div>
    </AppEditorModal>
  )
}

function PartnerLoyaltyEditor({ partner, close, saved }: { partner: Partner; close: () => void; saved: () => void }) {
  const [phone, setPhone] = useState(partner.phone ?? '')
  const [discount, setDiscount] = useState<number | string>(partner.discountPercent ?? 0)
  const [opened, setOpened] = useState(true)
  const [done, setDone] = useState(false)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')

  const numericDiscount = (() => {
    const num = typeof discount === 'number' ? discount : Number(String(discount).replace(',', '.').replace('%', '').trim())
    return Number.isFinite(num) ? Math.min(50, Math.max(0, Math.round(num * 100) / 100)) : 0
  })()

  async function submit() {
    if (busy) return
    setBusy(true)
    setError('')
    try {
      const normalized = numericDiscount
      const res = await save(`partners/${partner.id}/profile`, {
        phone: phone.trim() || null,
        discountPercent: normalized,
      }, 'PUT')
      if (!res.response.ok) {
        setError(problemMessage(res.error, 'Не вдалося зберегти телефон і знижку.'))
        return
      }
      setDone(true)
      setOpened(false)
    } catch {
      setError('Немає зв’язку із сервером. Спробуйте ще раз.')
    } finally {
      setBusy(false)
    }
  }

  return (
    <AppEditorModal
      opened={opened}
      size="compact"
      className="ledger-editor"
      onClose={() => { if (!busy) setOpened(false) }}
      onExitTransitionEnd={done ? saved : close}
      title={<MetricLabel icon={IconDiscount}>Телефон і знижка · {partner.title}</MetricLabel>}
      footer={
        <Group gap="xs">
          <Button variant="default" disabled={busy} onClick={() => setOpened(false)}>Скасувати</Button>
          <Button loading={busy} onClick={() => void submit()}>Зберегти</Button>
        </Group>
      }
    >
      <Stack gap="sm" className="ledger-form-block">
        <TextInput
          label="Телефон клієнта"
          placeholder="+380 67 123 45 67"
          description="За номером телефону каса автоматично підтягне клієнта та його знижку"
          leftSection={<IconPhone size={15} />}
          maxLength={32}
          value={phone}
          onChange={(e) => setPhone(e.currentTarget.value)}
        />
        <Stack gap={6}>
          <NumberInput
            label="Фіксована знижка в касі, %"
            min={0}
            max={50}
            allowNegative={false}
            decimalScale={2}
            suffix="%"
            leftSection={<IconDiscount size={15} />}
            value={discount}
            onChange={setDiscount}
          />
          <Group gap={6}>
            {[0, 3, 5, 7, 10, 15].map((pct) => (
              <Button
                key={pct}
                type="button"
                size="compact-xs"
                variant={numericDiscount === pct ? 'filled' : 'default'}
                onClick={() => setDiscount(pct)}
              >
                {pct}%
              </Button>
            ))}
          </Group>
        </Stack>
        {error && <Alert color="red" role="alert">{error}</Alert>}
      </Stack>
    </AppEditorModal>
  )
}
