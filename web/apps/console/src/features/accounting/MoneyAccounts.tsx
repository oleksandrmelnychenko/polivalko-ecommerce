import { Alert, Badge, Button, CloseButton, Group, Menu, Modal, SegmentedControl, Select, Stack, Switch, Table, Text, TextInput, Textarea, Tooltip } from '@mantine/core'
import {
  IconArrowDownLeft,
  IconArrowUpRight,
  IconArrowsLeftRight,
  IconArrowsSort,
  IconBuildingBank,
  IconCash,
  IconChevronDown,
  IconDots,
  IconFilterOff,
  IconPencil,
  IconPlus,
  IconRotateClockwise,
  IconSearch,
} from '@tabler/icons-react'
import { useCallback, useMemo, useState, type FormEvent } from 'react'
import { useSearchParams } from 'react-router-dom'
import { usePermissions } from '@/features/auth'
import { PermissionKeys } from '@/shared/auth/permissionKeys'
import { problemMessage } from '@/shared/api/problem'
import { smartOptionsFilter } from '@/shared/lib/smartSelect'
import { useDebouncedSearch } from '@/shared/lib/useDebouncedSearch'
import { AppDateInput } from '@/shared/ui/AppDateInput'
import { AppEditorModal } from '@/shared/ui/AppEditorModal'
import { FilterBar } from '@/shared/ui/FilterBar'
import { MetricLabel } from '@/shared/ui/MetricCard'
import { notifyInfo, notifySuccess } from '@/shared/ui/notify'
import { PageHeader } from '@/shared/ui/PageHeader'
import { PageState } from '@/shared/ui/PageState'
import { Paginator } from '@/shared/ui/paginator/Paginator'
import { TableChip } from '@/shared/ui/TableChip'
import { groupMoneyAccountOptions, sortMoneyAccounts } from '@/shared/lib/moneyAccounts'
import { applyDateRangeChange, compareDirectional, normalizeDateRange, parseDecimalValue } from './lib/accountingSearch'
import { Grid } from './RegisterTable'
export { groupMoneyAccountOptions, sortMoneyAccounts }
import { UnallocatedMoney } from './UnallocatedMoney'
import type { ExpenseCategoryRow } from './ExpensesPage'
import { money, remove, save, txKindLabels, useRegister, type Page, type Ref } from './api'

export type MoneyAccountRow = {
  id: string
  orgId: string
  organization: string
  title: string
  kind: string
  currency: string
  iban: string | null
  openingBalance: string
  openingDay: string
  balance: string
  inTransit: string
  isArchived: boolean
  transactionCount: number
}

export type MoneyTransactionRow = {
  id: string
  accountId: string
  accountTitle: string
  accountKind: string
  orgId: string
  organization: string
  day: string
  valueDay: string | null
  kind: string
  amount: string
  category: string | null
  reference: string
  note: string | null
  transferPairId: string | null
  invoicePaymentId: string | null
  orderId: string | null
  createdBy: string
  createdAt: string
  canDelete: boolean
}

const kyivDateFmt = new Intl.DateTimeFormat('sv-SE', { timeZone: 'Europe/Kyiv' })

function todayKyiv() {
  return kyivDateFmt.format(new Date())
}

function sumMoney(values: string[]) {
  const cents = values.reduce((acc, v) => acc + Math.round((Number(v) || 0) * 100), 0)
  return (cents / 100).toFixed(2)
}

export function computeMoneyAccountTotals(
  accounts: Array<Pick<MoneyAccountRow, 'kind' | 'balance' | 'inTransit' | 'isArchived'>>,
  showArchived: boolean,
) {
  const visible = showArchived ? accounts : accounts.filter((a) => !a.isArchived)
  const hiddenArchivedWithBalance = showArchived
    ? []
    : accounts.filter((a) => a.isArchived && (Math.round((Number(a.balance) || 0) * 100) !== 0 || Math.round((Number(a.inTransit) || 0) * 100) !== 0))
  const cashTotal = sumMoney(visible.filter((a) => a.kind === 'cash').map((a) => a.balance))
  const bankTotal = sumMoney(visible.filter((a) => a.kind === 'bank').map((a) => a.balance))
  const inTransit = sumMoney(visible.map((a) => a.inTransit))
  const hasInTransit = Math.round((Number(inTransit) || 0) * 100) !== 0
  const showInTransitCol = visible.some((a) => Math.round((Number(a.inTransit) || 0) * 100) !== 0)
  const grandTotal = sumMoney(visible.flatMap((a) => (hasInTransit ? [a.balance, a.inTransit] : [a.balance])))
  return {
    cashTotal,
    bankTotal,
    inTransit,
    hasInTransit,
    showInTransitCol,
    grandTotal,
    hiddenArchivedCount: hiddenArchivedWithBalance.length,
    hiddenArchivedBalance: sumMoney(
      hiddenArchivedWithBalance.flatMap((a) => [a.balance, a.inTransit]),
    ),
  }
}

const moneyTxSortOptions = [
  { value: 'day_desc', label: 'Дата: новіші спочатку' },
  { value: 'day_asc', label: 'Дата: старіші спочатку' },
  { value: 'amount_desc', label: 'Сума: більші спочатку' },
  { value: 'amount_asc', label: 'Сума: менші спочатку' },
  { value: 'account_asc', label: 'Рахунок (А → Я)' },
]
const validMoneyTxSorts = new Set(moneyTxSortOptions.map((o) => o.value))
const txKindOptions = Object.entries(txKindLabels).map(([value, label]) => ({ value, label }))

export function MoneyAccountsPage() {
  const { can } = usePermissions()
  const [params, setParams] = useSearchParams()
  const [showArchived, setShowArchived] = useState(false)
  const [creatingAccount, setCreatingAccount] = useState(false)
  const [editingAccount, setEditingAccount] = useState<MoneyAccountRow | null>(null)
  const [creatingTx, setCreatingTx] = useState(false)
  const [creatingTransfer, setCreatingTransfer] = useState(false)
  const [deletingTx, setDeletingTx] = useState<MoneyTransactionRow | null>(null)
  const [busyDelete, setBusyDelete] = useState(false)
  const [deleteError, setDeleteError] = useState('')

  const accountsQuery = useRegister<MoneyAccountRow[]>('accounts?includeArchived=true', true, { staleTime: 15_000 })
  const balanceDay = params.get('asOf') ?? ''
  const historical = useRegister<MoneyAccountRow[]>('accounts?includeArchived=true&asOf=' + balanceDay, Boolean(balanceDay), { staleTime: 15_000 })
  const balances = balanceDay ? historical : accountsQuery
  const balanceAccounts = useMemo(() => balances.data ?? [], [balances.data])
  const accounts = useMemo(() => accountsQuery.data ?? [], [accountsQuery.data])
  const activeAccounts = useMemo(() => accounts.filter((a) => !a.isArchived), [accounts])
  const transferAccounts = useMemo(() => {
    const groups = new Map<string, MoneyAccountRow[]>()
    for (const account of activeAccounts) {
      const key = account.orgId + '/' + account.currency
      const group = groups.get(key)
      if (group) group.push(account)
      else groups.set(key, [account])
    }
    return Array.from(groups.values()).filter((group) => group.length > 1).flat()
  }, [activeAccounts])
  const displayedAccounts = useMemo(
    () => sortMoneyAccounts(showArchived ? balanceAccounts : balanceAccounts.filter((a) => !a.isArchived)),
    [balanceAccounts, showArchived],
  )

  const page = Math.max(1, Number(params.get('page')) || 1)
  const dateRange = normalizeDateRange(params.get('from'), params.get('to'))
  const rawSort = params.get('sort') ?? ''
  const sortValue = validMoneyTxSorts.has(rawSort) ? rawSort : 'day_desc'
  const txFilter = new URLSearchParams()
  for (const key of ['accountId', 'kind', 'q']) {
    const val = params.get(key)
    if (val) txFilter.set(key, val)
  }
  if (dateRange.from) txFilter.set('from', dateRange.from)
  if (dateRange.to) txFilter.set('to', dateRange.to)
  if (sortValue !== 'day_desc') txFilter.set('sort', sortValue)
  txFilter.set('page', String(page))
  const txQuery = useRegister<Page<MoneyTransactionRow>>('money-transactions?' + txFilter)

  const {
    cashTotal,
    bankTotal,
    inTransit,
    hasInTransit,
    showInTransitCol,
    grandTotal,
    hiddenArchivedCount,
    hiddenArchivedBalance,
  } = useMemo(() => computeMoneyAccountTotals(balanceAccounts, showArchived), [balanceAccounts, showArchived])
  const balanceText = (amount: string) => balances.status === 'ready' ? money(amount, 'UAH') : balances.status === 'loading' ? 'Завантаження…' : 'Недоступно'

  const { reload: reloadAccounts } = accountsQuery
  const { reload: reloadHistorical } = historical
  const { reload: reloadTx } = txQuery
  const reloadAll = useCallback(() => {
    reloadAccounts()
    if (balanceDay) reloadHistorical()
    reloadTx()
  }, [balanceDay, reloadAccounts, reloadHistorical, reloadTx])
  const accountFilterOptions = useMemo(() => groupMoneyAccountOptions(accounts, { showOrg: true }), [accounts])

  const updateAsOf = useCallback(
    (nextAsOf: string) => {
      setParams(
        (prev) => {
          const next = new URLSearchParams(prev)
          if (nextAsOf) next.set('asOf', nextAsOf)
          else next.delete('asOf')
          return next
        },
        { replace: true },
      )
    },
    [setParams],
  )

  const updateTxParams = useCallback(
    (patch: Record<string, string | null>, resetPage = true) => {
      setParams(
        (prev) => {
          const next = new URLSearchParams(prev)
          if (resetPage) next.delete('page')
          for (const [key, value] of Object.entries(patch)) {
            if (value) next.set(key, value)
            else next.delete(key)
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
      updateTxParams({ q: nextQuery.trim() || null })
    },
    [updateTxParams],
  )
  const searchInput = useDebouncedSearch(params.get('q') ?? '', commitSearch, 300)

  function updateFilter(key: string, value: string) {
    searchInput.flush()
    updateTxParams({ [key]: value || null })
  }

  function changeDate(field: 'from' | 'to', value: string) {
    searchInput.flush()
    const nextRange = applyDateRangeChange(dateRange.from, dateRange.to, field, value)
    updateTxParams({ from: nextRange.from || null, to: nextRange.to || null })
  }

  const displayedTx = useMemo(() => {
    const items = txQuery.data?.items ?? []
    if (sortValue === 'day_desc' || items.length <= 1) return items
    return [...items].sort((a, b) => {
      switch (sortValue) {
        case 'day_asc':
          return compareDirectional(a.day, b.day, 'asc') || compareDirectional(a.createdAt, b.createdAt, 'asc')
        case 'amount_desc':
          return compareDirectional(parseDecimalValue(a.amount), parseDecimalValue(b.amount), 'desc') || compareDirectional(a.day, b.day, 'desc')
        case 'amount_asc':
          return compareDirectional(parseDecimalValue(a.amount), parseDecimalValue(b.amount), 'asc') || compareDirectional(a.day, b.day, 'desc')
        case 'account_asc':
          return compareDirectional(a.accountTitle, b.accountTitle, 'asc') || compareDirectional(a.day, b.day, 'desc')
        default:
          return 0
      }
    })
  }, [sortValue, txQuery.data?.items])

  const hasTxFilters = Boolean(
    searchInput.text.trim() || params.get('q') || params.has('accountId') || params.has('kind') || dateRange.from || dateRange.to || sortValue !== 'day_desc',
  )

  async function confirmDeleteTx() {
    if (!deletingTx || busyDelete) return
    setBusyDelete(true)
    setDeleteError('')
    try {
      const result = await remove('money-transactions/' + deletingTx.id)
      if (!result.response.ok) {
        if (result.response.status === 404) {
          notifyInfo('Операцію вже прибрано з журналу. Залишки оновлено.')
          setDeletingTx(null)
          reloadAll()
          return
        }
        setDeleteError(problemMessage(result.error, 'Не вдалося скасувати операцію.'))
        return
      }
      notifySuccess(deletingTx.transferPairId ? 'Переказ (обидві операції) скасовано.' : 'Операцію скасовано.')
      setDeletingTx(null)
      reloadAll()
    } catch {
      setDeleteError('Немає зв’язку із сервером.')
    } finally {
      setBusyDelete(false)
    }
  }

  const canEdit = can(PermissionKeys.Accounting.Edit)
  const canPay = can(PermissionKeys.Accounting.Pay)
  const canPost = can(PermissionKeys.Accounting.Post)
  const primaryIsTx = canPay && activeAccounts.length > 0
  const hasMoreMenu =
    (canPay && transferAccounts.length > 0) ||
    (canEdit && primaryIsTx)
  const txPager = (
    <Paginator
      page={page}
      pageSize={50}
      totalPages={txQuery.data && Math.ceil(txQuery.data.total / 50)}
      isLoading={txQuery.isFetching}
      onPageChange={(p) => updateTxParams({ page: p > 1 ? String(p) : null }, false)}
      onRefresh={reloadAll}
    />
  )

  return (
    <Stack gap="sm" className="ledger-workspace doc-register">
      <PageHeader
        title="Каси й рахунки"
        actions={
          <Group gap={6} wrap="nowrap">
            <Group gap={4} wrap="nowrap" className="accounts-asof-header">
              <AppDateInput
                size="xs"
                radius="xl"
                aria-label="Залишки на кінець дня"
                title={balanceDay ? `Залишки станом на ${balanceDay}` : 'Залишки станом на дату (зараз: сьогодні)'}
                w={138}
                value={balanceDay}
                onChange={updateAsOf}
              />
              {balanceDay && (
                <Tooltip label="Поточні залишки">
                  <CloseButton size="xs" aria-label="Поточні залишки" onClick={() => updateAsOf('')} />
                </Tooltip>
              )}
            </Group>
            {hasMoreMenu && (
              <Menu position="bottom-end" shadow="md">
                <Menu.Target>
                  <Button radius="xl" variant="default" leftSection={<IconDots size={16} />} rightSection={<IconChevronDown size={15} />}>
                    Ще
                  </Button>
                </Menu.Target>
                <Menu.Dropdown>
                  {canPay && transferAccounts.length > 0 && (
                    <Menu.Item leftSection={<IconArrowsLeftRight size={15} />} onClick={() => setCreatingTransfer(true)}>
                      Переказ / інкасація
                    </Menu.Item>
                  )}
                  {canEdit && primaryIsTx && (
                    <Menu.Item leftSection={<IconPlus size={15} />} onClick={() => setCreatingAccount(true)}>
                      Додати касу / рахунок
                    </Menu.Item>
                  )}
                </Menu.Dropdown>
              </Menu>
            )}
            {primaryIsTx ? (
              <Button radius="xl" leftSection={<IconArrowDownLeft size={16} />} onClick={() => setCreatingTx(true)}>
                Внесення / витрата
              </Button>
            ) : canEdit ? (
              <Button radius="xl" leftSection={<IconPlus size={16} />} onClick={() => setCreatingAccount(true)}>
                Додати касу / рахунок
              </Button>
            ) : null}
          </Group>
        }
      />

      <div className="work-queues" data-cols={hasInTransit ? 4 : 3} role="region" aria-label="Залишки грошових коштів">
        <div className="metric-tile">
          <MetricLabel icon={IconBuildingBank}>На банківських рахунках</MetricLabel>
          <strong>{balanceText(bankTotal)}</strong>
        </div>
        <div className="metric-tile">
          <MetricLabel icon={IconCash}>У касах (готівка)</MetricLabel>
          <strong>{balanceText(cashTotal)}</strong>
        </div>
        {hasInTransit && (
          <div className="metric-tile">
            <MetricLabel icon={IconArrowsLeftRight}>У дорозі</MetricLabel>
            <strong>{balanceText(inTransit)}</strong>
          </div>
        )}
        <div className="metric-tile">
          <MetricLabel icon={IconArrowsLeftRight}>Усього коштів</MetricLabel>
          <strong>{balanceText(grandTotal)}</strong>
        </div>
      </div>

      <section className="ledger-card money-accounts-card">
        <header className="ledger-card-head">
          <h2>
            <MetricLabel icon={IconBuildingBank}>{showArchived ? 'Каси та рахунки' : 'Активні каси та рахунки'}</MetricLabel>
          </h2>
          <Group gap="xs" wrap="wrap" align="center">
            <Group gap={4} wrap="nowrap" className="accounts-asof-mobile">
              <AppDateInput
                size="xs"
                radius="xl"
                aria-label="Залишки на кінець дня"
                title={balanceDay ? `Залишки станом на ${balanceDay}` : 'Залишки станом на дату (зараз: сьогодні)'}
                w={136}
                value={balanceDay}
                onChange={updateAsOf}
              />
              {balanceDay && (
                <Tooltip label="Поточні залишки">
                  <CloseButton size="xs" aria-label="Поточні залишки" onClick={() => updateAsOf('')} />
                </Tooltip>
              )}
            </Group>
            <Switch
              size="xs"
              label="Показувати архівні"
              checked={showArchived}
              onChange={(e) => setShowArchived(e.currentTarget.checked)}
            />
            {hiddenArchivedCount > 0 && balances.status === 'ready' && (
              <Tooltip label="Натисніть, щоб показати архівні рахунки та врахувати їх у підсумках">
                <Button
                  size="compact-xs"
                  variant="light"
                  color="gray"
                  radius="xl"
                  onClick={() => setShowArchived(true)}
                >
                  Архівні із залишком ({hiddenArchivedCount}): {money(hiddenArchivedBalance, 'UAH')}
                </Button>
              </Tooltip>
            )}
          </Group>
        </header>
        {balances.status !== 'ready' ? (
          <PageState kind={balances.status} onRetry={balances.reload} />
        ) : displayedAccounts.length === 0 ? (
          <PageState
            kind="empty"
            title={
              balanceDay
                ? `На ${balanceDay} ще не було відкритих кас або рахунків`
                : accounts.length
                  ? 'Активних кас і рахунків немає'
                  : 'Ще не створено жодної каси чи банківського рахунку'
            }
            description={
              balanceDay
                ? 'Усі каси й рахунки мають пізнішу дату початкового залишку. Скиньте дату, щоб повернутися до поточних залишків.'
                : 'Додайте основну касу або рахунок ФОП, щоб оплати накладних і замовлень автоматично змінювали баланс коштів.'
            }
            action={
              balanceDay ? (
                <Button variant="default" onClick={() => updateAsOf('')}>
                  Показати поточні залишки
                </Button>
              ) : canEdit ? (
                <Button leftSection={<IconPlus size={15} />} onClick={() => setCreatingAccount(true)}>
                  Додати касу / рахунок
                </Button>
              ) : undefined
            }
          />
        ) : (
          <Grid columns={['Назва', 'Тип', 'Організація', 'IBAN', 'Операцій', 'Початк. дата', 'Початковий залишок', 'Залишок', ...(showInTransitCol ? ['У дорозі'] : []), ...(canEdit ? ['Дії'] : [])]}>
            {displayedAccounts.map((acc) => (
              <Table.Tr key={acc.id} style={acc.isArchived ? { opacity: 0.6 } : undefined}>
                <Table.Td>
                  <Group gap="xs" wrap="nowrap">
                    <Text fw={600} size="sm">{acc.title}</Text>
                    {acc.isArchived && <Badge size="xs" color="gray" variant="light">Архів</Badge>}
                  </Group>
                </Table.Td>
                <Table.Td data-label="Тип">
                  <TableChip tone={acc.kind === 'bank' ? 'document' : 'neutral'} value={acc.kind === 'bank' ? 'Банк' : 'Каса'} />
                </Table.Td>
                <Table.Td data-label="Організація">{acc.organization}</Table.Td>
                <Table.Td data-label="IBAN" className="doc-code">{acc.iban || '—'}</Table.Td>
                <Table.Td data-label="Операцій" className="register-money">{acc.transactionCount}</Table.Td>
                <Table.Td data-label="Початк. дата" className="ledger-number">{acc.openingDay || '—'}</Table.Td>
                <Table.Td data-label="Початковий залишок" className="register-money">
                  {money(acc.openingBalance, acc.currency)}
                </Table.Td>
                <Table.Td data-label="Залишок" className="register-money">
                  <Text fw={700} c={Number(acc.balance) < 0 ? 'red' : undefined}>
                    {money(acc.balance, acc.currency)}
                  </Text>
                </Table.Td>
                {showInTransitCol && (
                  <Table.Td data-label="У дорозі" className="register-money">{money(acc.inTransit, acc.currency)}</Table.Td>
                )}
                {canEdit && (
                  <Table.Td data-label="Дії">
                    <Button size="compact-xs" variant="default" leftSection={<IconPencil size={13} />} onClick={() => setEditingAccount(acc)}>
                      Редагувати
                    </Button>
                  </Table.Td>
                )}
              </Table.Tr>
            ))}
          </Grid>
        )}
      </section>

      <UnallocatedMoney accounts={activeAccounts} onAllocated={reloadAll} />

      <section className="ledger-card money-tx-card">
        <header className="ledger-card-head">
          <h2>
            <MetricLabel icon={IconArrowUpRight}>Журнал руху коштів</MetricLabel>
          </h2>
          {txQuery.data && <span className="ledger-count">Операцій · {txQuery.data.total.toLocaleString('uk-UA')}</span>}
        </header>
        <FilterBar
          label="Фільтри операцій"
          activeCount={[params.get('accountId'), params.get('kind'), dateRange.from, dateRange.to].filter(Boolean).length}
          actions={
            <>
              {hasTxFilters && (
                <Button
                  variant="subtle"
                  size="xs"
                  aria-label="Скинути фільтри"
                  leftSection={<IconFilterOff size={15} />}
                  onClick={() => {
                    searchInput.clear()
                    updateTxParams({ q: null, accountId: null, kind: null, from: null, to: null, sort: null, page: null }, false)
                  }}
                >
                  Скинути
                </Button>
              )}
              {txPager}
            </>
          }
          search={
            <>
              <TextInput
                className="app-filter-wide"
                aria-label="Пошук операцій"
                maxLength={160}
                leftSection={<IconSearch size={16} />}
                rightSection={
                  searchInput.text ? (
                    <CloseButton size="sm" aria-label="Очистити пошук" onClick={searchInput.clear} />
                  ) : undefined
                }
                placeholder="Підстава, категорія, рахунок, коментар"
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
                data={moneyTxSortOptions}
                value={sortValue}
                onChange={(v) => updateFilter('sort', !v || v === 'day_desc' ? '' : v)}
              />
            </>
          }
        >
          <Select
            label="Каса або рахунок"
            clearable
            searchable
            filter={smartOptionsFilter}
            placeholder="Усі"
            value={params.get('accountId')}
            onChange={(v) => updateFilter('accountId', v ?? '')}
            data={accountFilterOptions}
          />
          <Select
            label="Тип операції"
            clearable
            placeholder="Усі"
            value={params.get('kind')}
            onChange={(v) => updateFilter('kind', v ?? '')}
            data={txKindOptions}
          />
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
        </FilterBar>
        {txQuery.status !== 'ready' ? (
          <PageState kind={txQuery.status} onRetry={txQuery.reload} />
        ) : !txQuery.data?.items.length ? (
          <PageState kind="empty" title="Операцій за обраними фільтрами немає" />
        ) : (
          <>
            <Grid columns={['Дата', 'Сума', 'Каса / рахунок', 'Організація', 'Тип', 'Підстава', 'Категорія', 'Автор', ...(canPost ? ['Дії'] : [])]}>
              {displayedTx.map((tx) => {
                const inflow = Number(tx.amount) >= 0
                return (
                  <Table.Tr key={tx.id}>
                    <Table.Td data-label="Дата" className="ledger-number">
                      {tx.day}
                      {tx.valueDay && tx.valueDay !== tx.day && <Text size="xs" c="dimmed">За випискою {tx.valueDay}</Text>}
                    </Table.Td>
                    <Table.Td data-label="Сума" className="register-money">
                      <Text fw={600} c={inflow ? 'teal' : 'red'}>
                        {inflow ? '+' : ''}{money(tx.amount, 'UAH')}
                      </Text>
                    </Table.Td>
                    <Table.Td data-label="Каса / рахунок">
                      <Text size="sm" fw={500}>{tx.accountTitle}</Text>
                    </Table.Td>
                    <Table.Td data-label="Організація">
                      <Text size="sm" c="dimmed">{tx.organization || '—'}</Text>
                    </Table.Td>
                    <Table.Td data-label="Тип">
                      <TableChip tone={inflow ? 'success' : 'neutral'} value={txKindLabels[tx.kind] ?? tx.kind} />
                    </Table.Td>
                    <Table.Td data-label="Підстава">
                      <Text size="sm">{tx.reference}</Text>
                    </Table.Td>
                    <Table.Td data-label="Категорія">
                      <Text size="xs" c={tx.category || tx.note ? undefined : 'dimmed'}>
                        {[tx.category, tx.note].filter(Boolean).join(' · ') || '—'}
                      </Text>
                    </Table.Td>
                    <Table.Td data-label="Автор"><Text size="xs">{tx.createdBy}</Text></Table.Td>
                    {canPost && (
                      <Table.Td data-label="Дії">
                        {tx.canDelete ? (
                          <Button
                            size="compact-xs"
                            variant="subtle"
                            color="red"
                            leftSection={<IconRotateClockwise size={13} />}
                            onClick={() => {
                              setDeleteError('')
                              setDeletingTx(tx)
                            }}
                          >
                            Скасувати
                          </Button>
                        ) : (
                          <Text size="xs" c="dimmed">Через документ</Text>
                        )}
                      </Table.Td>
                    )}
                  </Table.Tr>
                )
              })}
            </Grid>
            <div className="app-table-bottom-pager">{txPager}</div>
          </>
        )}
      </section>

      {creatingAccount && (
        <AccountEditorModal
          close={() => setCreatingAccount(false)}
          saved={() => {
            setCreatingAccount(false)
            reloadAll()
          }}
        />
      )}
      {editingAccount && (
        <AccountEditorModal
          initial={editingAccount}
          close={() => setEditingAccount(null)}
          saved={() => {
            setEditingAccount(null)
            reloadAll()
          }}
        />
      )}
      {creatingTx && (
        <ManualTxModal
          accounts={activeAccounts}
          close={() => setCreatingTx(false)}
          saved={() => {
            setCreatingTx(false)
            reloadAll()
          }}
        />
      )}
      {creatingTransfer && (
        <TransferModal
          accounts={transferAccounts}
          close={() => setCreatingTransfer(false)}
          saved={() => {
            setCreatingTransfer(false)
            reloadAll()
          }}
        />
      )}
      <Modal
        opened={deletingTx !== null}
        onClose={() => { if (!busyDelete) setDeletingTx(null) }}
        title="Скасувати операцію?"
        size="sm"
      >
        <Stack>
          {deletingTx && (
            <Text size="sm">
              Скасувати операцію «{deletingTx.reference}» на суму <b>{money(deletingTx.amount, 'UAH')}</b> від {deletingTx.day}?
              {deletingTx.transferPairId && ' Буде видалено обидві операції переказу.'}
            </Text>
          )}
          {deleteError && <Alert color="red">{deleteError}</Alert>}
          <Group justify="end">
            <Button variant="default" disabled={busyDelete} onClick={() => setDeletingTx(null)}>Назад</Button>
            <Button color="red" loading={busyDelete} onClick={confirmDeleteTx}>Скасувати операцію</Button>
          </Group>
        </Stack>
      </Modal>
    </Stack>
  )
}

function AccountEditorModal({ initial, close, saved }: { initial?: MoneyAccountRow; close: () => void; saved: () => void }) {
  const [opened, setOpened] = useState(true)
  const [done, setDone] = useState(false)
  const refs = useRegister<{ organizations: Ref[] }>('references', !initial)
  const [orgId, setOrgId] = useState<string | null>(initial?.orgId ?? null)
  const [kind, setKind] = useState<string>(initial?.kind ?? 'bank')
  const [title, setTitle] = useState(initial?.title ?? '')
  const [iban, setIban] = useState(initial?.iban ?? '')
  const [openingBalance, setOpeningBalance] = useState(initial?.openingBalance ?? '0.00')
  const [openingDay, setOpeningDay] = useState(initial?.openingDay ?? todayKyiv())
  const [isArchived, setIsArchived] = useState(initial?.isArchived ?? false)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')

  const orgs = refs.data?.organizations ?? []
  const effectiveOrg = orgId ?? (orgs.length === 1 ? orgs[0].id : null)

  async function onSubmit(e: FormEvent) {
    e.preventDefault()
    if (busy) return
    setBusy(true)
    setError('')
    try {
      const result = initial
        ? await save('accounts/' + initial.id, { title, iban: kind === 'bank' ? iban || null : null, isArchived, openingBalance, openingDay }, 'PUT')
        : await save('accounts', { orgId: effectiveOrg, title, kind, iban: kind === 'bank' ? iban || null : null, openingBalance, openingDay }, 'POST')
      if (!result.response.ok) {
        setError(problemMessage(result.error, 'Не вдалося зберегти рахунок або касу.'))
        return
      }
      notifySuccess(initial ? 'Реквізити рахунку оновлено.' : 'Касу / рахунок створено.')
      setDone(true)
      setOpened(false)
    } catch {
      setError('Немає зв’язку із сервером.')
    } finally {
      setBusy(false)
    }
  }

  return (
    <AppEditorModal
      opened={opened}
      onClose={() => { if (!busy) setOpened(false) }}
      onExitTransitionEnd={done ? saved : close}
      size="standard"
      className="ledger-editor"
      title={<MetricLabel icon={IconBuildingBank}>{initial ? 'Редагувати касу / рахунок' : 'Нова каса або рахунок'}</MetricLabel>}
    >
      <form onSubmit={onSubmit}>
        <Stack gap="sm">
          {!initial && (
            <>
              <Select
                label="Організація"
                placeholder="Оберіть організацію"
                required
                searchable
                filter={smartOptionsFilter}
                value={effectiveOrg}
                onChange={setOrgId}
                data={orgs.map((o) => ({ value: o.id, label: o.title }))}
              />
              <SegmentedControl
                value={kind}
                onChange={setKind}
                data={[
                  { value: 'bank', label: 'Банківський рахунок' },
                  { value: 'cash', label: 'Готівкова каса' },
                ]}
              />
            </>
          )}
          <TextInput
            label="Назва"
            placeholder={kind === 'bank' ? 'Наприклад, ФОП ПриватБанк (основний)' : 'Наприклад, Каса магазину (Буча)'}
            required
            maxLength={150}
            value={title}
            onChange={(e) => setTitle(e.currentTarget.value)}
          />
          {kind === 'bank' && (
            <TextInput
              label="IBAN (необов’язково)"
              placeholder="UA000000000000000000000000000"
              maxLength={40}
              value={iban}
              onChange={(e) => setIban(e.currentTarget.value)}
            />
          )}
          <Group grow>
            <TextInput
              label="Початковий залишок, грн"
              type="number"
              step="0.01"
              required
              value={openingBalance}
              onChange={(e) => setOpeningBalance(e.currentTarget.value)}
            />
            <AppDateInput
              label="Дата початкового залишку"
              required
              clearable={false}
              value={openingDay}
              onChange={setOpeningDay}
            />
          </Group>
          {initial && initial.transactionCount > 0 && (
            <Text size="xs" c="dimmed">
              За рахунком уже є операції ({initial.transactionCount}) — дату початкового залишку не можна перенести пізніше за першу операцію.
            </Text>
          )}
          {initial && (
            <Switch
              label="Перенести до архіву (нові операції будуть заблоковані)"
              checked={isArchived}
              onChange={(e) => setIsArchived(e.currentTarget.checked)}
            />
          )}
          {error && <Alert color="red">{error}</Alert>}
          <Group justify="end">
            <Button variant="default" disabled={busy} onClick={() => setOpened(false)}>Скасувати</Button>
            <Button type="submit" loading={busy} disabled={!initial && !effectiveOrg}>Зберегти</Button>
          </Group>
        </Stack>
      </form>
    </AppEditorModal>
  )
}

function ManualTxModal({ accounts, close, saved }: { accounts: MoneyAccountRow[]; close: () => void; saved: () => void }) {
  const [id] = useState(() => crypto.randomUUID())
  const [kind, setKind] = useState<'income' | 'expense'>('expense')
  const [accountId, setAccountId] = useState<string | null>(accounts[0]?.id ?? null)
  const [day, setDay] = useState(todayKyiv)
  const [amount, setAmount] = useState('')
  const [expenseCategoryId, setExpenseCategoryId] = useState<string | null>(null)
  const [category, setCategory] = useState('')
  const [reference, setReference] = useState('')
  const [note, setNote] = useState('')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')

  const { can } = usePermissions()
  const canViewExpenses = can(PermissionKeys.Finance.ViewExpenses)
  const categoriesQuery = useRegister<ExpenseCategoryRow[]>('expense-categories', kind === 'expense' && canViewExpenses)
  const expenseCategories = categoriesQuery.data ?? []
  const selectedCat = expenseCategories.find((c) => c.id === expenseCategoryId)
  const selected = accounts.find((a) => a.id === accountId)

  async function onSubmit(e: FormEvent) {
    e.preventDefault()
    if (busy || !accountId) return
    setBusy(true)
    setError('')
    try {
      const effectiveCategory = kind === 'expense' && canViewExpenses ? selectedCat?.title ?? null : category.trim() || null
      const effectiveRef = reference.trim() || (kind === 'expense' ? effectiveCategory ?? '' : '')
      const result = await save('money-transactions', {
        id,
        accountId,
        day,
        kind,
        amount,
        category: effectiveCategory,
        expenseCategoryId: kind === 'expense' && canViewExpenses ? expenseCategoryId : null,
        reference: effectiveRef,
        note: note.trim() || null,
      })
      if (!result.response.ok) {
        setError(problemMessage(result.error, 'Не вдалося зареєструвати операцію.'))
        return
      }
      notifySuccess(kind === 'income' ? 'Внесення коштів проведено.' : 'Витрату коштів проведено.')
      saved()
    } catch {
      setError('Немає зв’язку із сервером.')
    } finally {
      setBusy(false)
    }
  }

  return (
    <Modal opened onClose={() => { if (!busy) close() }} title="Внесення або витрата коштів" size="md">
      <form onSubmit={onSubmit}>
        <Stack gap="sm">
          <SegmentedControl
            value={kind}
            onChange={(v) => setKind(v as 'income' | 'expense')}
            data={[
              { value: 'expense', label: 'Витрата (−)' },
              { value: 'income', label: 'Внесення (+)' },
            ]}
          />
          {kind === 'expense' && canViewExpenses ? (
            <Select
              label="Стаття витрат"
              placeholder="Оберіть статтю з конструктора"
              clearable
              searchable
              filter={smartOptionsFilter}
              value={expenseCategoryId}
              onChange={(val) => {
                setExpenseCategoryId(val)
                const cat = expenseCategories.find((c) => c.id === val)
                if (cat?.defaultAccountId && accounts.some((a) => a.id === cat.defaultAccountId)) {
                  setAccountId(cat.defaultAccountId)
                }
              }}
              data={expenseCategories.map((c) => ({
                value: c.id,
                label: c.isOwnerDraw ? `${c.title} (власні потреби)` : c.title,
              }))}
            />
          ) : (
            <TextInput
              label="Категорія (необов’язково)"
              placeholder={kind === 'expense' ? 'Оренда, доставка, витратні матеріали…' : 'Внесення власника, повернення авансу…'}
              maxLength={80}
              value={category}
              onChange={(e) => setCategory(e.currentTarget.value)}
            />
          )}
          <Select
            label="Каса або рахунок"
            required
            searchable
            filter={smartOptionsFilter}
            value={accountId}
            onChange={setAccountId}
            data={groupMoneyAccountOptions(accounts, { showBalance: true })}
          />
          <Group grow>
            <TextInput
              label="Сума, грн"
              type="number"
              required
              min="0.01"
              step="0.01"
              value={amount}
              onChange={(e) => setAmount(e.currentTarget.value)}
            />
            <AppDateInput
              label="Дата"
              required
              clearable={false}
              min={selected?.openingDay}
              value={day}
              onChange={setDay}
            />
          </Group>
          <TextInput
            label={kind === 'expense' && selectedCat ? 'Підстава / документ (необов’язково)' : 'Підстава / документ'}
            placeholder={kind === 'expense' && selectedCat ? selectedCat.title : 'Номер квитанції або короткий опис'}
            required={kind !== 'expense' || !selectedCat}
            maxLength={150}
            value={reference}
            onChange={(e) => setReference(e.currentTarget.value)}
          />
          <Textarea
            label="Коментар (необов’язково)"
            maxLength={300}
            autosize
            minRows={2}
            value={note}
            onChange={(e) => setNote(e.currentTarget.value)}
          />
          {error && <Alert color="red">{error}</Alert>}
          <Group justify="end">
            <Button variant="default" disabled={busy} onClick={close}>Скасувати</Button>
            <Button type="submit" loading={busy} disabled={!accountId}>Провести</Button>
          </Group>
        </Stack>
      </form>
    </Modal>
  )
}

function TransferModal({ accounts, close, saved }: { accounts: MoneyAccountRow[]; close: () => void; saved: () => void }) {
  const [id] = useState(() => crypto.randomUUID())
  const [fromAccountId, setFrom] = useState<string | null>(accounts[0]?.id ?? null)
  const [toAccountId, setTo] = useState<string | null>(() => {
    const first = accounts[0]
    if (!first) return null
    return accounts.find((a) => a.orgId === first.orgId && a.currency === first.currency && a.id !== first.id)?.id ?? null
  })
  const [day, setDay] = useState(todayKyiv)
  const [amount, setAmount] = useState('')
  const [reference, setReference] = useState('Інкасація / переказ між рахунками')
  const [note, setNote] = useState('')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')

  const fromAcc = accounts.find((a) => a.id === fromAccountId)
  const destinations = accounts.filter((a) => a.orgId === fromAcc?.orgId && a.currency === fromAcc.currency && a.id !== fromAcc.id)
  const toAcc = destinations.find((a) => a.id === toAccountId)
  const minDay = [fromAcc?.openingDay, toAcc?.openingDay].filter(Boolean).sort().at(-1)

  async function onSubmit(e: FormEvent) {
    e.preventDefault()
    if (busy || !fromAcc || !toAcc) return
    setBusy(true)
    setError('')
    try {
      const result = await save('money-transfers', {
        id,
        fromAccountId: fromAcc.id,
        toAccountId: toAcc.id,
        day,
        amount,
        reference,
        note: note.trim() || null,
      })
      if (!result.response.ok) {
        setError(problemMessage(result.error, 'Не вдалося провести переказ.'))
        return
      }
      notifySuccess('Переказ між рахунками проведено.')
      saved()
    } catch {
      setError('Немає зв’язку із сервером.')
    } finally {
      setBusy(false)
    }
  }

  return (
    <Modal opened onClose={() => { if (!busy) close() }} title="Переказ / інкасація між рахунками" size="md">
      <form onSubmit={onSubmit}>
        <Stack gap="sm">
          <Select
            label="Звідки списати"
            required
            searchable
            filter={smartOptionsFilter}
            value={fromAccountId}
            onChange={(nextFromId) => {
              setFrom(nextFromId)
              const nextFrom = accounts.find((a) => a.id === nextFromId)
              const nextDestinations = nextFrom
                ? accounts.filter((a) => a.orgId === nextFrom.orgId && a.currency === nextFrom.currency && a.id !== nextFrom.id)
                : []
              setTo(nextDestinations.length === 1 ? nextDestinations[0].id : null)
            }}
            data={groupMoneyAccountOptions(accounts, { showOrg: true, showBalance: true })}
          />
          <Select
            label="Куди зарахувати"
            required
            searchable
            filter={smartOptionsFilter}
            value={toAcc?.id ?? null}
            onChange={setTo}
            data={groupMoneyAccountOptions(destinations, { showBalance: true })}
          />
          <Group grow>
            <TextInput
              label="Сума, грн"
              type="number"
              required
              min="0.01"
              step="0.01"
              value={amount}
              onChange={(e) => setAmount(e.currentTarget.value)}
            />
            <AppDateInput
              label="Дата"
              required
              clearable={false}
              min={minDay}
              value={day}
              onChange={setDay}
            />
          </Group>
          <TextInput
            label="Підстава"
            required
            maxLength={150}
            value={reference}
            onChange={(e) => setReference(e.currentTarget.value)}
          />
          <Textarea
            label="Коментар (необов’язково)"
            maxLength={300}
            autosize
            minRows={2}
            value={note}
            onChange={(e) => setNote(e.currentTarget.value)}
          />
          {error && <Alert color="red">{error}</Alert>}
          <Group justify="end">
            <Button variant="default" disabled={busy} onClick={close}>Скасувати</Button>
            <Button type="submit" loading={busy} disabled={!fromAcc || !toAcc}>
              Провести переказ
            </Button>
          </Group>
        </Stack>
      </form>
    </Modal>
  )
}
