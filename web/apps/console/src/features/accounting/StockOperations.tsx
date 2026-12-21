import { ProductCode } from '@/shared/ui/ProductCode'
import { ActionIcon, Alert, Button, Checkbox, CloseButton, Group, Loader, Menu, Modal, Select, Stack, Table, Text, TextInput, Textarea, Title, Tooltip } from '@mantine/core'
import { IconArrowsSort, IconChevronDown, IconFileInvoice, IconFilePencil, IconFilterOff, IconPackage, IconPlus, IconRotateClockwise, IconSearch, IconTrash } from '@tabler/icons-react'
import { lazy, Suspense, useCallback, useEffect, useMemo, useRef, useState, type FormEvent, type ReactNode } from 'react'
import { useLocation, useNavigate, useSearchParams } from 'react-router-dom'
import type { components } from '@polivalko/shared/api/schema'
import { ukCompare } from '@polivalko/shared/lib/searchEngine'
import { usePermissions } from '@/features/auth'
import { PermissionKeys } from '@/shared/auth/permissionKeys'
import { problemMessage } from '@/shared/api/problem'
import { serverPassthroughFilter, smartOptionsFilter } from '@/shared/lib/smartSelect'
import { useDebouncedSearch } from '@/shared/lib/useDebouncedSearch'
import { AppDateInput } from '@/shared/ui/AppDateInput'
import { AppEditorModal } from '@/shared/ui/AppEditorModal'
import { DOCUMENTS_PATH, DocumentLink } from '@/shared/ui/DocumentLink'
import { FilterBar } from '@/shared/ui/FilterBar'
import { MetricLabel } from '@/shared/ui/MetricCard'
import { notifySuccess } from '@/shared/ui/notify'
import { PageHeader } from '@/shared/ui/PageHeader'
import { PageState } from '@/shared/ui/PageState'
import { Paginator } from '@/shared/ui/paginator/Paginator'
import { DocumentStatus, documentIcon } from './DocumentTable'
import { Grid } from './RegisterTable'
import {
  BarcodeScannerBar,
  formatPriceInput,
  incrementLineQuantity,
  searchAccountingProducts,
  type AccountingProductLookup,
  type ScanOutcome,
} from './BarcodeScannerBar'
import { applyDateRangeChange, normalizeDateRange, useAccountingAsyncSelect } from './lib/accountingSearch'
import { isInteractiveClick, useRowNavigate } from './lib/rowNav'
import { conflictsWithShopReservation } from './lib/stockImpact'
import { formatKopecks, money, read, remove, save, statusNames, stockOperationNames, useRegister, writeOffReasons, type Doc, type Page, type Ref } from './api'

type S = components['schemas']
type StockLineState = S['StockOperationState']['lines'][number] & {
  reservedQuantity?: number | null
  unlinkedFromShop?: boolean
}
type State = Omit<S['StockOperationState'], 'lines'> & {
  targetStoreId?: string | null
  targetStore?: string | null
  lines: StockLineState[]
}
export type StockKind = 'income' | 'writeOff' | 'recount' | 'transfer'
type LineInput = { productId: string; title: string; quantity: string; price: string }
type Initial = { state: State; lines: LineInput[] }

const EditRegister = lazy(() => import('./EditRegister').then((m) => ({ default: m.EditRegister })))
const kyivDateFmt = new Intl.DateTimeFormat('sv-SE', { timeZone: 'Europe/Kyiv' })
const option = (r: Ref) => ({ value: r.id, label: r.title })
const today = () => kyivDateFmt.format(new Date())
const stockStatusOptions = Object.entries(statusNames).map(([value, label]) => ({ value, label }))
const quantity = (value: number) => value.toLocaleString('uk-UA', { maximumFractionDigits: 3 })
const signed = (value: number) => (value > 0 ? '+' : '') + quantity(value)

function lineKopecks({ quantity: qty, price }: LineInput, allowZeroPrice = false) {
  const units = Number(qty)
  const hryvnias = Number(price)
  const thousandths = Math.round(units * 1000)
  const kopecks = Math.round(hryvnias * 100)
  if (
    !price.trim() ||
    !Number.isFinite(units) ||
    !Number.isFinite(hryvnias) ||
    units <= 0 ||
    units > 1_000_000 ||
    (allowZeroPrice ? hryvnias < 0 : hryvnias <= 0) ||
    hryvnias > 100_000_000 ||
    thousandths / 1000 !== units ||
    kopecks / 100 !== hryvnias
  ) {
    return null
  }
  return (BigInt(thousandths) * BigInt(kopecks) + 500n) / 1000n
}

const copy: Record<StockKind, { title: string; heading: string; create: string; empty: string; editor: string; amount: string }> = {
  income: {
    title: 'Оприбуткування',
    heading: 'Товар без документів постачальника',
    create: 'Оприбуткувати товар',
    empty: 'Оприбуткувань ще немає',
    editor: 'Нове оприбуткування',
    amount: 'Кількість',
  },
  writeOff: {
    title: 'Списання',
    heading: 'Брак, втрати й інші списання',
    create: 'Списати товар',
    empty: 'Списань ще немає',
    editor: 'Нове списання',
    amount: 'Кількість',
  },
  recount: {
    title: 'Інвентаризація',
    heading: 'Перерахунки · фактична кількість на полиці',
    create: 'Перерахунок',
    empty: 'Перерахунків ще немає',
    editor: 'Новий перерахунок',
    amount: 'Факт',
  },
  transfer: {
    title: 'Переміщення',
    heading: 'Переміщення товару між складами',
    create: 'Перемістити товар',
    empty: 'Переміщень ще немає',
    editor: 'Нове переміщення',
    amount: 'Кількість',
  },
}

const stockOpBaseSortOptions = [
  { value: 'day_desc', label: 'Дата: новіші спочатку' },
  { value: 'day_asc', label: 'Дата: старіші спочатку' },
  { value: 'number_asc', label: 'Номер (А → Я)' },
  { value: 'number_desc', label: 'Номер (Я → А)' },
]
const stockOpIncomeSortOptions = [
  ...stockOpBaseSortOptions,
  { value: 'total_desc', label: 'Сума: більші спочатку' },
  { value: 'total_asc', label: 'Сума: менші спочатку' },
]

// Journal of one kind of stock operation with drafts first-class, like the invoice journals.
export function StockOperationRegister({ kind, headerPrefix }: { kind: StockKind; headerPrefix?: ReactNode }) {
  const [params, setParams] = useSearchParams()
  const { openDocument } = useRowNavigate()
  const [create, setCreate] = useState(false)
  const [purchase, setPurchase] = useState(false)
  const { can } = usePermissions()
  const text = copy[kind]
  const refs = useRegister<{ stores: Ref[] }>('references')
  const stores = useMemo(() => [...(refs.data?.stores ?? [])].sort((a, b) => ukCompare(a.title, b.title)), [refs.data?.stores])
  const storeOptions = useMemo(() => stores.map(option), [stores])
  const dateRange = normalizeDateRange(params.get('from'), params.get('to'))
  const sortOptions = kind === 'income' ? stockOpIncomeSortOptions : stockOpBaseSortOptions
  const rawSort = params.get('sort') ?? ''
  const sortValue = sortOptions.some((o) => o.value === rawSort) ? rawSort : 'day_desc'
  const storeParam = params.get('store')
  const statusParam = params.get('status')
  const filter = new URLSearchParams({ register: kind, page: params.get('page') ?? '1' })
  if (params.get('q')) filter.set('q', params.get('q')!)
  if (statusParam) filter.set('status', statusParam)
  if (dateRange.from) filter.set('from', dateRange.from)
  if (dateRange.to) filter.set('to', dateRange.to)
  if (storeParam) filter.set('store', storeParam)
  if (sortValue !== 'day_desc') filter.set('sort', sortValue)
  const query = useRegister<Page<Doc>>('documents?' + filter)
  const drafts = useRegister<Page<Doc>>('documents?' + new URLSearchParams({ register: kind, status: 'draft' }), true, { staleTime: 15_000 })
  const draftsOnly = statusParam === 'draft'
  const page = Math.max(1, Number(params.get('page')) || 1)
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
  function change(key: string, value: string) {
    if (key !== 'page') searchInput.flush()
    updateParams({ [key]: value || null }, key !== 'page')
  }
  const showDrafts = draftsOnly || !!drafts.data?.total
  const canEdit = can(PermissionKeys.Accounting.Edit)
  function changeDate(field: 'from' | 'to', value: string) {
    searchInput.flush()
    const nextRange = applyDateRangeChange(dateRange.from, dateRange.to, field, value)
    updateParams({ from: nextRange.from || null, to: nextRange.to || null })
  }
  const showStoreFilter = stores.length > 1 || Boolean(storeParam)
  const activeExtraCount = [dateRange.from, dateRange.to, statusParam, showStoreFilter ? storeParam : null].filter(Boolean).length
  const hasFilters = Boolean(searchInput.text.trim() || params.get('q') || activeExtraCount > 0 || sortValue !== 'day_desc')
  const pager = (
    <Paginator
      page={page}
      pageSize={50}
      totalPages={query.data && Math.ceil(query.data.total / 50)}
      isLoading={query.isFetching}
      onPageChange={(p) => change('page', p > 1 ? String(p) : '')}
      onRefresh={() => { query.reload(); drafts.reload() }}
    />
  )
  return (
    <Stack gap="sm" className="ledger-workspace doc-register">
      <PageHeader title={text.title} actions={headerPrefix || showDrafts || canEdit ? (
        <Group gap={6} wrap="nowrap">
          {headerPrefix}
          {showDrafts && (
            <Button radius="xl" variant={draftsOnly ? 'filled' : 'default'} leftSection={<IconFilePencil size={16} />}
              aria-pressed={draftsOnly} onClick={() => change('status', draftsOnly ? '' : 'draft')}>
              Чернетки · {drafts.data?.total.toLocaleString('uk-UA') ?? '—'}
            </Button>
          )}
          {canEdit && (
            kind === 'income' ? (
              <Menu position="bottom-end" shadow="md">
                <Menu.Target>
                  <Button radius="xl" leftSection={<IconPlus size={16} />} rightSection={<IconChevronDown size={15} />}>
                    Оприбуткувати
                  </Button>
                </Menu.Target>
                <Menu.Dropdown>
                  <Menu.Item leftSection={<IconPlus size={15} />} onClick={() => setCreate(true)}>
                    Оприбуткувати товар
                  </Menu.Item>
                  <Menu.Item leftSection={<IconFileInvoice size={15} />} onClick={() => setPurchase(true)}>
                    Закупівля без накладної (акт)
                  </Menu.Item>
                </Menu.Dropdown>
              </Menu>
            ) : kind === 'recount' ? (
              <Tooltip label="Новий перерахунок">
                <Button radius="xl" aria-label="Новий перерахунок" leftSection={<IconPlus size={16} />} onClick={() => setCreate(true)}>
                  {text.create}
                </Button>
              </Tooltip>
            ) : (
              <Button radius="xl" leftSection={<IconPlus size={16} />} onClick={() => setCreate(true)}>{text.create}</Button>
            )
          )}
        </Group>
      ) : undefined} />
      <section className={kind === 'income' ? 'ledger-card stock-ops-income' : 'ledger-card'} aria-label={text.heading}>
        <FilterBar
          label="Фільтри операцій"
          activeCount={activeExtraCount}
          search={
            <>
              <TextInput
                aria-label="Пошук"
                maxLength={160}
                className="app-filter-wide"
                leftSection={<IconSearch size={16} />}
                rightSection={
                  searchInput.text ? (
                    <CloseButton size="sm" aria-label="Очистити пошук" onClick={searchInput.clear} />
                  ) : undefined
                }
                placeholder="Номер або організація"
                value={searchInput.text}
                onChange={(e) => searchInput.changeText(e.currentTarget.value)}
                onKeyDown={(e) => {
                  if (e.key === 'Enter') searchInput.flush()
                }}
              />
              <Select
                aria-label="Сортування"
                className="stock-operation-sort"
                w={215}
                leftSection={<IconArrowsSort size={15} />}
                allowDeselect={false}
                data={sortOptions}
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
                    updateParams({ q: null, from: null, to: null, store: null, status: null, sort: null, page: null }, false)
                  }}
                >
                  Скинути
                </Button>
              )}
              {query.data && (
                <span className="app-filter-summary">
                  Записів · {query.data.total.toLocaleString('uk-UA')}
                </span>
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
          {showStoreFilter && (
            <Select
              label="Склад"
              clearable
              searchable
              filter={smartOptionsFilter}
              placeholder="Усі склади"
              data={storeOptions}
              value={storeParam}
              onChange={(v) => change('store', v ?? '')}
            />
          )}
          <Select
            label="Статус"
            clearable
            placeholder="Усі"
            data={stockStatusOptions}
            value={statusParam}
            onChange={(v) => change('status', v ?? '')}
          />
        </FilterBar>
        {query.data ? (
          query.data.total ? (
            <>
              <Grid columns={['Номер', 'Дата', ...(kind === 'income' ? ['Сума'] : []), 'Організація', 'Стан документа']}>
                {query.data.items.map((d) => (
                  <Table.Tr
                    key={d.id}
                    className="app-row-clickable"
                    onClick={(e) => {
                      if (isInteractiveClick(e)) return
                      openDocument(d.id)
                    }}
                  >
                    <Table.Td data-label="Номер"><DocumentLink id={d.id}>№ {d.number || d.sourceId}</DocumentLink></Table.Td>
                    <Table.Td data-label="Дата" className="ledger-number">{d.day ?? '—'}</Table.Td>
                    {kind === 'income' && <Table.Td data-label="Сума" className="register-money">{money(d.amount, d.currency)}</Table.Td>}
                    <Table.Td data-label="Організація">{d.organization || '—'}</Table.Td>
                    <Table.Td data-label="Стан документа"><DocumentStatus doc={d} /></Table.Td>
                  </Table.Tr>
                ))}
              </Grid>
              <div className="app-table-bottom-pager">{pager}</div>
            </>
          ) : <PageState kind="empty" title={hasFilters ? 'Записів за цими умовами немає' : text.empty} />
        ) : <PageState kind={query.status === 'ready' ? 'empty' : query.status} onRetry={query.reload} />}
      </section>
      {create && <StockOperationForm kind={kind} onClose={() => setCreate(false)}
        onSaved={() => { setCreate(false); query.reload(); drafts.reload() }} />}
      {purchase && (
        <Suspense fallback={null}>
          <EditRegister kind="in" provisional onClose={() => setPurchase(false)} onSaved={() => setPurchase(false)} />
        </Suspense>
      )}
    </Stack>
  )
}

function StockOperationForm({ kind, initial, onClose, onSaved }: { kind: StockKind; initial?: Initial; onClose: () => void; onSaved: () => void }) {
  const navigate = useNavigate()
  const location = useLocation()
  const text = copy[kind]
  const [id] = useState(() => initial?.state.id ?? crypto.randomUUID())
  const [day, setDay] = useState(initial?.state.day ?? today())
  const [org, setOrg] = useState<string | null>(initial?.state.orgId ?? null)
  const [store, setStore] = useState<string | null>(initial?.state.storeId ?? null)
  const [targetStore, setTargetStore] = useState<string | null>(initial?.state.targetStoreId ?? null)
  const [reason, setReason] = useState<string | null>(initial?.state.reason ?? null)
  const [comment, setComment] = useState(initial?.state.comment ?? '')
  const [lines, setLines] = useState<LineInput[]>(initial?.lines ?? [])
  const linesRef = useRef<LineInput[]>(lines)
  const [scanFlash, setScanFlash] = useState<{ productId: string; seq: number } | null>(null)
  const [opened, setOpened] = useState(true)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const refs = useRegister<{ organizations: Ref[]; stores: Ref[] }>('references')
  const organizations = refs.data?.organizations ?? []
  const stores = refs.data?.stores ?? []
  const effectiveOrg = org ?? (organizations.length === 1 ? organizations[0].id : null)
  const effectiveStore = store ?? (kind !== 'transfer' && stores.length === 1 ? stores[0].id : null)
  const searchProducts = useCallback(async (q: string, signal: AbortSignal) => {
    const res = await searchAccountingProducts(q, signal)
    return res.response.ok && res.data ? res.data : []
  }, [])
  const productSearch = useAccountingAsyncSelect<AccountingProductLookup>({
    search: searchProducts,
    minLength: 2,
    debounceMs: 250,
    clearInputOnSelect: true,
  })

  useEffect(() => {
    linesRef.current = lines
  }, [lines])

  function handleScannedProduct(product: AccountingProductLookup): ScanOutcome {
    const current = linesRef.current
    const existingIndex = current.findIndex((l) => l.productId === product.id)
    if (existingIndex >= 0) {
      const existing = current[existingIndex]
      const nextQuantity = incrementLineQuantity(existing.quantity)
      const nextPrice =
        kind === 'income' && !existing.price.trim()
          ? formatPriceInput(product.lastPurchasePrice)
          : existing.price
      const nextLines = current.map((item, idx) =>
        idx === existingIndex ? { ...item, quantity: nextQuantity, price: nextPrice } : item,
      )
      linesRef.current = nextLines
      setLines(nextLines)
      setScanFlash((prev) => ({ productId: product.id, seq: (prev?.seq ?? 0) + 1 }))
      return { summary: `+1 · ${product.name} (×${nextQuantity})` }
    }
    if (current.length >= 250) {
      return { error: 'Досягнуто максимум 250 позицій в операції.' }
    }
    const nextLines: LineInput[] = [
      ...current,
      {
        productId: product.id,
        title: product.name + ' · ' + product.sku,
        quantity: '1',
        price: kind === 'income' ? formatPriceInput(product.lastPurchasePrice) : '',
      },
    ]
    linesRef.current = nextLines
    setLines(nextLines)
    setScanFlash((prev) => ({ productId: product.id, seq: (prev?.seq ?? 0) + 1 }))
    return { summary: `Додано: ${product.name} · 1 ${product.unit}` }
  }
  const sameTransferStores = kind === 'transfer' && Boolean(effectiveStore) && effectiveStore === targetStore
  const showCostPrice = kind === 'income' || (kind === 'writeOff' && (reason === 'owner_draw' || reason === 'own'))
  const amounts = showCostPrice ? lines.map((line) => lineKopecks(line, kind === 'writeOff')) : []
  const total = showCostPrice
    ? amounts.reduce<bigint | null>((sum, value) => (sum === null || value === null ? null : sum + value), 0n)
    : null
  async function submit(event: FormEvent) {
    event.preventDefault()
    if (busy) return
    if (!effectiveOrg || !effectiveStore || !lines.length || (kind === 'writeOff' && !reason) || (kind === 'transfer' && !targetStore)) {
      setError(
        kind === 'writeOff'
          ? 'Виберіть організацію, склад, причину й товари.'
          : kind === 'transfer'
            ? 'Виберіть організацію, склад-відправник, склад-отримувач і товари.'
            : 'Виберіть організацію, склад і товари.',
      )
      return
    }
    if (kind === 'transfer' && targetStore === effectiveStore) {
      setError('Склад-відправник і склад-отримувач мають відрізнятися.')
      return
    }
    setBusy(true)
    setError('')
    const draft = {
      id, kind, day, orgId: effectiveOrg, storeId: effectiveStore,
      targetStoreId: kind === 'transfer' ? targetStore : null,
      reason: kind === 'writeOff' ? reason : null,
      comment: comment.trim() || null,
      lines: lines.map((l) => ({
        productId: l.productId,
        quantity: Number(l.quantity),
        price: kind === 'income'
          ? Number(l.price)
          : showCostPrice && l.price.trim()
            ? Number(l.price)
            : null,
      })),
    }
    try {
      const result = initial
        ? await save('stock-operations/' + id, { revision: initial.state.revision, draft }, 'PUT')
        : await save('stock-operations', draft)
      if (!result.response.ok) {
        setError(problemMessage(result.error, 'Операцію не збережено. Перевірте поля.'))
        return
      }
      onSaved()
      if (!initial) navigate(DOCUMENTS_PATH + '/' + id, { state: { documentBackground: location } })
    } catch {
      setError('Не вдалося отримати відповідь сервера. Повторіть збереження.')
    } finally {
      setBusy(false)
    }
  }
  function update(i: number, key: 'quantity' | 'price', value: string) {
    setLines((current) => current.map((line, index) => (index === i ? { ...line, [key]: value } : line)))
  }
  return (
    <AppEditorModal opened={opened} onClose={() => { if (!busy) setOpened(false) }} onExitTransitionEnd={onClose}
      size="standard" className="ledger-editor invoice-editor"
      title={<MetricLabel icon={documentIcon({ entityType: 'stockOperation', kind } as Doc)}>
        {initial ? stockOperationNames[kind] + ' № ' + initial.state.number : text.editor}
      </MetricLabel>}
      footer={<>
        {kind === 'income' && <div className="draft-total"><span>Сума оприбуткування</span><strong>{formatKopecks(total)}</strong></div>}
        {kind === 'writeOff' && showCostPrice && total !== null && total > 0n && (
          <div className="draft-total"><span>Сума за собівартістю</span><strong>{formatKopecks(total)}</strong></div>
        )}
        <Group gap="xs">
          <Button variant="default" onClick={() => setOpened(false)} disabled={busy}>Скасувати</Button>
          <Button type="submit" form={'stock-operation-' + id} loading={busy}>Зберегти чернетку</Button>
        </Group>
      </>}>
      <form id={'stock-operation-' + id} onSubmit={submit}>
        <Stack gap="sm">
          <section className="ledger-form-block draft-details">
            <AppDateInput required clearable={false} label="Дата" value={day} onChange={setDay} />
            <Select required searchable filter={smartOptionsFilter} label="Організація" placeholder="Оберіть організацію"
              data={organizations.map(option)} value={effectiveOrg} onChange={setOrg} />
            <Select required searchable filter={smartOptionsFilter} label={kind === 'transfer' ? 'Склад-відправник' : 'Склад'} placeholder="Оберіть склад"
              data={stores.map(option)} value={effectiveStore} onChange={(v) => {
                setStore(v)
                if (kind === 'transfer' && v) {
                  const remaining = (refs.data?.stores ?? []).filter((s) => s.id !== v)
                  if (targetStore === v) setTargetStore(remaining.length === 1 ? remaining[0].id : null)
                }
              }} />
            {kind === 'transfer' && (
              <Select
                required
                searchable
                filter={smartOptionsFilter}
                label="Склад-отримувач"
                placeholder="Оберіть склад-отримувач"
                data={(refs.data?.stores ?? []).filter((s) => s.id !== effectiveStore).map(option)}
                value={targetStore}
                onChange={setTargetStore}
                error={sameTransferStores ? 'Оберіть інший склад' : undefined}
              />
            )}
            {kind === 'writeOff' && <Select required label="Причина" placeholder="Оберіть причину"
              data={Object.entries(writeOffReasons).map(([value, label]) => ({ value, label }))} value={reason} onChange={setReason} />}
            {kind === 'writeOff' && reason === 'owner_draw' && (
              <Alert color="teal" variant="light" style={{ gridColumn: '1 / -1' }}>
                Товар спишеться зі складу за собівартістю (підтягнеться автоматично або вкажіть вручну) та автоматично потрапить у «Витрати → Власні потреби власника» без списання з кас.
              </Alert>
            )}
            {kind === 'writeOff' && reason === 'own' && (
              <Alert color="blue" variant="light" style={{ gridColumn: '1 / -1' }}>
                Товар спишеться зі складу за собівартістю (підтягнеться автоматично або вкажіть вручну) та потрапить в «Операційні витрати → Поточні витрати на магазин» без списання з кас.
              </Alert>
            )}
            <Textarea label={reason === 'other' ? 'Коментар (обов’язковий)' : 'Коментар'} required={reason === 'other'} maxLength={500}
              autosize minRows={1} value={comment} onChange={(e) => setComment(e.currentTarget.value)} />
          </section>
          <section className="ledger-form-block draft-products">
            <header><h3><MetricLabel icon={IconPackage}>Товари</MetricLabel></h3><span>{lines.length}</span></header>
            <BarcodeScannerBar
              label="Сканер штрихкоду"
              disabled={busy}
              onScanned={handleScannedProduct}
            />
            <Select
              label="Додати товар"
              placeholder="Назва, артикул або штрихкод від двох символів"
              leftSection={<IconSearch size={16} />}
              rightSection={productSearch.loading ? <Loader size={14} /> : undefined}
              disabled={lines.length >= 250}
              searchable
              filter={serverPassthroughFilter}
              value={null}
              searchValue={productSearch.searchValue}
              onSearchChange={productSearch.onSearchChange}
              nothingFoundMessage={
                productSearch.loading
                  ? 'Пошук…'
                  : productSearch.searchValue.trim().length < 2
                    ? 'Введіть щонайменше 2 символи'
                    : 'Нічого не знайдено'
              }
              data={productSearch.items
                .filter((p) => !lines.some((l) => l.productId === p.id))
                .map((p) => ({ value: p.id, label: p.name + ' · ' + p.sku }))}
              onChange={(value, item) => {
                if (value && item) {
                  const picked = productSearch.items.find((p) => p.id === value)
                  const defaultPrice = kind === 'income' && picked ? formatPriceInput(picked.lastPurchasePrice) : ''
                  setLines((l) => [...l, { productId: value, title: item.label, quantity: kind === 'recount' ? '' : '1', price: defaultPrice }])
                  productSearch.markSelectedLabel(item.label)
                }
              }}
            />
            {refs.status === 'error' && <Button variant="subtle" onClick={refs.reload}>Повторити завантаження складів і організацій</Button>}
            {kind === 'recount' && <Text size="sm" c="dimmed">Облікову кількість консоль запам’ятає під час збереження чернетки.</Text>}
            {lines.length > 0 && <ol className="draft-line-list" data-quantity-only={!showCostPrice || undefined}>
              {lines.map((line, index) => {
                const flashMode =
                  scanFlash?.productId === line.productId
                    ? scanFlash.seq % 2 === 0
                      ? 'a'
                      : 'b'
                    : undefined
                return (
                <li key={line.productId} data-scan-flash={flashMode}>
                  <ProductCode id={line.productId} /><strong className="draft-product-name">{line.title}</strong>
                  <TextInput label={text.amount} aria-label={text.amount + ' ' + line.title} type="number" required
                    min={kind === 'recount' ? '0' : '0.001'} max="1000000" step="0.001" value={line.quantity}
                    onChange={(e) => update(index, 'quantity', e.currentTarget.value)} />
                  {showCostPrice && (
                    <>
                      <TextInput
                        label={kind === 'income' ? 'Ціна, грн' : 'Собівартість'}
                        aria-label={(kind === 'income' ? 'Ціна ' : 'Собівартість ') + line.title}
                        placeholder={kind === 'income' ? undefined : 'Авто'}
                        type="number"
                        required={kind === 'income'}
                        min={kind === 'income' ? '0.01' : '0'}
                        max="100000000"
                        step="0.01"
                        value={line.price}
                        onChange={(e) => update(index, 'price', e.currentTarget.value)}
                      />
                      <div className="draft-line-sum">
                        <span>Сума</span>
                        <strong>{amounts[index] !== null ? formatKopecks(amounts[index]) : 'Авто'}</strong>
                      </div>
                    </>
                  )}
                  <ActionIcon className="draft-remove" variant="subtle" color="gray" aria-label={'Прибрати ' + line.title}
                    onClick={() => setLines((old) => old.filter((_, i) => i !== index))}>
                    <IconTrash size={16} />
                  </ActionIcon>
                </li>
                )
              })}
            </ol>}
          </section>
          {error && <Alert color="red" role="alert">{error}</Alert>}
        </Stack>
      </form>
    </AppEditorModal>
  )
}

// Card block of a stock operation: expected or recorded movement, editing, deleting, posting, and storno.
export function StockOperationActions({
  doc,
  refresh,
  onDeleted,
  onDialogChange,
}: {
  doc: Doc
  refresh: () => void
  onDeleted?: () => void
  onDialogChange: (opened: boolean) => void
}) {
  const url = 'stock-operations/' + doc.id
  const query = useRegister<State>(url)
  const [action, updateAction] = useState<'post' | 'edit' | 'delete' | 'unpost' | 'identify' | null>(null)
  const [selectedSupplier, setSelectedSupplier] = useState<Ref | null>(null)
  const searchSuppliers = useCallback(async (q: string, signal: AbortSignal) => {
    const res = await read<Page<Ref>>('partners?q=' + encodeURIComponent(q), { signal })
    return res.response.ok && res.data ? res.data.items : []
  }, [])
  const supplierSearch = useAccountingAsyncSelect<Ref>({
    search: searchSuppliers,
    minLength: 1,
    debounceMs: 250,
    enabled: action === 'identify',
    fetchWhenEmpty: true,
  })
  const supplierOptions = useMemo(() => {
    const opts = supplierSearch.items.map((r) => ({ value: r.id, label: r.title }))
    if (selectedSupplier && !opts.some((o) => o.value === selectedSupplier.id)) {
      opts.unshift({ value: selectedSupplier.id, label: selectedSupplier.title })
    }
    return opts
  }, [selectedSupplier, supplierSearch.items])
  const supplierId = selectedSupplier?.id ?? null
  const [deleteRevision, setDeleteRevision] = useState('')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const { can } = usePermissions()
  const canLinkShop = can(PermissionKeys.Catalog.RunImport)
  const [linkUnlinkedToShop, setLinkUnlinkedToShop] = useState(true)
  function setAction(next: typeof action) {
    if (next === 'delete' && query.data) setDeleteRevision(query.data.revision)
    updateAction(next)
    onDialogChange(next !== null)
    if (!next) setError('')
  }
  if (!query.data) return <PageState kind={query.status === 'ready' ? 'empty' : query.status} onRetry={query.reload} />
  const state = query.data
  const kind = state.kind as StockKind
  const draft = state.status === 'draft'
  const posted = state.status === 'posted'
  const storeHeading = kind === 'transfer' && state.targetStore ? `${state.store} → ${state.targetStore}` : state.store
  const negative = state.lines.some((l) => l.after < 0)
  const reservedConflicts = state.lines.filter(conflictsWithShopReservation)
  const reservedConflict = reservedConflicts.length > 0
  // Only receipts, write-offs, and transfers need the opening first; a recount itself states the quantity on the shelf.
  const unopened = kind === 'recount' ? [] : state.lines.filter((l) => l.firstMovement)
  const unlinked = kind === 'income' ? state.lines.filter((l) => l.unlinkedFromShop) : []
  const openingWarning = unopened.length > 0 && (
    <Alert color="orange" title="Спершу введіть початковий залишок">
      {unopened.length === 1
        ? <>Товар «{unopened[0].title}» ще не має руху</>
        : <>Товари {unopened.map((l) => '«' + l.title + '»').join(', ')} ще не мають руху</>}{' '}
      {kind === 'transfer' && state.targetStore
        ? `на складі ${state.store} або ${state.targetStore}`
        : `на складі ${state.store}`}. Після
      проведення ввести для {unopened.length === 1 ? 'нього' : 'них'} початковий залишок
      уже не вийде, і склад покаже лише кількість із цієї операції. Якщо товар уже лежав на полиці, спершу введіть
      початковий залишок у «Склад → Залишки» або проведіть перерахунок.
    </Alert>
  )
  const reservedWarning = reservedConflict && (
    <Alert color="orange" title="Конфлікт із резервом інтернет-магазину">
      Після проведення залишок стане меншим за зарезервовану кількість для{' '}
      {reservedConflicts.map((l) => `«${l.title}» (залишиться ${quantity(l.after)}, у резерві ${quantity(l.reservedQuantity ?? 0)})`).join(', ')}.
    </Alert>
  )
  async function post() {
    if (busy) return
    setBusy(true)
    setError('')
    try {
      const result = await save(url + '/post', {
        revision: state.revision,
        linkUnlinkedToShop: kind === 'income' && unlinked.length > 0 && canLinkShop && linkUnlinkedToShop,
      })
      if (!result.response.ok) {
        setError(problemMessage(result.error, 'Операцію не проведено.'))
        query.reload()
        return
      }
      setAction(null)
      query.reload()
      refresh()
    } catch {
      setError('Немає зв’язку. Повторіть дію, коли з’єднання відновиться.')
    } finally {
      setBusy(false)
    }
  }
  async function deleteDraft() {
    if (busy) return
    setBusy(true)
    setError('')
    try {
      const result = await remove(url + '?expectedRevision=' + encodeURIComponent(deleteRevision))
      if (!result.response.ok) {
        setError(problemMessage(result.error, 'Не вдалося видалити чернетку.'))
        query.reload()
        return
      }
      notifySuccess('Чернетку видалено.')
      setAction(null)
      onDeleted?.()
    } catch {
      setError('Немає зв’язку. Повторіть дію, коли з’єднання відновиться.')
    } finally {
      setBusy(false)
    }
  }
  async function unpostOperation() {
    if (busy) return
    setBusy(true)
    setError('')
    try {
      const result = await save(url + '/unpost')
      if (!result.response.ok) {
        setError(problemMessage(result.error, 'Не вдалося скасувати проведення.'))
        query.reload()
        return
      }
      notifySuccess('Проведення скасовано.')
      setAction(null)
      query.reload()
      refresh()
    } catch {
      setError('Немає зв’язку. Повторіть дію, коли з’єднання відновиться.')
    } finally {
      setBusy(false)
    }
  }
  if (state.status === 'cancelled') {
    return (
      <Stack className="invoice-operation" gap="sm">
        <Text size="sm" c="dimmed">{storeHeading}</Text>
        <Text c="dimmed">Складську операцію скасовано.</Text>
      </Stack>
    )
  }
  return (
    <Stack className="invoice-operation" gap="md">
      <Group justify="space-between" wrap="wrap">
        <div>
          <Text size="sm" c="dimmed">{storeHeading}</Text>
          <Title order={3}>{draft ? 'Підготовка до проведення' : 'Рух складу проведено'}</Title>
        </div>
        <Group gap="xs" wrap="wrap">
          {draft && can(PermissionKeys.Accounting.Edit) && (
            <>
              <Button variant="default" onClick={() => setAction('edit')}>Редагувати</Button>
              <Button variant="light" color="red" leftSection={<IconTrash size={15} />} onClick={() => setAction('delete')}>
                Видалити чернетку
              </Button>
            </>
          )}
          {draft && can(PermissionKeys.Accounting.Post) && <Button onClick={() => setAction('post')}>Перевірити й провести</Button>}
          {posted && kind === 'income' && can(PermissionKeys.Accounting.Post) && <Button variant="light"
            onClick={() => setAction('identify')}>Вказати постачальника закупівлі</Button>}
          {posted && can(PermissionKeys.Accounting.Post) && (
            <Button variant="light" color="orange" leftSection={<IconRotateClockwise size={15} />} onClick={() => setAction('unpost')}>
              Скасувати проведення
            </Button>
          )}
        </Group>
      </Group>
      {action === 'identify' && <Modal opened title="Постачальник прийнятого товару" onClose={() => { if (!busy) setAction(null) }}>
        <Stack>
          <Text size="sm">Після підтвердження сума приймання увійде до боргу перед обраним постачальником.</Text>
          <Select
            label="Постачальник"
            searchable
            clearable
            filter={serverPassthroughFilter}
            rightSection={supplierSearch.loading ? <Loader size={14} /> : undefined}
            searchValue={supplierSearch.searchValue}
            onSearchChange={supplierSearch.onSearchChange}
            value={supplierId}
            onChange={(val, item) => {
              setSelectedSupplier(val && item ? { id: val, title: item.label } : null)
              supplierSearch.markSelectedLabel(item?.label ?? null)
            }}
            data={supplierOptions}
            nothingFoundMessage={supplierSearch.loading ? 'Пошук…' : 'Постачальників не знайдено'}
          />
          {error && <Alert color="red">{error}</Alert>}
          <Group justify="end">
            <Button variant="default" disabled={busy} onClick={() => setAction(null)}>Скасувати</Button>
            <Button loading={busy} disabled={!supplierId} onClick={async () => {
              setBusy(true); setError('')
              try {
                const result = await save(url + '/identify-purchase', { partnerId:supplierId, revision:state.revision })
                if (!result.response.ok) { setError(problemMessage(result.error, 'Не вдалося вказати постачальника.')); return }
                setAction(null); refresh()
              } catch { setError('Перевірте зв’язок і повторіть дію.') } finally { setBusy(false) }
            }}>Підтвердити закупівлю</Button>
          </Group>
        </Stack>
      </Modal>}
      {(state.reason || state.comment) && <Text size="sm">
        {state.reason && <>Причина · <b>{writeOffReasons[state.reason] ?? state.reason}</b>{state.comment && ' · '}</>}
        {state.comment}
      </Text>}
      {draft && openingWarning}
      {draft && reservedWarning}
      {draft && kind === 'income' && unlinked.length > 0 && (
        <Alert color="blue" variant="light">
          {unlinked.length === 1
            ? `Товар «${unlinked[0].title}» ще не прив’язаний до жодного складу вітрини.`
            : `${unlinked.length} товари ще не прив’язані до жодного складу вітрини.`}{' '}
          Під час проведення їх можна одразу підключити до складу «{state.store}», щоб залишок оновився на сайті.
        </Alert>
      )}
      <Movement state={state} />
      <Modal opened={action === 'post'} onClose={() => { if (!busy) setAction(null) }} title={stockOperationNames[kind]} size="lg">
        <Stack>
          <Text fw={600}>{storeHeading} · № {state.number}</Text>
          <Movement state={state} />
          {kind === 'recount' && <Text size="sm">Рух — різниця між фактом і обліком на момент збереження чернетки.</Text>}
          {openingWarning}
          {reservedWarning}
          {kind === 'income' && unlinked.length > 0 && (
            canLinkShop ? (
              <Checkbox
                checked={linkUnlinkedToShop}
                disabled={busy}
                onChange={(e) => setLinkUnlinkedToShop(e.currentTarget.checked)}
                label={`Прив’язати непідключені товари (${unlinked.length}) до вітрини складу «${state.store}»`}
                description="Одразу синхронізує новий складський залишок цих товарів із вітриною інтернет-магазину."
              />
            ) : (
              <Alert color="blue" variant="light">
                {unlinked.length} товар(ів) не прив’язано до складу вітрини — їхній залишок на сайті не зміниться, доки склад не підключить адміністратор.
              </Alert>
            )
          )}
          {negative && <Alert color="orange">На цьому складі бракує товару для цієї операції.</Alert>}
          {error && <Alert color="red">{error}</Alert>}
          <Group justify="end">
            <Button variant="default" onClick={() => setAction(null)} disabled={busy}>Закрити</Button>
            <Button disabled={negative || reservedConflict || !draft} loading={busy} onClick={post}>Провести</Button>
          </Group>
        </Stack>
      </Modal>
      <Modal opened={action === 'delete'} onClose={() => { if (!busy) setAction(null) }} title="Видалити чернетку?" size="sm">
        <Stack>
          <Text size="sm">Чернетку № {state.number} буде видалено без можливості відновлення.</Text>
          {(error || deleteRevision !== state.revision) && <Alert color="red">{error || 'Чернетку змінили. Закрийте підтвердження й перегляньте актуальні позиції.'}</Alert>}
          <Group justify="end">
            <Button variant="default" onClick={() => setAction(null)} disabled={busy}>Скасувати</Button>
            <Button color="red" loading={busy} disabled={deleteRevision !== state.revision} onClick={deleteDraft}>Видалити чернетку</Button>
          </Group>
        </Stack>
      </Modal>
      <Modal opened={action === 'unpost'} onClose={() => { if (!busy) setAction(null) }} title="Скасувати проведення?" size="md">
        <Stack>
          <Text size="sm">
            Проведення операції № {state.number} ({storeHeading}) буде скасовано, а залишки на складі повернуться до попереднього стану.
          </Text>
          {error && <Alert color="red">{error}</Alert>}
          <Group justify="end">
            <Button variant="default" onClick={() => setAction(null)} disabled={busy}>Назад</Button>
            <Button color="orange" loading={busy} onClick={unpostOperation}>Скасувати проведення</Button>
          </Group>
        </Stack>
      </Modal>
      {action === 'edit' && <StockOperationForm kind={kind}
        initial={{ state, lines: state.lines.map((l) => ({
          productId: l.productId, title: l.title + (l.sku ? ' · ' + l.sku : ''),
          quantity: String(l.quantity), price: l.price == null ? '' : String(l.price),
        })) }}
        onClose={() => setAction(null)}
        onSaved={() => { setAction(null); query.reload(); refresh() }} />}
    </Stack>
  )
}

function Movement({ state }: { state: State }) {
  const recount = state.kind === 'recount'
  const income = state.kind === 'income'
  const showReserved = state.lines.some((l) => l.reservedQuantity != null && l.reservedQuantity > 0)
  return (
    <Grid columns={['Товар', ...(recount ? ['Облік', 'Факт'] : ['Кількість']), ...(income ? ['Ціна'] : []), 'Було', 'Рух', state.status === 'draft' ? 'Стане' : 'Стало', ...(showReserved ? ['У резерві'] : [])]}>
      {state.lines.map((l) => {
        const belowReserve = conflictsWithShopReservation(l)
        return (
          <Table.Tr key={l.productId}>
            <Table.Td><ProductCode id={l.productId} /><strong>{l.title}</strong><Text size="xs" c="dimmed">{l.sku}</Text></Table.Td>
            {recount && <Table.Td className="ledger-number">{l.book == null ? '—' : quantity(l.book)}</Table.Td>}
            <Table.Td className="ledger-number">{quantity(l.quantity)}</Table.Td>
            {income && <Table.Td className="register-money">{money(l.price == null ? null : l.price.toFixed(2), 'UAH')}</Table.Td>}
            <Table.Td className="ledger-number">{quantity(l.before)}</Table.Td>
            <Table.Td className="ledger-number">{signed(l.change)}</Table.Td>
            <Table.Td className="ledger-number" fw={600} c={l.after < 0 || belowReserve ? 'red' : undefined}>{quantity(l.after)}</Table.Td>
            {showReserved && (
              <Table.Td className="ledger-number" c={belowReserve ? 'orange' : undefined}>
                {l.reservedQuantity != null ? quantity(l.reservedQuantity) : '—'}
              </Table.Td>
            )}
          </Table.Tr>
        )
      })}
    </Grid>
  )
}
