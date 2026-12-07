import { Alert, Button, Group, SegmentedControl, Select, Table, Text, TextInput } from '@mantine/core'
import {
  IconBuilding,
  IconArrowMerge,
  IconChevronRight,
  IconFileDescription,
  IconFilterOff,
  IconPencil,
  IconPlus,
  IconSparkles,
  IconScale,
  IconSearch,
  IconUser,
  IconUsers,
} from '@tabler/icons-react'
import { useCallback, useEffect, useMemo, useState } from 'react'
import { Link, useLocation, useNavigate, useSearchParams } from 'react-router-dom'
import type { components } from '@polivalko/shared/api/schema'
import { usePermissions } from '@/features/auth'
import { problemMessage } from '@/shared/api/problem'
import { useApiQuery } from '@/shared/api/useApiQuery'
import { PermissionKeys } from '@/shared/auth/permissionKeys'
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
import { EditRegister } from './EditRegister'
import { duplicateKey, partnerRole } from './lib/partnerNames'
import { namesToClean, PARTNER_NAMES_CHANGED, PartnerNameCleanup, PartnerNameEditor } from './PartnerNames'
import { PartnerDocuments } from './PartnerDocuments'
import { PartnerMergeDialog, unmergePartner } from './PartnerMerges'
import { PartnerOffsets } from './PartnerOffsets'
import { SupplierOffersPanel } from './SupplierOffersPanel'
import { PartnerOpeningList } from './PartnerOpenings'
import { Grid } from './RegisterTable'
import { currencyLabel, money, read, save, useRegister, type Page, type Partner, type PartnerCard } from './api'

type DistinctPair = components['schemas']['DistinctPair']
import './partners.css'

const directory = '/finance/partners'
// The balance report matches rows by the card's current name as well, so search by it.
const balancesLink = (partner: Partner) =>
  '/finance/balances?' + new URLSearchParams({ view: 'reports', q: partner.title.trim() })
const checks = [
  { value: 'cleanup', label: 'Назва потребує чистки' },
  { value: 'duplicates', label: 'Можливі дублікати' },
]
const kindLabel = (kind: Partner['kind']) =>
  ({ juridical: 'Юридична особа', individual: 'Фізична особа' })[kind ?? ''] ?? (kind || '—')
const normalize = (text: string) => text.trim().replace(/\s+/g, ' ').toLocaleLowerCase('uk-UA')

async function loadDirectory() {
  const first = await read<Page<Partner>>('partners')
  if (!first.data) return { ...first, data: undefined }
  const records = new Map(first.data.items.map((row) => [row.id, row]))
  const pages = Math.ceil(first.data.total / 50)
  for (let page = 2; page <= pages; page += 4) {
    const batch = await Promise.all(
      Array.from({ length: Math.min(4, pages - page + 1) }, (_, index) =>
        read<Page<Partner>>('partners?page=' + (page + index)),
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

export function PartnersDirectory({ id, overlayState, sourceSwitch }: { id?: string; overlayState?: unknown; sourceSwitch?: React.ReactNode }) {
  return id ? <PartnerProfile key={id} id={id} overlayState={overlayState} /> : <DirectoryList sourceSwitch={sourceSwitch} />
}

function DirectoryList({ sourceSwitch }: { sourceSwitch?: React.ReactNode }) {
  const [list] = useSearchParams()
  const navigate = useNavigate()
  const [adding, setAdding] = useState(false)
  const [cleaning, setCleaning] = useState(false)
  const [merging, setMerging] = useState<Partner[] | null>(null)
  const { can } = usePermissions()
  const query = useApiQuery('partner-directory', loadDirectory)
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
  const size = normalizePageSize(list.get('pageSize'))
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
      groups.set(key, [...(groups.get(key) ?? []), row])
    }
    return groups
  }, [rows, keys])
  const unclean = useMemo(() => new Set(namesToClean(rows).map(({ row }) => row.id)), [rows])
  // A card is a likely duplicate while another card has the same name and nobody confirmed they are different.
  const duplicate = (row: Partner) =>
    (byKey.get(keys.get(row.id) ?? '') ?? []).some((other) => other.id !== row.id && !namesakes.has(row.id + ':' + other.id))
  const group = (row: Partner) => filtered.filter((r) => keys.get(r.id) === keys.get(row.id) && duplicate(r))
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
  const categories = [
    ...new Set(
      rows
        .filter((row) => activeRoleTab === 'all' || partnerRole(row.category) === activeRoleTab)
        .flatMap((row) => (row.category ? [row.category] : [])),
    ),
  ].sort((a, b) => a.localeCompare(b, 'uk'))
  const kinds = [...new Set(rows.flatMap((row) => (row.kind ? [row.kind] : [])))].sort((a, b) =>
    kindLabel(a).localeCompare(kindLabel(b), 'uk'),
  )
  const roleCounts = useMemo(() => {
    let supplier = 0
    let client = 0
    let other = 0
    for (const row of rows) {
      const value = partnerRole(row.category)
      if (value === 'supplier') supplier++
      else if (value === 'client') client++
      else other++
    }
    return { all: rows.length, supplier, client, other }
  }, [rows])
  const formatTab = (label: string, count: number) =>
    query.data ? `${label} (${count.toLocaleString('uk-UA')})` : label
  const roleTabs = [
    { value: 'all', label: formatTab('Усі', roleCounts.all) },
    { value: 'supplier', label: formatTab('Постачальники', roleCounts.supplier) },
    { value: 'client', label: formatTab('Клієнти', roleCounts.client) },
    ...(roleCounts.other > 0 || role === 'other' ? [{ value: 'other', label: formatTab('Інші', roleCounts.other) }] : []),
  ]
  const term = normalize(search)
  const filtered = rows.filter(
    (row) =>
      (!kind || row.kind === kind) &&
      (!category || row.category === category) &&
      (!role || partnerRole(row.category) === role) &&
      (check !== 'cleanup' || unclean.has(row.id)) &&
      (check !== 'duplicates' || duplicate(row)) &&
      (!term || [row.title, row.sourceId, row.note ?? '', row.sourceTitle ?? ''].some((text) => normalize(text).includes(term))),
  )
  if (check === 'duplicates')
    filtered.sort((a, b) => (keys.get(a.id) ?? '').localeCompare(keys.get(b.id) ?? '', 'uk') || a.title.localeCompare(b.title, 'uk'))
  const pages = Math.max(1, Math.ceil(filtered.length / size))
  const requestedPage = Math.trunc(Number(list.get('page'))) || 1
  const page = Math.min(pages, Math.max(1, requestedPage))
  const visible = filtered.slice((page - 1) * size, page * size)

  function update(values: Record<string, string>) {
    const next = new URLSearchParams(window.location.search)
    next.delete('page')
    for (const [key, value] of Object.entries(values)) {
      if (value) next.set(key, value)
      else next.delete(key)
    }
    navigate({ pathname: directory, search: next.toString() }, { replace: true })
  }

  return (
    <div className="partners-workspace ledger-workspace partner-directory doc-register">
      <PageHeader title="Контрагенти" actions={sourceSwitch} />
      <section className="ledger-card partner-list" aria-label="Список контрагентів">
        <header className="ledger-card-head">
          <h2><MetricLabel icon={IconUsers}>Довідник контрагентів</MetricLabel></h2>
          {can(PermissionKeys.Accounting.Edit) && (
            <Group gap="xs">
              {unclean.size > 0 && (
                <Button size="sm" radius="xl" variant="default" aria-label={`Чистка назв · ${unclean.size}`} leftSection={<IconSparkles size={15} />} onClick={() => setCleaning(true)}>
                  <span className="partner-action-detail">Чистка назв · </span>{unclean.size}
                </Button>
              )}
              <Button size="sm" radius="xl" aria-label="Додати контрагента" leftSection={<IconPlus size={15} />} onClick={() => setAdding(true)}>
                <span>Додати<span className="partner-action-detail"> контрагента</span></span>
              </Button>
            </Group>
          )}
        </header>
        <div className="partner-role-tabs">
          <SegmentedControl
            aria-label="Роль контрагента"
            className="partner-role-switch"
            size="sm"
            radius="xl"
            value={activeRoleTab}
            data={roleTabs}
            onChange={(value) =>
              update({
                role: value === 'all' ? '' : value,
                ...(category && value !== 'all' && partnerRole(category) !== value ? { category: '' } : {}),
              })
            }
          />
        </div>
      <FilterBar
        activeCount={[kind, category, check].filter(Boolean).length}
        search={
          <TextInput
            className="app-filter-wide"
            type="search"
            aria-label="Пошук контрагента"
            placeholder="Назва, опис або код…"
            value={search}
            leftSection={<IconSearch size={16} stroke={1.7} />}
            onChange={(e) => update({ q: e.currentTarget.value })}
          />
        }
        actions={
          <>
            {(kind || category || search || role || check) && (
              <Button
                variant="subtle"
                aria-label="Скинути фільтри"
                onClick={() => update({ q: '', kind: '', category: '', role: '', check: '' })}
              >
                <IconFilterOff size={17} />
              </Button>
            )}
            {query.data && (
              <span className="app-filter-summary">Знайдено: {filtered.length.toLocaleString('uk-UA')}</span>
            )}
            <Paginator
              page={page}
              pageSize={size}
              totalPages={pages}
              isLoading={query.isFetching}
              onPageChange={(n) => update({ page: String(n) })}
              onPageSizeChange={(n) => update({ pageSize: String(n) })}
              onRefresh={query.reload}
            />
          </>
        }
      >
        <Select
          label="Перевірка"
          placeholder="Без перевірки"
          clearable
          value={check || null}
          data={checks}
          onChange={(value) => update({ check: value ?? '' })}
        />
        <Select
          label="Вид"
          placeholder="Усі види"
          clearable
          value={kind || null}
          data={kinds.map((value) => ({ value, label: kindLabel(value) }))}
          onChange={(value) => update({ kind: value ?? '' })}
        />
        <Select
          label="Категорія"
          placeholder="Усі категорії"
          searchable
          clearable
          value={category || null}
          data={categories}
          onChange={(value) => update({ category: value ?? '' })}
        />
      </FilterBar>
        {query.status !== 'ready' ? (
          <PageState kind={query.status} onRetry={query.reload} />
        ) : !visible.length ? (
          <PageState kind="empty" title="Контрагентів не знайдено" />
        ) : (
          <table className="partner-table">
            <thead>
              <tr>
                <th scope="col">Контрагент</th>
                <th scope="col">Категорія</th>
                <th scope="col">Вид</th>
              </tr>
            </thead>
            <tbody>
              {visible.map((row) => (
                <tr key={row.id}>
                  <td>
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
                    {duplicate(row) && <TableChip tone="warning" value="Можливий дубль" />}
                    {check === 'duplicates' && can(PermissionKeys.Accounting.Edit) && duplicate(row) && group(row)[0]?.id === row.id && (
                      <>
                        <Button size="compact-xs" variant="default" leftSection={<IconArrowMerge size={13} />} ml={6}
                          onClick={() => setMerging(group(row))}>
                          Об’єднати групу
                        </Button>
                        <Button size="compact-xs" variant="subtle" ml={4} loading={markingDistinct === row.id}
                          title="Однакова назва, але це різні контрагенти" onClick={() => markDistinct(group(row))}>
                          Це різні
                        </Button>
                      </>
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
                </tr>
              ))}
            </tbody>
          </table>
        )}
      </section>
      {merging && (
        <PartnerMergeDialog initial={merging} close={() => setMerging(null)} saved={() => setMerging(null)} />
      )}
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
  const [merging, setMerging] = useState(false)
  const [unmerging, setUnmerging] = useState<string | null>(null)
  const [mergeError, setMergeError] = useState('')
  const [balanceTick, setBalanceTick] = useState(0)
  const dialog = operationOpen || renaming || merging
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
      setMergeError('Немає зв’язку з сервером.')
    } finally {
      setUnmerging(null)
    }
  }
  async function unmerge(card: string) {
    if (unmerging) return
    setUnmerging(card)
    setMergeError('')
    try {
      const message = await unmergePartner(card)
      if (message) setMergeError(message)
      else detail.reload()
    } catch {
      setMergeError('Немає зв’язку з сервером. Повторіть скасування.')
    } finally {
      setUnmerging(null)
    }
  }
  const section = params.get('section')
  const active = section === 'balances' || section === 'agreements' || section === 'offers' ? section : 'documents'
  const detail = useRegister<PartnerCard>('partners/' + id)
  const positions = useRegister<components['schemas']['PartnerPosition'][]>('partners/' + id + '/positions', active === 'balances')
  const partner = detail.data?.partner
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
            </div>
            {partner.note && <Text size="sm" className="partner-note">{partner.note}</Text>}
            {can(PermissionKeys.Accounting.Edit) && !partner.mergedInto && (
              <>
                <Button size="xs" variant="default" leftSection={<IconPencil size={14} />} onClick={() => setRenaming(true)}>
                  Змінити назву
                </Button>
                <Button size="xs" variant="default" leftSection={<IconArrowMerge size={14} />} onClick={() => setMerging(true)}>
                  Приєднати дубль
                </Button>
              </>
            )}
            {can(PermissionKeys.Analytics.ViewProducts) && can(PermissionKeys.Accounting.Edit) &&
              <Button component={Link} size="xs" to={'/analytics/business?tab=offers&partner=' + id}>Підготувати пропозицію</Button>}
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
                  {can(PermissionKeys.Accounting.Edit) && (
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
              <h2><MetricLabel icon={IconUsers}>Інші контрагенти з такою ж назвою · {detail.data.distinctFrom.length}</MetricLabel></h2>
              {detail.data.distinctFrom.map((m) => (
                <Group key={m.id} gap="sm" justify="space-between" wrap="nowrap">
                  <PartnerDetailLink id={m.id} className="partner-name">
                    <strong>{m.title}</strong>
                    <small>{[m.note, m.category, m.sourceId].filter(Boolean).join(' · ')}</small>
                  </PartnerDetailLink>
                  {can(PermissionKeys.Accounting.Edit) && (
                    <Button size="compact-xs" variant="default" loading={unmerging === m.id}
                      title="Знову вважати можливим дублем" onClick={() => undoDistinct(m.id)}>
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
              return <Link key={key} replace to={{ pathname: '/finance/partners/' + id, search: next.toString() }} state={navState}
                aria-current={active === key ? 'page' : undefined}>{label}</Link>
            })}
          </nav>
          {active === 'documents' && <section className="ledger-card partner-block"><PartnerDocuments id={id} /></section>}
          {active === 'offers' && (
            <section className="ledger-card partner-block">
              <SupplierOffersPanel partnerId={id} disabled={Boolean(partner.mergedInto)} onDialogChange={setOperationOpen} />
            </section>
          )}
          {active === 'balances' && <>
            <section className="ledger-card partner-block">
              <header className="partner-balance-heading">
                <h2><MetricLabel icon={IconScale}>Взаєморозрахунки</MetricLabel></h2>
                <Button component={Link} size="xs" rightSection={<IconChevronRight size={15} />} to={balancesLink(partner)}>
                  Перейти до звірки
                </Button>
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
      {merging && partner && (
        <PartnerMergeDialog
          initial={[partner]}
          mainId={partner.id}
          close={() => setMerging(false)}
          saved={() => {
            setMerging(false)
            detail.reload()
          }}
        />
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
    </div>
    </AppEditorModal>
  )
}
