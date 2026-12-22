import {
  ActionIcon,
  Alert,
  Autocomplete,
  Badge,
  Button,
  CloseButton,
  Group,
  Menu,
  Modal,
  Progress,
  SegmentedControl,
  Select,
  Stack,
  Switch,
  Table,
  Text,
  TextInput,
  Textarea,
  Tooltip,
} from '@mantine/core'
import {
  IconArrowDown,
  IconArrowUp,
  IconArrowsSort,
  IconCalendarRepeat,
  IconCheck,
  IconChevronDown,
  IconChevronRight,
  IconDots,
  IconDownload,
  IconFilterOff,
  IconPencil,
  IconPlus,
  IconPrinter,
  IconReceipt,
  IconRotateClockwise,
  IconSearch,
  IconTarget,
  IconTrash,
  IconTrendingUp,
  IconUserDollar,
} from '@tabler/icons-react'
import { searchRecords, ukCompare } from '@polivalko/shared/lib/searchEngine'
import { AppDateInput } from '@/shared/ui/AppDateInput'
import { Fragment, memo, useCallback, useDeferredValue, useEffect, useMemo, useState, type FormEvent } from 'react'
import { useSearchParams } from 'react-router-dom'
import { usePermissions } from '@/features/auth'
import { problemMessage } from '@/shared/api/problem'
import { invalidateApiCache } from '@/shared/api/useApiQuery'
import { PermissionKeys } from '@/shared/auth/permissionKeys'
import { smartOptionsFilter } from '@/shared/lib/smartSelect'
import { useDebouncedSearch } from '@/shared/lib/useDebouncedSearch'
import { AppEditorModal } from '@/shared/ui/AppEditorModal'
import { DateRangeFilter } from '@/shared/ui/DateRangeFilter'
import { DocumentLink } from '@/shared/ui/DocumentLink'
import { FilterBar } from '@/shared/ui/FilterBar'
import { MetricLabel } from '@/shared/ui/MetricCard'
import { notifyError, notifyInfo, notifySuccess } from '@/shared/ui/notify'
import { PageHeader } from '@/shared/ui/PageHeader'
import { PageState } from '@/shared/ui/PageState'
import { TableChip } from '@/shared/ui/TableChip'
import {
  compareDirectional,
  normalizeDateRange,
  parseDecimalValue,
  utcMonthRange,
  utcQuarterRange,
} from './lib/accountingSearch'
import { groupMoneyAccountOptions, type MoneyAccountRow } from './MoneyAccounts'
import { Grid } from './RegisterTable'
import { money, remove, save, useRegister, type Ref } from './api'
import './expenses.css'

export type ExpenseCategoryRow = {
  id: string
  title: string
  groupName: string
  isOwnerDraw: boolean
  isRecurring: boolean
  monthlyPlan: string
  defaultAccountId: string | null
  defaultAccountTitle: string | null
  sortOrder: number
  isArchived: boolean
  transactionCount: number
}

type ExpenseReportTx = {
  id: string
  day: string
  source: 'account' | 'direct_cash' | string
  accountId: string | null
  accountTitle: string
  organization: string
  amount: string
  reference: string
  note: string | null
  categoryText: string | null
  createdBy: string
  canDelete: boolean
}

type ExpenseReportRow = {
  categoryId: string | null
  title: string
  groupName: string
  isOwnerDraw: boolean
  isRecurring: boolean
  monthlyPlan: string
  defaultAccountId: string | null
  defaultAccountTitle: string | null
  isArchived: boolean
  actual: string
  transactionCount: number
  sharePercent: string
  transactions: ExpenseReportTx[]
}

type ExpenseReport = {
  from: string
  to: string
  month: string | null
  operatingTotal: string
  ownerDrawTotal: string
  grandTotal: string
  accountExpensesTotal: string
  directCashTotal: string
  categoryPlanTotal: string
  monthPlanTarget: string | null
  effectivePlan: string
  grossProfitManual: string | null
  salesRevenue: string
  planNote: string | null
  rows: ExpenseReportRow[]
}

const DIRECT_CASH = '__direct_cash__'
const DIRECT_CASH_LABEL = 'Необоротні кошти (поза касами)'

const DEFAULT_GROUPS = [
  'Приміщення',
  'Зарплати',
  'Податки',
  'Магазин і доставки',
  'Сервіси й банк',
  'Операційні',
  'Власні потреби',
]

export function computeExpenseTableFooter(params: {
  visibleRows: Array<{ transactionCount: number; monthlyPlan: string; actual: string; isArchived: boolean }>
  allRows: Array<{ transactionCount: number }>
  isFiltered: boolean
  reportTotal: string
  reportPlan?: string
}): {
  transactionCount: number
  planTotal: string
  actualTotal: string
  shareText: string
} {
  const { visibleRows, allRows, isFiltered, reportTotal, reportPlan } = params
  const reportTotalCents = Math.round((Number(reportTotal) || 0) * 100)
  if (!isFiltered) {
    return {
      transactionCount: allRows.reduce((s, r) => s + r.transactionCount, 0),
      planTotal: reportPlan ?? '0.00',
      actualTotal: reportTotal,
      shareText: reportTotalCents > 0 ? '100%' : '—',
    }
  }
  const transactionCount = visibleRows.reduce((s, r) => s + r.transactionCount, 0)
  const planCents = visibleRows.reduce(
    (s, r) => s + (!r.isArchived ? Math.round((Number(r.monthlyPlan) || 0) * 100) : 0),
    0,
  )
  const actualCents = visibleRows.reduce((s, r) => s + Math.round((Number(r.actual) || 0) * 100), 0)
  const shareText =
    actualCents > 0 && reportTotalCents > 0 ? `${((actualCents / reportTotalCents) * 100).toFixed(1)}%` : '—'
  return {
    transactionCount,
    planTotal: (planCents / 100).toFixed(2),
    actualTotal: (actualCents / 100).toFixed(2),
    shareText,
  }
}

export function computeSwapCategoryOrders<T extends { id: string; sortOrder: number }>(
  list: T[],
  index: number,
  delta: -1 | 1,
): Array<{ item: T; sortOrder: number }> {
  const targetIndex = index + delta
  if (index < 0 || index >= list.length || targetIndex < 0 || targetIndex >= list.length) return []
  const current = list[index]
  const neighbor = list[targetIndex]
  if (current.sortOrder !== neighbor.sortOrder) {
    return [
      { item: current, sortOrder: neighbor.sortOrder },
      { item: neighbor, sortOrder: current.sortOrder },
    ]
  }
  const reordered = [...list]
  reordered[index] = neighbor
  reordered[targetIndex] = current
  const updates: Array<{ item: T; sortOrder: number }> = []
  for (let i = 0; i < reordered.length; i++) {
    const nextOrder = (i + 1) * 10
    if (reordered[i].sortOrder !== nextOrder) {
      updates.push({ item: reordered[i], sortOrder: nextOrder })
    }
  }
  return updates
}

const kyivDateFmt = new Intl.DateTimeFormat('sv-SE', { timeZone: 'Europe/Kyiv' })

function todayKyiv() {
  return kyivDateFmt.format(new Date())
}

function currentMonthRange() {
  const [y, m] = todayKyiv().split('-').map(Number)
  return utcMonthRange(y, m - 1)
}

function prevMonthRange() {
  const [y, m] = todayKyiv().split('-').map(Number)
  return m === 1 ? utcMonthRange(y - 1, 11) : utcMonthRange(y, m - 2)
}

function currentQuarterRange() {
  const [y, m] = todayKyiv().split('-').map(Number)
  return utcQuarterRange(y, m)
}

function currentYearRange() {
  const [y] = todayKyiv().split('-').map(Number)
  return { from: `${y}-01-01`, to: `${y}-12-31` }
}

const expenseRowSortOptions = [
  { value: 'default', label: 'Порядок конструктора' },
  { value: 'actual_desc', label: 'Факт: більші спочатку' },
  { value: 'actual_asc', label: 'Факт: менші спочатку' },
  { value: 'plan_desc', label: 'План: більші спочатку' },
  { value: 'title_asc', label: 'Назва (А → Я)' },
  { value: 'title_desc', label: 'Назва (Я → А)' },
  { value: 'count_desc', label: 'Операцій: більше → менше' },
]
const validExpenseRowSorts = new Set(expenseRowSortOptions.map((o) => o.value))

function formatDayUk(iso: string) {
  const [y, m, d] = iso.split('-')
  return y && m && d ? `${d}.${m}.${y}` : iso
}

function exportReportCsv(report: ExpenseReport) {
  const neutralizeFormula = (value: string) => (/^[\t\r\n ]*[=+\-@]/.test(value) ? `'${value}` : value)
  const escape = (value: string) => `"${neutralizeFormula(value).replace(/"/g, '""')}"`
  const header = ['Розділ', 'Група', 'Стаття витрат', 'Операцій', 'План, грн', 'Факт, грн', 'Частка %']
  const lines = [header.map(escape).join(';')]
  for (const row of report.rows) {
    if (Number(row.actual) === 0 && Number(row.monthlyPlan) === 0) continue
    lines.push(
      [
        row.isOwnerDraw ? 'Власні потреби' : 'Операційні витрати',
        row.groupName,
        row.title,
        String(row.transactionCount),
        row.monthlyPlan,
        row.actual,
        row.sharePercent,
      ]
        .map(escape)
        .join(';'),
    )
  }
  lines.push(['', '', 'Усього операційних витрат', '', report.effectivePlan, report.operatingTotal, '100.0'].map(escape).join(';'))
  if (Number(report.ownerDrawTotal) > 0) {
    lines.push(['', '', 'Усього власних потреб', '', '', report.ownerDrawTotal, ''].map(escape).join(';'))
    lines.push(['', '', 'Усього витрат (разом)', '', '', report.grandTotal, ''].map(escape).join(';'))
  }
  if (report.grossProfitManual) {
    const net = (Number(report.grossProfitManual) - Number(report.operatingTotal)).toFixed(2)
    lines.push(['', '', 'Валовий прибуток (В.П.)', '', '', report.grossProfitManual, ''].map(escape).join(';'))
    lines.push(['', '', 'Чистий залишок (В.П. − Операційні)', '', '', net, ''].map(escape).join(';'))
  }
  const blob = new Blob(['\uFEFF' + lines.join('\r\n')], { type: 'text/csv;charset=utf-8' })
  const url = URL.createObjectURL(blob)
  const link = document.createElement('a')
  const safeFrom = String(report.from ?? '').replace(/[^0-9-]/g, '') || 'from'
  const safeTo = String(report.to ?? '').replace(/[^0-9-]/g, '') || 'to'
  link.href = url
  link.download = `vytraty-${safeFrom}_${safeTo}.csv`
  link.click()
  URL.revokeObjectURL(url)
}

export function ExpensesPage() {
  const { can } = usePermissions()
  return can(PermissionKeys.Finance.ViewExpenses) ? <ExpenseReportPage /> : <ExpenseEntryPage />
}

function ExpenseEntryPage() {
  const query = useRegister<Pick<ExpenseCategoryRow, 'id' | 'title'>[]>('expenses/entry-options')
  return (
    <Stack gap="sm" className="ledger-workspace doc-register exp-page">
      <PageHeader title="Витрати" />
      <Text size="sm" c="dimmed">Внесення витрат поза касою. Залишки на рахунках не зміняться.</Text>
      {query.data?.length ? (
        <QuickExpenseStrip categories={query.data} accounts={[]} defaultDay={todayKyiv()} onSaved={query.reload} />
      ) : (
        <PageState kind={query.status === 'ready' ? 'empty' : query.status}
          title={query.status === 'ready' ? 'Немає активних статей витрат. Зверніться до адміністратора.' : undefined}
          onRetry={query.reload} />
      )}
    </Stack>
  )
}

function ExpenseReportPage() {
  const { can } = usePermissions()
  const [params, setParams] = useSearchParams()
  const mode = params.get('tab') === 'builder' ? 'builder' : 'report'
  const defRange = useMemo(() => currentMonthRange(), [])
  const normalizedRange = normalizeDateRange(params.get('from') || defRange.from, params.get('to') || defRange.to)
  const from = normalizedRange.from || defRange.from
  const to = normalizedRange.to || defRange.to
  const org = params.get('org') || ''
  const sourceFilter = params.get('sourceFilter') || ''
  const rawSort = params.get('sort') || ''
  const sortValue = validExpenseRowSorts.has(rawSort) ? rawSort : 'default'

  const [showZero, setShowZero] = useState(false)
  const [showArchivedCats, setShowArchivedCats] = useState(false)
  const [checklistOpen, setChecklistOpen] = useState(false)
  const [expanded, setExpanded] = useState<Record<string, boolean>>({})
  const [addingExpense, setAddingExpense] = useState<{
    categoryId?: string
    accountId?: string
    amount?: string
    reference?: string
  } | null>(null)
  const [editingTx, setEditingTx] = useState<{ tx: ExpenseReportTx; categoryId: string | null } | null>(null)
  const [editingCategory, setEditingCategory] = useState<ExpenseCategoryRow | 'new' | null>(null)
  const [planModalOpen, setPlanModalOpen] = useState(false)
  const [deletingTx, setDeletingTx] = useState<ExpenseReportTx | null>(null)
  const [busyDeleteTx, setBusyDeleteTx] = useState(false)
  const [deleteTxError, setDeleteTxError] = useState('')
  const [assigningTxId, setAssigningTxId] = useState<string | null>(null)

  const canViewAccounts = can(PermissionKeys.Finance.ViewAccounts)
  const canManage = can(PermissionKeys.Finance.ManageExpenses)
  const canPay = can(PermissionKeys.Accounting.Pay)
  const canPost = can(PermissionKeys.Accounting.Post)
  const canSpendFromAccount = canViewAccounts && canPay

  const reportFilter = new URLSearchParams({ from, to })
  if (org) reportFilter.set('org', org)
  if (sourceFilter === DIRECT_CASH) reportFilter.set('source', 'direct_cash')
  else if (sourceFilter) reportFilter.set('accountId', sourceFilter)

  const reportQuery = useRegister<ExpenseReport>('expenses/report?' + reportFilter, mode === 'report', { staleTime: 30_000 })
  const categoriesQuery = useRegister<ExpenseCategoryRow[]>('expense-categories?includeArchived=true', true, { staleTime: 60_000 })
  const accountsQuery = useRegister<MoneyAccountRow[]>('accounts?includeArchived=false', canViewAccounts, { staleTime: 60_000 })
  const refsQuery = useRegister<{ organizations: Ref[] }>('references')

  const accounts = useMemo(() => (accountsQuery.data ?? []).filter((a) => !a.isArchived), [accountsQuery.data])
  const orgAccounts = useMemo(() => (org ? accounts.filter((a) => a.orgId === org) : accounts), [accounts, org])
  const spendAccounts = useMemo(() => (canSpendFromAccount ? accounts : []), [canSpendFromAccount, accounts])
  const categories = useMemo(() => categoriesQuery.data ?? [], [categoriesQuery.data])
  const activeCategories = useMemo(() => categories.filter((c) => !c.isArchived), [categories])
  const activeCategorySelectOptions = useMemo(
    () => activeCategories.map((c) => ({ value: c.id, label: c.title })),
    [activeCategories],
  )
  const organizations = useMemo(() => refsQuery.data?.organizations ?? [], [refsQuery.data])
  const orgSelectOptions = useMemo(
    () => organizations.map((o) => ({ value: o.id, label: o.title })),
    [organizations],
  )
  const sourceSelectOptions = useMemo(
    () =>
      groupMoneyAccountOptions(orgAccounts, {
        directCash: { value: DIRECT_CASH, label: DIRECT_CASH_LABEL },
      }),
    [orgAccounts],
  )

  const groupSuggestions = useMemo(() => {
    const set = new Set(DEFAULT_GROUPS)
    for (const c of categories) if (c.groupName.trim()) set.add(c.groupName.trim())
    return Array.from(set)
  }, [categories])

  const updateParams = useCallback(
    (patch: Record<string, string | null>) => {
      setParams(
        (prev) => {
          const next = new URLSearchParams(prev)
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
      updateParams({ q: nextQuery.trim() || null })
    },
    [updateParams],
  )
  const searchInput = useDebouncedSearch(params.get('q') ?? '', commitSearch, 300)
  const activeQuery = useDeferredValue(searchInput.text.trim())

  // Clear stale account sourceFilter if switching org leaves an account from a different org
  useEffect(() => {
    if (!org || !sourceFilter || sourceFilter === DIRECT_CASH || accountsQuery.status !== 'ready') return
    if (!accounts.some((a) => a.id === sourceFilter && a.orgId === org)) {
      updateParams({ sourceFilter: null })
    }
  }, [accounts, accountsQuery.status, org, sourceFilter, updateParams])

  const { reload: reloadReport } = reportQuery
  const { reload: reloadCategories } = categoriesQuery
  const { reload: reloadAccounts } = accountsQuery

  const reloadAll = useCallback(() => {
    invalidateApiCache('accounting:expenses/report?')
    if (mode === 'report') reloadReport()
    reloadCategories()
    if (canViewAccounts) reloadAccounts()
  }, [canViewAccounts, mode, reloadAccounts, reloadCategories, reloadReport])

  const reloadBuilderCategories = useCallback(() => {
    invalidateApiCache('accounting:expenses/report?')
    reloadCategories()
  }, [reloadCategories])

  async function confirmDeleteTx() {
    if (!deletingTx || busyDeleteTx) return
    setBusyDeleteTx(true)
    setDeleteTxError('')
    try {
      const endpoint = deletingTx.source === 'direct_cash'
        ? 'expenses/direct/' + deletingTx.id
        : 'money-transactions/' + deletingTx.id
      const result = await remove(endpoint)
      if (!result.response.ok) {
        if (result.response.status === 404) {
          notifyInfo('Витрату вже прибрано з журналу.')
          setDeletingTx(null)
          reloadAll()
          return
        }
        setDeleteTxError(problemMessage(result.error, 'Не вдалося скасувати витрату.'))
        return
      }
      notifySuccess(
        deletingTx.source === 'direct_cash'
          ? 'Необоротну витрату видалено.'
          : 'Витрату скасовано, залишок рахунку оновлено.',
      )
      setDeletingTx(null)
      reloadAll()
    } catch {
      setDeleteTxError('Немає зв’язку із сервером.')
    } finally {
      setBusyDeleteTx(false)
    }
  }

  async function assignCategory(tx: ExpenseReportTx, expenseCategoryId: string | null) {
    setAssigningTxId(tx.id)
    try {
      const endpoint = tx.source === 'direct_cash'
        ? 'expenses/direct/' + tx.id + '/expense-category'
        : 'money-transactions/' + tx.id + '/expense-category'
      const result = await save(endpoint, { expenseCategoryId }, 'PUT')
      if (result.response.ok) {
        notifySuccess('Статтю витрати оновлено.')
        reloadAll()
      } else {
        notifyError(problemMessage(result.error, 'Не вдалося оновити статтю витрати.'))
      }
    } catch {
      notifyError('Немає зв’язку із сервером.')
    } finally {
      setAssigningTxId(null)
    }
  }

  const report = reportQuery.data
  const operatingRows = useMemo(() => (report?.rows ?? []).filter((r) => !r.isOwnerDraw), [report])
  const ownerDrawRows = useMemo(() => (report?.rows ?? []).filter((r) => r.isOwnerDraw), [report])
  const hasAnyExpenses = Number(report?.grandTotal ?? 0) > 0
  const effectiveShowZero = showZero || !hasAnyExpenses

  const filterAndSortExpenseRows = useCallback(
    (rows: ExpenseReportRow[], includePlanInNonZero: boolean) => {
      const base = activeQuery
        ? rows
        : rows.filter((r) => effectiveShowZero || Number(r.actual) > 0 || (includePlanInNonZero && Number(r.monthlyPlan) > 0))
      const matched = activeQuery
        ? searchRecords(base, activeQuery, {
            fields: [
              { name: 'title', weight: 10, value: (r) => r.title },
              { name: 'txReference', weight: 8, value: (r) => r.transactions.map((t) => t.reference) },
              { name: 'groupName', weight: 7, value: (r) => r.groupName },
              { name: 'txNote', weight: 6, value: (r) => r.transactions.map((t) => t.note) },
              { name: 'txAccount', weight: 6, value: (r) => r.transactions.map((t) => t.accountTitle) },
              { name: 'defaultAccount', weight: 5, value: (r) => r.defaultAccountTitle },
              { name: 'txCategory', weight: 5, value: (r) => r.transactions.map((t) => t.categoryText) },
            ],
            tieBreaker: (a, b) => ukCompare(a.title, b.title),
          }).map((m) => m.item)
        : base
      if (sortValue === 'default' || matched.length <= 1) return matched
      return [...matched].sort((a, b) => {
        switch (sortValue) {
          case 'actual_desc':
            return compareDirectional(parseDecimalValue(a.actual), parseDecimalValue(b.actual), 'desc') || ukCompare(a.title, b.title)
          case 'actual_asc':
            return compareDirectional(parseDecimalValue(a.actual), parseDecimalValue(b.actual), 'asc') || ukCompare(a.title, b.title)
          case 'plan_desc':
            return compareDirectional(parseDecimalValue(a.monthlyPlan), parseDecimalValue(b.monthlyPlan), 'desc') || ukCompare(a.title, b.title)
          case 'title_asc':
            return compareDirectional(a.title, b.title, 'asc')
          case 'title_desc':
            return compareDirectional(a.title, b.title, 'desc')
          case 'count_desc':
            return compareDirectional(a.transactionCount, b.transactionCount, 'desc') || ukCompare(a.title, b.title)
          default:
            return 0
        }
      })
    },
    [activeQuery, effectiveShowZero, sortValue],
  )

  const visibleOperating = useMemo(
    () => filterAndSortExpenseRows(operatingRows, true),
    [filterAndSortExpenseRows, operatingRows],
  )
  const visibleOwnerDraw = useMemo(
    () => filterAndSortExpenseRows(ownerDrawRows, false),
    [filterAndSortExpenseRows, ownerDrawRows],
  )
  const isSearchFiltered = Boolean(activeQuery)
  const operatingFooter = useMemo(
    () =>
      computeExpenseTableFooter({
        visibleRows: visibleOperating,
        allRows: operatingRows,
        isFiltered: isSearchFiltered,
        reportTotal: report?.operatingTotal ?? '0.00',
        reportPlan: report?.effectivePlan ?? '0.00',
      }),
    [visibleOperating, operatingRows, isSearchFiltered, report?.operatingTotal, report?.effectivePlan],
  )
  const ownerDrawFooter = useMemo(
    () =>
      computeExpenseTableFooter({
        visibleRows: visibleOwnerDraw,
        allRows: ownerDrawRows,
        isFiltered: isSearchFiltered,
        reportTotal: report?.ownerDrawTotal ?? '0.00',
      }),
    [visibleOwnerDraw, ownerDrawRows, isSearchFiltered, report?.ownerDrawTotal],
  )
  const hasReportFilters = Boolean(
    activeQuery || params.get('q') || org || sourceFilter || sortValue !== 'default' || from !== defRange.from || to !== defRange.to,
  )

  const recurringRows = useMemo(() => operatingRows.filter((r) => r.isRecurring && !r.isArchived), [operatingRows])
  const recurringPaidCount = useMemo(() => recurringRows.filter((r) => Number(r.actual) > 0).length, [recurringRows])

  const operatingNum = Number(report?.operatingTotal ?? 0)
  const planNum = Number(report?.effectivePlan ?? 0)
  const ownerDrawNum = Number(report?.ownerDrawTotal ?? 0)
  const gpNum = report?.grossProfitManual != null ? Number(report.grossProfitManual) : null
  const planAction = gpNum != null || report?.monthPlanTarget != null ? 'Змінити план і валовий прибуток' : 'Задати план і валовий прибуток'
  const netResult = gpNum != null ? gpNum - operatingNum : null
  const planDiff = planNum > 0 ? planNum - operatingNum : null
  const planPercent = planNum > 0 ? Math.min(100, Math.round((operatingNum / planNum) * 100)) : 0

  const periodPresets = useMemo(
    () => [
      { label: 'Цей місяць', range: currentMonthRange() },
      { label: 'Минулий місяць', range: prevMonthRange() },
      { label: 'Квартал', range: currentQuarterRange() },
      { label: 'Рік', range: currentYearRange() },
    ],
    [],
  )

  return (
    <Stack gap="sm" className="ledger-workspace doc-register exp-page">
      <PageHeader
        title="Витрати"
        actions={
          <Group gap="xs" wrap="wrap">
            <SegmentedControl
              className="page-mode-switch"
              aria-label="Режим витрат"
              value={mode}
              data={[
                { value: 'report', label: 'Звіт і внесення' },
                { value: 'builder', label: 'Конструктор статей' },
              ]}
              onChange={(value) => updateParams({ tab: value === 'builder' ? 'builder' : null })}
            />
            {mode === 'report' && report && (
              <Menu position="bottom-end" shadow="md">
                <Menu.Target>
                  <Button radius="xl" variant="default" leftSection={<IconDots size={16} />} rightSection={<IconChevronDown size={15} />}>
                    Ще
                  </Button>
                </Menu.Target>
                <Menu.Dropdown>
                  {canManage && report.month && (
                    <Menu.Item leftSection={<IconTarget size={15} />} onClick={() => setPlanModalOpen(true)}>
                      План і В.П. за місяць
                    </Menu.Item>
                  )}
                  <Menu.Item leftSection={<IconPrinter size={15} />} onClick={() => window.print()}>
                    Друкувати звіт (А4)
                  </Menu.Item>
                  <Menu.Item leftSection={<IconDownload size={15} />} onClick={() => exportReportCsv(report)}>
                    Експорт CSV
                  </Menu.Item>
                </Menu.Dropdown>
              </Menu>
            )}
            {mode === 'builder' && canManage && (
              <Button radius="xl" leftSection={<IconPlus size={16} />} onClick={() => setEditingCategory('new')}>
                Нова стаття
              </Button>
            )}
            {mode === 'report' && canManage && (
              <Button radius="xl" leftSection={<IconPlus size={16} />} onClick={() => setAddingExpense({})}>
                Витрата
              </Button>
            )}
          </Group>
        }
      />

      {mode === 'builder' ? (
        <CategoryBuilderSection
          categories={categories}
          showArchived={showArchivedCats}
          onToggleArchived={setShowArchivedCats}
          canEdit={canManage}
          loading={categoriesQuery.status !== 'ready'}
          status={categoriesQuery.status}
          onRetry={categoriesQuery.reload}
          onCreate={() => setEditingCategory('new')}
          onEdit={(cat) => setEditingCategory(cat)}
          onChanged={reloadBuilderCategories}
        />
      ) : (
        <>
          {report && (
            <div className="exp-print-header">
              <h1>Звіт про витрати · {formatDayUk(report.from)} — {formatDayUk(report.to)}</h1>
              <p>Poli-Valko · Сформовано {formatDayUk(todayKyiv())}</p>
            </div>
          )}

          <section className="ledger-card exp-filter-card exp-no-print" aria-label="Період і фільтри витрат">
            <FilterBar
              label="Період і фільтри витрат"
              search={
                <>
                  <DateRangeFilter
                    hideLabel
                    className="exp-filter-range"
                    from={from}
                    to={to}
                    presets={periodPresets.map((p) => ({
                      label: p.label,
                      value: [p.range.from, p.range.to] as [string, string],
                    }))}
                    onChange={({ from: nextFrom, to: nextTo }) => {
                      searchInput.flush()
                      updateParams({ from: nextFrom || null, to: nextTo || null })
                    }}
                  />
                  <TextInput
                    className="app-filter-wide"
                    aria-label="Пошук витрат"
                    placeholder="Пошук: стаття, група, підстава, коментар, рахунок…"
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
                  {organizations.length > 1 && (
                    <Select
                      className="exp-filter-org"
                      aria-label="ФОП"
                      placeholder="Усі ФОПи"
                      clearable
                      searchable
                      filter={smartOptionsFilter}
                      value={org || null}
                      data={orgSelectOptions}
                      onChange={(v) => {
                        searchInput.flush()
                        const keepSource =
                          !sourceFilter ||
                          sourceFilter === DIRECT_CASH ||
                          !v ||
                          accounts.some((a) => a.id === sourceFilter && a.orgId === v)
                        updateParams({
                          org: v,
                          ...(keepSource ? {} : { sourceFilter: null }),
                        })
                      }}
                    />
                  )}
                  <Select
                    className="exp-filter-source"
                    aria-label="Джерело оплати"
                    placeholder="Усі джерела"
                    clearable
                    searchable
                    filter={smartOptionsFilter}
                    value={sourceFilter || null}
                    data={sourceSelectOptions}
                    onChange={(v) => {
                      searchInput.flush()
                      updateParams({ sourceFilter: v })
                    }}
                  />
                  <Select
                    className="exp-filter-sort"
                    aria-label="Сортування"
                    leftSection={<IconArrowsSort size={15} />}
                    allowDeselect={false}
                    value={sortValue}
                    data={expenseRowSortOptions}
                    onChange={(v) => {
                      searchInput.flush()
                      updateParams({ sort: !v || v === 'default' ? null : v })
                    }}
                  />
                </>
              }
              actions={
                hasReportFilters ? (
                  <Button
                    variant="subtle"
                    size="xs"
                    leftSection={<IconFilterOff size={15} />}
                    onClick={() => {
                      searchInput.clear()
                      updateParams({ q: null, from: null, to: null, org: null, sourceFilter: null, sort: null })
                    }}
                  >
                    Скинути
                  </Button>
                ) : undefined
              }
            />
          </section>

          {report && (
            <div className="compact-metrics exp-kpis" role="region" aria-label="Підсумки витрат">
              <div className="metric-tile">
                <MetricLabel icon={IconReceipt}>Операційні витрати</MetricLabel>
                <strong className="metric-amount">{money(report.operatingTotal, 'UAH')}</strong>
                {Number(report.directCashTotal) > 0 && Number(report.accountExpensesTotal) > 0 ? (
                  <span className="exp-kpi-sub">
                    Оборотні: {money(report.accountExpensesTotal, 'UAH')} · Необоротні: {money(report.directCashTotal, 'UAH')}
                  </span>
                ) : Number(report.directCashTotal) > 0 ? (
                  <span className="exp-kpi-sub">З необоротних коштів</span>
                ) : ownerDrawNum > 0 ? (
                  <span className="exp-kpi-sub">Разом із власними: {money(report.grandTotal, 'UAH')}</span>
                ) : null}
              </div>

              <div className="metric-tile">
                <MetricLabel icon={IconTarget}>План витрат</MetricLabel>
                <strong className="metric-amount" data-empty={planNum <= 0 || undefined}>{planNum > 0 ? money(report.effectivePlan, 'UAH') : 'Не задано'}</strong>
                {planNum > 0 && (
                  <>
                    <Progress
                      size="xs"
                      radius="xl"
                      value={planPercent}
                      color={planDiff != null && planDiff < 0 ? 'red' : 'teal'}
                    />
                    <span className="exp-kpi-sub" data-tone={planDiff != null && planDiff < 0 ? 'bad' : 'good'}>
                      {planDiff != null && planDiff < 0
                        ? `Перевитрата ${money(Math.abs(planDiff).toFixed(2), 'UAH')}`
                        : `Залишок ${money((planDiff ?? 0).toFixed(2), 'UAH')} (${planPercent}%)`}
                    </span>
                  </>
                )}
              </div>

              <div className="metric-tile">
                <MetricLabel icon={IconUserDollar}>Власні потреби</MetricLabel>
                <strong className="metric-amount">{money(report.ownerDrawTotal, 'UAH')}</strong>
              </div>

              <div className="metric-tile">
                <div className="exp-kpi-heading">
                  <MetricLabel icon={IconTrendingUp}>
                    {netResult != null ? 'Чистий залишок' : 'Валовий прибуток (В.П.)'}
                  </MetricLabel>
                  {canManage && report.month && (
                    <Tooltip label={planAction}>
                      <ActionIcon
                        variant="default"
                        size="sm"
                        className="exp-no-print"
                        aria-label={planAction}
                        onClick={() => setPlanModalOpen(true)}
                      >
                        <IconPencil size={14} aria-hidden="true" />
                      </ActionIcon>
                    </Tooltip>
                  )}
                </div>
                <strong className="metric-amount" data-empty={netResult == null || undefined} style={netResult != null && netResult < 0 ? { color: '#b42318' } : undefined}>
                  {netResult != null ? money(netResult.toFixed(2), 'UAH') : 'Не вказано'}
                </strong>
                {gpNum != null ? (
                  <span className="exp-kpi-sub">
                    В.П. {money(gpNum.toFixed(2), 'UAH')}
                    {Number(report.salesRevenue) > 0 && ` · Продажі ${money(report.salesRevenue, 'UAH')}`}
                  </span>
                ) : Number(report.salesRevenue) > 0 ? (
                  <span className="exp-kpi-sub">Продажі: {money(report.salesRevenue, 'UAH')}</span>
                ) : null}
              </div>
            </div>
          )}

          {canManage && activeCategories.length > 0 && (
            <QuickExpenseStrip
              categories={activeCategories}
              accounts={spendAccounts}
              defaultDay={to < todayKyiv() ? to : todayKyiv()}
              onSaved={reloadAll}
            />
          )}

          {report?.month && recurringRows.length > 0 && (
            <section className="ledger-card exp-checklist-card exp-no-print">
              <div className="exp-checklist-head">
                <Group gap="xs">
                  <MetricLabel icon={IconCalendarRepeat}>Регулярні витрати місяця</MetricLabel>
                  <TableChip
                    tone={recurringPaidCount === recurringRows.length ? 'success' : 'neutral'}
                    value={`Оплачено ${recurringPaidCount} з ${recurringRows.length}`}
                  />
                </Group>
                <Button size="compact-xs" variant="subtle" onClick={() => setChecklistOpen((v) => !v)}>
                  {checklistOpen ? 'Згорнути' : 'Відкрити перелік'}
                </Button>
              </div>
              {checklistOpen && (
                <div className="exp-checklist-grid">
                  {recurringRows.map((row) => {
                    const paid = Number(row.actual) > 0
                    const planVal = Number(row.monthlyPlan)
                    const remaining = Math.max(0, planVal - Number(row.actual))
                    return (
                      <div key={row.categoryId ?? row.title} className="exp-check-item" data-paid={paid || undefined}>
                        <div className="exp-check-info">
                          <strong>{row.title}</strong>
                          <small>
                            {paid ? `Проведено: ${money(row.actual, 'UAH')}` : 'Ще не проведено'}
                            {planVal > 0 && ` · План ${money(row.monthlyPlan, 'UAH')}`}
                          </small>
                        </div>
                        {canManage && (
                          <Button
                            size="compact-xs"
                            variant={paid ? 'default' : 'filled'}
                            leftSection={paid ? <IconCheck size={13} /> : <IconPlus size={13} />}
                            onClick={() =>
                              setAddingExpense({
                                categoryId: row.categoryId ?? undefined,
                                accountId: canSpendFromAccount ? (row.defaultAccountId ?? DIRECT_CASH) : DIRECT_CASH,
                                amount: remaining > 0 ? remaining.toFixed(2) : '',
                                reference: row.title,
                              })
                            }
                          >
                            {paid ? 'Ще' : 'Провести'}
                          </Button>
                        )}
                      </div>
                    )
                  })}
                </div>
              )}
            </section>
          )}

          {reportQuery.status !== 'ready' || !report ? (
            <PageState kind={reportQuery.status === 'ready' ? 'empty' : reportQuery.status} onRetry={reportQuery.reload} />
          ) : (
            <>
              <section className="ledger-card">
                <header className="ledger-card-head">
                  <h2>
                    <MetricLabel icon={IconReceipt}>Операційні витрати</MetricLabel>
                  </h2>
                  <Group gap="sm" className="exp-no-print">
                    {hasAnyExpenses && (
                      <Switch
                        size="xs"
                        label="Показувати нульові"
                        checked={showZero}
                        onChange={(e) => setShowZero(e.currentTarget.checked)}
                      />
                    )}
                    <span className="ledger-count">Статей · {visibleOperating.length}</span>
                  </Group>
                </header>
                <div className="register-scroll">
                  <table className="exp-report-table">
                    <thead>
                      <tr>
                        <th>Стаття витрат</th>
                        <th>Група</th>
                        <th>Рахунок</th>
                        <th className="exp-num">Операцій</th>
                        <th className="exp-num">План</th>
                        <th className="exp-num">Факт</th>
                        <th className="exp-num">%</th>
                      </tr>
                    </thead>
                    <tbody>
                      {visibleOperating.map((row) => {
                        const rowKey = row.categoryId ?? '__uncategorized__'
                        const isOpen = Boolean(expanded[rowKey])
                        const hasTxs = row.transactions.length > 0
                        return (
                          <Fragment key={rowKey}>
                            <tr
                              className="exp-cat-row"
                              data-empty={!hasTxs || undefined}
                              onClick={() => hasTxs && setExpanded((prev) => ({ ...prev, [rowKey]: !prev[rowKey] }))}
                            >
                              <td>
                                <div className="exp-cat-cell">
                                  {hasTxs ? (
                                    isOpen ? <IconChevronDown size={15} /> : <IconChevronRight size={15} />
                                  ) : (
                                    <span style={{ width: 15, display: 'inline-block' }} />
                                  )}
                                  <div className="exp-cat-title">
                                    {row.title}
                                    {row.isArchived && (
                                      <Badge size="xs" color="gray" variant="light" ml={6}>
                                        Архів
                                      </Badge>
                                    )}
                                    {row.categoryId === null && (
                                      <Badge size="xs" color="orange" variant="light" ml={6}>
                                        Призначте статтю
                                      </Badge>
                                    )}
                                  </div>
                                </div>
                              </td>
                              <td><Text size="xs" c="dimmed">{row.groupName || '—'}</Text></td>
                              <td><Text size="xs" c="dimmed">{row.defaultAccountTitle || '—'}</Text></td>
                              <td className="exp-num">{row.transactionCount || '—'}</td>
                              <td className="exp-num">{Number(row.monthlyPlan) > 0 ? money(row.monthlyPlan, 'UAH') : '—'}</td>
                              <td className="exp-num">
                                <strong>{money(row.actual, 'UAH')}</strong>
                              </td>
                              <td className="exp-num">{Number(row.actual) > 0 ? `${row.sharePercent}%` : '—'}</td>
                            </tr>
                            {isOpen && hasTxs && (
                              <tr className="exp-tx-row exp-no-print">
                                <td colSpan={7}>
                                  <div className="exp-tx-list">
                                    {row.transactions.map((tx) => (
                                      <div key={tx.id} className="exp-tx-item">
                                        <div className="exp-tx-meta">
                                          <Text size="xs" fw={600}>{formatDayUk(tx.day)}</Text>
                                          <Text size="xs" c="dimmed">{tx.accountTitle}</Text>
                                          <Text size="sm">
                                            {tx.source === 'stock_writeoff' || tx.source === 'dntrade' ? (
                                              <DocumentLink id={tx.id}>{tx.reference}</DocumentLink>
                                            ) : (
                                              tx.reference
                                            )}
                                            {tx.note ? ` · ${tx.note}` : ''}
                                          </Text>
                                        </div>
                                        <div className="exp-tx-actions">
                                          {canManage && tx.source !== 'stock_writeoff' && tx.source !== 'dntrade' && activeCategories.length > 0 && (
                                            <Select
                                              size="xs"
                                              w={190}
                                              searchable
                                              filter={smartOptionsFilter}
                                              placeholder="Змінити статтю"
                                              disabled={assigningTxId === tx.id}
                                              value={row.categoryId}
                                              data={activeCategorySelectOptions}
                                              onChange={(val) => val && val !== row.categoryId && assignCategory(tx, val)}
                                            />
                                          )}
                                          <Text fw={600} size="sm" c="red">
                                            {money(tx.amount, 'UAH')}
                                          </Text>
                                          {canManage && tx.source !== 'stock_writeoff' && tx.source !== 'dntrade' && tx.canDelete && (tx.source === 'direct_cash' || (canSpendFromAccount && canPost)) && (
                                            <Tooltip label="Редагувати витрату">
                                              <ActionIcon
                                                size="sm"
                                                variant="subtle"
                                                color="gray"
                                                aria-label="Редагувати витрату"
                                                onClick={() => setEditingTx({ tx, categoryId: row.categoryId })}
                                              >
                                                <IconPencil size={14} />
                                              </ActionIcon>
                                            </Tooltip>
                                          )}
                                          {canManage && tx.canDelete && (tx.source === 'direct_cash' || canPost) && (
                                            <Tooltip label="Скасувати витрату">
                                              <ActionIcon
                                                size="sm"
                                                variant="subtle"
                                                color="red"
                                                aria-label="Скасувати витрату"
                                                onClick={() => {
                                                  setDeleteTxError('')
                                                  setDeletingTx(tx)
                                                }}
                                              >
                                                <IconRotateClockwise size={14} />
                                              </ActionIcon>
                                            </Tooltip>
                                          )}
                                        </div>
                                      </div>
                                    ))}
                                  </div>
                                </td>
                              </tr>
                            )}
                          </Fragment>
                        )
                      })}
                      <tr className="exp-subtotal-row">
                        <td colSpan={3}>{isSearchFiltered ? 'Разом за пошуком (операційні)' : 'Усього операційних витрат'}</td>
                        <td className="exp-num">{operatingFooter.transactionCount}</td>
                        <td className="exp-num">{Number(operatingFooter.planTotal) > 0 ? money(operatingFooter.planTotal, 'UAH') : '—'}</td>
                        <td className="exp-num">{money(operatingFooter.actualTotal, 'UAH')}</td>
                        <td className="exp-num">{operatingFooter.shareText}</td>
                      </tr>
                    </tbody>
                  </table>
                </div>
              </section>

              {visibleOwnerDraw.length > 0 && (
                <section className="ledger-card">
                  <header className="ledger-card-head">
                    <h2>
                      <MetricLabel icon={IconUserDollar}>Власні потреби власника (окремо від операційних)</MetricLabel>
                    </h2>
                    <span className="ledger-count">{money(ownerDrawFooter.actualTotal, 'UAH')}</span>
                  </header>
                  <div className="register-scroll">
                    <table className="exp-report-table">
                      <thead>
                        <tr>
                          <th>Стаття</th>
                          <th className="exp-num">Операцій</th>
                          <th className="exp-num">Факт</th>
                          <th className="exp-num">%</th>
                        </tr>
                      </thead>
                      <tbody>
                        {visibleOwnerDraw.map((row) => {
                          const rowKey = 'owner:' + (row.categoryId ?? row.title)
                          const isOpen = Boolean(expanded[rowKey])
                          const hasTxs = row.transactions.length > 0
                          return (
                            <Fragment key={rowKey}>
                              <tr
                                className="exp-cat-row"
                                data-empty={!hasTxs || undefined}
                                onClick={() => hasTxs && setExpanded((prev) => ({ ...prev, [rowKey]: !prev[rowKey] }))}
                              >
                                <td>
                                  <div className="exp-cat-cell">
                                    {hasTxs ? (
                                      isOpen ? <IconChevronDown size={15} /> : <IconChevronRight size={15} />
                                    ) : (
                                      <span style={{ width: 15, display: 'inline-block' }} />
                                    )}
                                    <span className="exp-cat-title">{row.title}</span>
                                  </div>
                                </td>
                                <td className="exp-num">{row.transactionCount || '—'}</td>
                                <td className="exp-num">
                                  <strong>{money(row.actual, 'UAH')}</strong>
                                </td>
                                <td className="exp-num">{Number(row.actual) > 0 ? `${row.sharePercent}%` : '—'}</td>
                              </tr>
                              {isOpen && hasTxs && (
                                <tr className="exp-tx-row exp-no-print">
                                  <td colSpan={4}>
                                    <div className="exp-tx-list">
                                      {row.transactions.map((tx) => (
                                        <div key={tx.id} className="exp-tx-item">
                                          <div className="exp-tx-meta">
                                            <Text size="xs" fw={600}>{formatDayUk(tx.day)}</Text>
                                            <Text size="xs" c="dimmed">{tx.accountTitle}</Text>
                                            <Text size="sm">
                                              {tx.source === 'stock_writeoff' || tx.source === 'dntrade' ? (
                                                <DocumentLink id={tx.id}>{tx.reference}</DocumentLink>
                                              ) : (
                                                tx.reference
                                              )}
                                              {tx.note ? ` · ${tx.note}` : ''}
                                            </Text>
                                          </div>
                                          <div className="exp-tx-actions">
                                            <Text fw={600} size="sm" c="red">
                                              {money(tx.amount, 'UAH')}
                                            </Text>
                                            {canManage && tx.source !== 'stock_writeoff' && tx.source !== 'dntrade' && tx.canDelete && (tx.source === 'direct_cash' || (canSpendFromAccount && canPost)) && (
                                              <Tooltip label="Редагувати витрату">
                                                <ActionIcon
                                                  size="sm"
                                                  variant="subtle"
                                                  color="gray"
                                                  aria-label="Редагувати витрату"
                                                  onClick={() => setEditingTx({ tx, categoryId: row.categoryId })}
                                                >
                                                  <IconPencil size={14} />
                                                </ActionIcon>
                                              </Tooltip>
                                            )}
                                            {canManage && tx.canDelete && (tx.source === 'direct_cash' || canPost) && (
                                              <ActionIcon
                                                size="sm"
                                                variant="subtle"
                                                color="red"
                                                aria-label="Скасувати"
                                                onClick={() => {
                                                  setDeleteTxError('')
                                                  setDeletingTx(tx)
                                                }}
                                              >
                                                <IconRotateClockwise size={14} />
                                              </ActionIcon>
                                            )}
                                          </div>
                                        </div>
                                      ))}
                                    </div>
                                  </td>
                                </tr>
                              )}
                            </Fragment>
                          )
                        })}
                        <tr className="exp-subtotal-row">
                          <td>{isSearchFiltered ? 'Разом за пошуком (власні потреби)' : 'Усього власних потреб'}</td>
                          <td className="exp-num">{ownerDrawFooter.transactionCount}</td>
                          <td className="exp-num">{money(ownerDrawFooter.actualTotal, 'UAH')}</td>
                          <td className="exp-num">{ownerDrawFooter.shareText}</td>
                        </tr>
                      </tbody>
                    </table>
                  </div>
                </section>
              )}

              <section className="ledger-card exp-grand-card">
                <div className="exp-grand-line">
                  <span>Усього витрачено за період (операційні + власні потреби)</span>
                  <strong>{money(report.grandTotal, 'UAH')}</strong>
                </div>
                {planNum > 0 && (
                  <div className="exp-grand-line">
                    <span>План операційних витрат</span>
                    <strong>{money(report.effectivePlan, 'UAH')}</strong>
                  </div>
                )}
                {gpNum != null && (
                  <>
                    <div className="exp-grand-line">
                      <span>Валовий прибуток (В.П.)</span>
                      <strong>{money(gpNum.toFixed(2), 'UAH')}</strong>
                    </div>
                    <div className="exp-grand-line" data-emphasis>
                      <span>Чистий залишок (В.П. − операційні витрати)</span>
                      <strong style={{ color: (netResult ?? 0) >= 0 ? '#22643c' : '#b42318' }}>
                        {money((netResult ?? 0).toFixed(2), 'UAH')}
                      </strong>
                    </div>
                  </>
                )}
                {report.planNote && (
                  <Text size="xs" c="dimmed">
                    Нотатка: {report.planNote}
                  </Text>
                )}
              </section>
            </>
          )}
        </>
      )}

      {addingExpense && (
        <ExpenseEntryModal
          categories={activeCategories}
          accounts={spendAccounts}
          initial={addingExpense}
          defaultDay={to < todayKyiv() ? to : todayKyiv()}
          canCreateCategory={canManage}
          groupSuggestions={groupSuggestions}
          onCategoryCreated={() => categoriesQuery.reload()}
          close={() => setAddingExpense(null)}
          saved={() => {
            setAddingExpense(null)
            reloadAll()
          }}
        />
      )}

      {editingTx && (
        <ExpenseEntryModal
          key={editingTx.tx.id}
          categories={
            editingTx.categoryId && !activeCategories.some((c) => c.id === editingTx.categoryId)
              ? [...activeCategories, ...categories.filter((c) => c.id === editingTx.categoryId)]
              : activeCategories
          }
          accounts={spendAccounts}
          initial={{
            categoryId: editingTx.categoryId ?? undefined,
            accountId: editingTx.tx.source === 'account' ? (editingTx.tx.accountId ?? undefined) : DIRECT_CASH,
            amount: editingTx.tx.amount,
            reference: editingTx.tx.reference,
            note: editingTx.tx.note ?? '',
          }}
          editing={{ id: editingTx.tx.id, source: editingTx.tx.source }}
          defaultDay={editingTx.tx.day}
          canCreateCategory={canManage}
          groupSuggestions={groupSuggestions}
          onCategoryCreated={() => categoriesQuery.reload()}
          close={() => setEditingTx(null)}
          saved={() => {
            setEditingTx(null)
            reloadAll()
          }}
        />
      )}

      {editingCategory && (
        <CategoryEditorModal
          initial={editingCategory === 'new' ? undefined : editingCategory}
          accounts={accounts}
          groupSuggestions={groupSuggestions}
          close={() => setEditingCategory(null)}
          saved={() => {
            setEditingCategory(null)
            reloadAll()
          }}
        />
      )}

      {planModalOpen && report?.month && (
        <MonthPlanModal
          month={report.month}
          initialTarget={report.monthPlanTarget ?? ''}
          initialGrossProfit={report.grossProfitManual ?? ''}
          initialNote={report.planNote ?? ''}
          categoryPlanTotal={report.categoryPlanTotal}
          close={() => setPlanModalOpen(false)}
          saved={() => {
            setPlanModalOpen(false)
            reportQuery.reload()
          }}
        />
      )}

      <Modal
        opened={deletingTx !== null}
        onClose={() => { if (!busyDeleteTx) setDeletingTx(null) }}
        title={deletingTx?.source === 'direct_cash' ? 'Видалити необоротну витрату?' : 'Скасувати витрату?'}
        size="sm"
      >
        <Stack>
          {deletingTx && (
            <Text size="sm">
              {deletingTx.source === 'direct_cash'
                ? <>Видалити витрату «{deletingTx.reference}» на суму <b>{money(deletingTx.amount, 'UAH')}</b> від {formatDayUk(deletingTx.day)}?</>
                : <>Скасувати витрату «{deletingTx.reference}» на суму <b>{money(deletingTx.amount, 'UAH')}</b> від {formatDayUk(deletingTx.day)}? Кошти повернуться на рахунок «{deletingTx.accountTitle}».</>}
            </Text>
          )}
          {deleteTxError && <Alert color="red">{deleteTxError}</Alert>}
          <Group justify="end">
            <Button variant="default" disabled={busyDeleteTx} onClick={() => setDeletingTx(null)}>
              Назад
            </Button>
            <Button color="red" loading={busyDeleteTx} onClick={confirmDeleteTx}>
              {deletingTx?.source === 'direct_cash' ? 'Видалити' : 'Скасувати витрату'}
            </Button>
          </Group>
        </Stack>
      </Modal>
    </Stack>
  )
}

const QuickExpenseStrip = memo(function QuickExpenseStrip({
  categories,
  accounts,
  defaultDay,
  onSaved,
}: {
  categories: (Pick<ExpenseCategoryRow, 'id' | 'title'> & Partial<Pick<ExpenseCategoryRow, 'monthlyPlan' | 'defaultAccountId' | 'isOwnerDraw'>>)[]
  accounts: MoneyAccountRow[]
  defaultDay: string
  onSaved: () => void
}) {
  const [categoryId, setCategoryId] = useState<string | null>(null)
  const [accountId, setAccountId] = useState<string | null>(DIRECT_CASH)
  const [amount, setAmount] = useState('')
  const [day, setDay] = useState(defaultDay)
  const [seenDefaultDay, setSeenDefaultDay] = useState(defaultDay)
  const [note, setNote] = useState('')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')

  if (seenDefaultDay !== defaultDay) {
    setSeenDefaultDay(defaultDay)
    setDay(defaultDay)
  }

  const categoryOptions = useMemo(
    () =>
      categories.map((c) => ({
        value: c.id,
        label: c.isOwnerDraw ? `${c.title} (власні потреби)` : c.title,
      })),
    [categories],
  )
  const accountOptions = useMemo(
    () =>
      groupMoneyAccountOptions(accounts, {
        showBalance: true,
        directCash: { value: DIRECT_CASH, label: DIRECT_CASH_LABEL },
      }),
    [accounts],
  )

  const selectedCat = categories.find((c) => c.id === categoryId)
  const effectiveSource = accountId ?? selectedCat?.defaultAccountId ?? DIRECT_CASH
  const isDirectCash = effectiveSource === DIRECT_CASH
  const selectedAccount = isDirectCash ? undefined : accounts.find((a) => a.id === effectiveSource)

  async function onSubmit(e: FormEvent) {
    e.preventDefault()
    if (busy || !selectedCat || !effectiveSource || !amount) return
    setBusy(true)
    setError('')
    try {
      const result = isDirectCash
        ? await save('expenses/direct', {
            id: crypto.randomUUID(),
            day,
            amount,
            expenseCategoryId: selectedCat.id,
            orgId: null,
            reference: selectedCat.title,
            note: note.trim() || null,
          })
        : await save('money-transactions', {
            id: crypto.randomUUID(),
            accountId: effectiveSource,
            day,
            kind: 'expense',
            amount,
            category: selectedCat.title,
            expenseCategoryId: selectedCat.id,
            reference: selectedCat.title,
            note: note.trim() || null,
          })
      if (!result.response.ok) {
        setError(problemMessage(result.error, 'Не вдалося провести витрату.'))
        return
      }
      notifySuccess(`Витрату «${selectedCat.title}» проведено.`)
      setAmount('')
      setNote('')
      onSaved()
    } catch {
      setError('Немає зв’язку із сервером.')
    } finally {
      setBusy(false)
    }
  }

  return (
    <section className="ledger-card exp-no-print">
      <form onSubmit={onSubmit}>
        <div className="exp-quick-form">
          <Select
            label="Швидка витрата · Стаття"
            placeholder="Оберіть статтю"
            searchable
            filter={smartOptionsFilter}
            required
            value={categoryId}
            onChange={(val) => {
              setCategoryId(val)
              const cat = categories.find((c) => c.id === val)
              if (cat?.defaultAccountId && accounts.some((a) => a.id === cat.defaultAccountId)) {
                setAccountId(cat.defaultAccountId)
              }
            }}
            data={categoryOptions}
          />
          <TextInput
            label="Сума, грн"
            type="number"
            min="0.01"
            step="0.01"
            required
            placeholder={selectedCat && Number(selectedCat.monthlyPlan) > 0 ? selectedCat.monthlyPlan : '0.00'}
            value={amount}
            onChange={(e) => setAmount(e.currentTarget.value)}
          />
          <Select
            label="Джерело оплати"
            placeholder="Оберіть джерело"
            searchable
            filter={smartOptionsFilter}
            required
            allowDeselect={false}
            value={effectiveSource}
            onChange={setAccountId}
            data={accountOptions}
          />
          <AppDateInput
            label="Дата"
            required
            clearable={false}
            min={selectedAccount?.openingDay}
            value={day}
            onChange={setDay}
          />
          <TextInput
            label="Коментар"
            placeholder="Необов’язково"
            maxLength={300}
            value={note}
            onChange={(e) => setNote(e.currentTarget.value)}
          />
          <Button type="submit" radius="xl" loading={busy} disabled={!selectedCat || !effectiveSource || !amount}>
            Провести
          </Button>
        </div>
        {error && (
          <Alert color="red" mx="md" mb="sm">
            {error}
          </Alert>
        )}
      </form>
    </section>
  )
})

function CategoryBuilderSection({
  categories,
  showArchived,
  onToggleArchived,
  canEdit,
  loading,
  status,
  onRetry,
  onCreate,
  onEdit,
  onChanged,
}: {
  categories: ExpenseCategoryRow[]
  showArchived: boolean
  onToggleArchived: (v: boolean) => void
  canEdit: boolean
  loading: boolean
  status: 'loading' | 'ready' | 'error' | 'forbidden'
  onRetry: () => void
  onCreate: () => void
  onEdit: (c: ExpenseCategoryRow) => void
  onChanged: () => void
}) {
  const [busyId, setBusyId] = useState<string | null>(null)
  const [error, setError] = useState('')

  const displayed = useMemo(
    () => (showArchived ? categories : categories.filter((c) => !c.isArchived)),
    [categories, showArchived],
  )
  const operating = useMemo(() => displayed.filter((c) => !c.isOwnerDraw), [displayed])
  const ownerDraw = useMemo(() => displayed.filter((c) => c.isOwnerDraw), [displayed])

  async function moveOrder(list: ExpenseCategoryRow[], index: number, delta: -1 | 1) {
    const updates = computeSwapCategoryOrders(list, index, delta)
    if (!updates.length) return
    const current = list[index]
    setBusyId(current.id)
    setError('')
    try {
      const results = await Promise.all(
        updates.map(({ item, sortOrder }) =>
          save(
            'expense-categories/' + item.id,
            {
              title: item.title,
              groupName: item.groupName,
              isOwnerDraw: item.isOwnerDraw,
              isRecurring: item.isRecurring,
              monthlyPlan: item.monthlyPlan,
              defaultAccountId: item.defaultAccountId,
              sortOrder,
              isArchived: item.isArchived,
            },
            'PUT',
          ),
        ),
      )
      const failed = results.find((res) => !res.response.ok)
      if (failed) {
        setError(problemMessage(failed.error, 'Не вдалося змінити порядок статей.'))
        if (results.some((res) => res.response.ok)) onChanged()
        return
      }
      onChanged()
    } catch {
      setError('Не вдалося змінити порядок статей.')
    } finally {
      setBusyId(null)
    }
  }

  async function deleteCat(cat: ExpenseCategoryRow) {
    setBusyId(cat.id)
    setError('')
    try {
      const result = await remove('expense-categories/' + cat.id)
      if (!result.response.ok) {
        setError(problemMessage(result.error, 'Не вдалося видалити статтю.'))
        return
      }
      notifySuccess(`Статтю «${cat.title}» видалено.`)
      onChanged()
    } catch {
      setError('Немає зв’язку із сервером.')
    } finally {
      setBusyId(null)
    }
  }

  if (loading) return <PageState kind={status === 'ready' ? 'empty' : status} onRetry={onRetry} />

  const renderTable = (list: ExpenseCategoryRow[], emptyTitle: string) =>
    list.length === 0 ? (
      <PageState
        kind="empty"
        title={emptyTitle}
        action={canEdit ? <Button leftSection={<IconPlus size={15} />} onClick={onCreate}>Додати статтю</Button> : undefined}
      />
    ) : (
      <Grid columns={['Стаття', 'Регулярність', 'Група', 'Типовий рахунок', 'Місячний план', 'Операцій', ...(canEdit ? ['Дії'] : [])]}>
        {list.map((cat, idx) => (
          <Table.Tr key={cat.id} style={cat.isArchived ? { opacity: 0.6 } : undefined}>
            <Table.Td>
              <Group gap={6} wrap="wrap">
                <Text fw={600} size="sm">{cat.title}</Text>
                {cat.isArchived && <Badge size="xs" color="gray" variant="light">Архів</Badge>}
              </Group>
            </Table.Td>
            <Table.Td data-label="Регулярність">
              {cat.isRecurring ? <TableChip tone="document" value="Щомісячна" /> : <Text size="sm" c="dimmed">—</Text>}
            </Table.Td>
            <Table.Td data-label="Група">{cat.groupName}</Table.Td>
            <Table.Td data-label="Типовий рахунок">{cat.defaultAccountTitle || '—'}</Table.Td>
            <Table.Td data-label="Місячний план" className="register-money">
              {Number(cat.monthlyPlan) > 0 ? money(cat.monthlyPlan, 'UAH') : '—'}
            </Table.Td>
            <Table.Td data-label="Операцій" className="ledger-number">{cat.transactionCount}</Table.Td>
            {canEdit && (
              <Table.Td data-label="Дії">
                <Group gap={4} wrap="nowrap">
                  <ActionIcon
                    size="sm"
                    variant="subtle"
                    color="gray"
                    disabled={idx === 0 || busyId !== null}
                    aria-label="Вище"
                    onClick={() => moveOrder(list, idx, -1)}
                  >
                    <IconArrowUp size={14} />
                  </ActionIcon>
                  <ActionIcon
                    size="sm"
                    variant="subtle"
                    color="gray"
                    disabled={idx === list.length - 1 || busyId !== null}
                    aria-label="Нижче"
                    onClick={() => moveOrder(list, idx, 1)}
                  >
                    <IconArrowDown size={14} />
                  </ActionIcon>
                  <Button size="compact-xs" variant="default" leftSection={<IconPencil size={13} />} onClick={() => onEdit(cat)}>
                    Редагувати
                  </Button>
                  {cat.transactionCount === 0 && (
                    <Tooltip label="Видалити порожню статтю">
                      <ActionIcon
                        size="sm"
                        variant="subtle"
                        color="red"
                        loading={busyId === cat.id}
                        aria-label={'Видалити ' + cat.title}
                        onClick={() => deleteCat(cat)}
                      >
                        <IconTrash size={14} />
                      </ActionIcon>
                    </Tooltip>
                  )}
                </Group>
              </Table.Td>
            )}
          </Table.Tr>
        ))}
      </Grid>
    )

  return (
    <Stack gap="sm">
      {error && <Alert color="red">{error}</Alert>}
      <section className="ledger-card">
        <header className="ledger-card-head">
          <h2>
            <MetricLabel icon={IconReceipt}>Операційні статті витрат</MetricLabel>
          </h2>
          <Switch
            size="xs"
            label="Показувати архівні"
            checked={showArchived}
            onChange={(e) => onToggleArchived(e.currentTarget.checked)}
          />
        </header>
        {renderTable(operating, 'Операційних статей ще немає')}
      </section>
      <section className="ledger-card">
        <header className="ledger-card-head">
          <h2>
            <MetricLabel icon={IconUserDollar}>Власні потреби власника</MetricLabel>
          </h2>
        </header>
        {renderTable(ownerDraw, 'Статей власних потреб ще немає')}
      </section>
    </Stack>
  )
}

function CategoryEditorModal({
  initial,
  accounts,
  groupSuggestions,
  close,
  saved,
}: {
  initial?: ExpenseCategoryRow
  accounts: MoneyAccountRow[]
  groupSuggestions: string[]
  close: () => void
  saved: () => void
}) {
  const [opened, setOpened] = useState(true)
  const [done, setDone] = useState(false)
  const [title, setTitle] = useState(initial?.title ?? '')
  const [groupName, setGroupName] = useState(initial?.groupName ?? 'Операційні')
  const [isOwnerDraw, setIsOwnerDraw] = useState(initial?.isOwnerDraw ?? false)
  const [isRecurring, setIsRecurring] = useState(initial?.isRecurring ?? false)
  const [monthlyPlan, setMonthlyPlan] = useState(initial?.monthlyPlan ?? '0.00')
  const [defaultAccountId, setDefaultAccountId] = useState<string | null>(initial?.defaultAccountId ?? null)
  const [isArchived, setIsArchived] = useState(initial?.isArchived ?? false)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')

  async function onSubmit(e: FormEvent) {
    e.preventDefault()
    if (busy) return
    setBusy(true)
    setError('')
    try {
      const payload = {
        title,
        groupName,
        isOwnerDraw,
        isRecurring: isOwnerDraw ? false : isRecurring,
        monthlyPlan: monthlyPlan.trim() === '' ? '0.00' : monthlyPlan,
        defaultAccountId,
        isArchived,
      }
      const result = initial
        ? await save('expense-categories/' + initial.id, payload, 'PUT')
        : await save('expense-categories', payload, 'POST')
      if (!result.response.ok) {
        setError(problemMessage(result.error, 'Не вдалося зберегти статтю витрат.'))
        return
      }
      notifySuccess(initial ? 'Статтю витрат оновлено.' : 'Статтю витрат створено.')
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
      size="compact"
      className="ledger-editor"
      title={<MetricLabel icon={IconReceipt}>{initial ? 'Редагувати статтю витрат' : 'Нова стаття витрат'}</MetricLabel>}
    >
      <form onSubmit={onSubmit}>
        <Stack gap="sm">
          <TextInput
            label="Назва статті"
            placeholder="Наприклад, Оренда приміщення або Зарплата Анна"
            required
            maxLength={80}
            value={title}
            onChange={(e) => setTitle(e.currentTarget.value)}
          />
          <Autocomplete
            label="Група"
            placeholder="Оберіть або введіть нову групу"
            data={groupSuggestions}
            maxLength={60}
            value={groupName}
            onChange={setGroupName}
          />
          <Select
            label="Типова каса або рахунок (підставляється автоматично)"
            placeholder="Обирати щоразу вручну"
            clearable
            searchable
            filter={smartOptionsFilter}
            value={defaultAccountId}
            onChange={setDefaultAccountId}
            data={groupMoneyAccountOptions(accounts, { showOrg: true })}
          />
          {!isOwnerDraw && (
            <TextInput
              label="Місячний план, грн (необов’язково)"
              type="number"
              min="0"
              step="0.01"
              value={monthlyPlan}
              onChange={(e) => setMonthlyPlan(e.currentTarget.value)}
            />
          )}
          <Switch
            label="Власні потреби (виведення власника)"
            description="У звіті показується окремо під операційними витратами магазину."
            checked={isOwnerDraw}
            onChange={(e) => {
              const checked = e.currentTarget.checked
              setIsOwnerDraw(checked)
              if (checked && groupName === 'Операційні') setGroupName('Власні потреби')
            }}
          />
          {!isOwnerDraw && (
            <Switch
              label="Регулярна щомісячна витрата"
              description="Додається до переліку витрат місяця (оренда, зарплати, податки, сервіси)."
              checked={isRecurring}
              onChange={(e) => setIsRecurring(e.currentTarget.checked)}
            />
          )}
          {initial && (
            <Switch
              label="Перенести до архіву (історія залишиться, нові витрати приховані)"
              checked={isArchived}
              onChange={(e) => setIsArchived(e.currentTarget.checked)}
            />
          )}
          {error && <Alert color="red">{error}</Alert>}
          <Group justify="end">
            <Button variant="default" disabled={busy} onClick={() => setOpened(false)}>
              Скасувати
            </Button>
            <Button type="submit" loading={busy}>
              Зберегти
            </Button>
          </Group>
        </Stack>
      </form>
    </AppEditorModal>
  )
}

function ExpenseEntryModal({
  categories,
  accounts,
  initial,
  editing,
  defaultDay,
  canCreateCategory,
  groupSuggestions,
  onCategoryCreated,
  close,
  saved,
}: {
  categories: ExpenseCategoryRow[]
  accounts: MoneyAccountRow[]
  initial: { categoryId?: string; accountId?: string; amount?: string; reference?: string; note?: string }
  editing?: { id: string; source: string }
  defaultDay: string
  canCreateCategory: boolean
  groupSuggestions: string[]
  onCategoryCreated: () => void
  close: () => void
  saved: () => void
}) {
  const [id] = useState(() => crypto.randomUUID())
  const [categoryId, setCategoryId] = useState<string | null>(initial.categoryId ?? null)
  const initialCat = categories.find((c) => c.id === initial.categoryId)
  const [accountId, setAccountId] = useState<string | null>(
    initial.accountId ?? initialCat?.defaultAccountId ?? DIRECT_CASH,
  )
  const [amount, setAmount] = useState(initial.amount ?? '')
  const [day, setDay] = useState(defaultDay)
  const [reference, setReference] = useState(initial.reference ?? '')
  const [note, setNote] = useState(initial.note ?? '')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const [creatingCat, setCreatingCat] = useState(false)

  const selectedCat = categories.find((c) => c.id === categoryId)
  const isDirectCash = !accountId || accountId === DIRECT_CASH
  const selectedAccount = isDirectCash ? undefined : accounts.find((a) => a.id === accountId)
  const categoryOptions = useMemo(
    () =>
      categories.map((c) => ({
        value: c.id,
        label: c.isOwnerDraw ? `${c.title} (власні потреби)` : c.title,
      })),
    [categories],
  )
  const accountOptions = useMemo(
    () =>
      groupMoneyAccountOptions(accounts, {
        showBalance: true,
        directCash: { value: DIRECT_CASH, label: DIRECT_CASH_LABEL },
      }),
    [accounts],
  )

  async function onSubmit(e: FormEvent) {
    e.preventDefault()
    if (busy || !selectedCat) return
    setBusy(true)
    setError('')
    try {
      const result = editing
        ? await save(
            `expenses/${editing.source}/${editing.id}`,
            {
              day,
              amount,
              expenseCategoryId: selectedCat.id,
              accountId: isDirectCash ? null : accountId,
              reference: reference.trim() || selectedCat.title,
              note: note.trim() || null,
            },
            'PUT',
          )
        : isDirectCash
          ? await save('expenses/direct', {
              id,
              day,
              amount,
              expenseCategoryId: selectedCat.id,
              orgId: null,
              reference: reference.trim() || selectedCat.title,
              note: note.trim() || null,
            })
          : await save('money-transactions', {
              id,
              accountId,
              day,
              kind: 'expense',
              amount,
              category: selectedCat.title,
              expenseCategoryId: selectedCat.id,
              reference: reference.trim() || selectedCat.title,
              note: note.trim() || null,
            })
      if (!result.response.ok) {
        setError(problemMessage(result.error, editing ? 'Не вдалося оновити витрату.' : 'Не вдалося провести витрату.'))
        return
      }
      notifySuccess(editing ? `Витрату «${selectedCat.title}» оновлено.` : `Витрату «${selectedCat.title}» проведено.`)
      saved()
    } catch {
      setError('Немає зв’язку із сервером.')
    } finally {
      setBusy(false)
    }
  }

  return (
    <>
      <Modal opened onClose={() => { if (!busy) close() }} title={editing ? 'Редагувати витрату' : 'Нова витрата'} size="md">
        <form onSubmit={onSubmit}>
          <Stack gap="sm">
            <Group align="end" gap="xs" wrap="nowrap">
              <Select
                style={{ flex: 1 }}
                label="Стаття витрат"
                placeholder="Оберіть статтю"
                required
                searchable
                filter={smartOptionsFilter}
                value={categoryId}
                onChange={(val) => {
                  setCategoryId(val)
                  if (!editing) {
                    const cat = categories.find((c) => c.id === val)
                    if (cat?.defaultAccountId && accounts.some((a) => a.id === cat.defaultAccountId)) {
                      setAccountId(cat.defaultAccountId)
                    }
                  }
                }}
                data={categoryOptions}
              />
              {canCreateCategory && (
                <Tooltip label="Додати нову статтю в конструктор">
                  <ActionIcon
                    size={36}
                    variant="default"
                    aria-label="Нова стаття витрат"
                    onClick={() => setCreatingCat(true)}
                  >
                    <IconPlus size={16} />
                  </ActionIcon>
                </Tooltip>
              )}
            </Group>
            <Select
              label="Джерело оплати (каса, рахунок або необоротні)"
              required
              searchable
              filter={smartOptionsFilter}
              allowDeselect={false}
              value={accountId ?? DIRECT_CASH}
              onChange={setAccountId}
              data={accountOptions}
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
                min={selectedAccount?.openingDay}
                value={day}
                onChange={setDay}
              />
            </Group>
            <TextInput
              label="Підстава (необов’язково)"
              placeholder={selectedCat ? selectedCat.title : 'Автоматично з назви статті'}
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
              <Button variant="default" disabled={busy} onClick={close}>
                Скасувати
              </Button>
              <Button type="submit" loading={busy} disabled={!selectedCat}>
                {editing ? 'Зберегти зміни' : 'Провести витрату'}
              </Button>
            </Group>
          </Stack>
        </form>
      </Modal>
      {creatingCat && (
        <CategoryEditorModal
          accounts={accounts}
          groupSuggestions={groupSuggestions}
          close={() => setCreatingCat(false)}
          saved={() => {
            setCreatingCat(false)
            onCategoryCreated()
          }}
        />
      )}
    </>
  )
}

function MonthPlanModal({
  month,
  initialTarget,
  initialGrossProfit,
  initialNote,
  categoryPlanTotal,
  close,
  saved,
}: {
  month: string
  initialTarget: string
  initialGrossProfit: string
  initialNote: string
  categoryPlanTotal: string
  close: () => void
  saved: () => void
}) {
  const [targetAmount, setTargetAmount] = useState(initialTarget)
  const [grossProfitManual, setGrossProfitManual] = useState(initialGrossProfit)
  const [note, setNote] = useState(initialNote)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')

  async function onSubmit(e: FormEvent) {
    e.preventDefault()
    if (busy) return
    setBusy(true)
    setError('')
    try {
      const result = await save(
        'expenses/month-plan/' + month,
        {
          targetAmount: targetAmount.trim() === '' ? null : targetAmount,
          grossProfitManual: grossProfitManual.trim() === '' ? null : grossProfitManual,
          note: note.trim() || null,
        },
        'PUT',
      )
      if (!result.response.ok) {
        setError(problemMessage(result.error, 'Не вдалося зберегти план місяця.'))
        return
      }
      notifySuccess(`План і В.П. за ${month} збережено.`)
      saved()
    } catch {
      setError('Немає зв’язку із сервером.')
    } finally {
      setBusy(false)
    }
  }

  return (
    <Modal opened onClose={() => { if (!busy) close() }} title={`План і валовий прибуток · ${month}`} size="md">
      <form onSubmit={onSubmit}>
        <Stack gap="sm">
          <TextInput
            label="Загальний план витрат на місяць, грн"
            description={
              Number(categoryPlanTotal) > 0
                ? `Якщо залишити порожнім, береться сума планів статей: ${money(categoryPlanTotal, 'UAH')}`
                : 'Наприклад, 260000'
            }
            type="number"
            min="0"
            step="0.01"
            value={targetAmount}
            onChange={(e) => setTargetAmount(e.currentTarget.value)}
          />
          <TextInput
            label="Валовий прибуток (В.П.) за місяць, грн"
            description="Використовується для розрахунку чистого залишку (В.П. − операційні витрати)."
            type="number"
            min="0"
            step="0.01"
            placeholder="Наприклад, 316942,18"
            value={grossProfitManual}
            onChange={(e) => setGrossProfitManual(e.currentTarget.value)}
          />
          <Textarea
            label="Нотатка (необов’язково)"
            maxLength={300}
            autosize
            minRows={2}
            value={note}
            onChange={(e) => setNote(e.currentTarget.value)}
          />
          {error && <Alert color="red">{error}</Alert>}
          <Group justify="end">
            <Button variant="default" disabled={busy} onClick={close}>
              Скасувати
            </Button>
            <Button type="submit" loading={busy}>
              Зберегти
            </Button>
          </Group>
        </Stack>
      </form>
    </Modal>
  )
}
