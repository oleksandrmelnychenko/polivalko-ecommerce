import { Button, CloseButton, Group, Loader, Select, Textarea, TextInput } from '@mantine/core'
import { IconChevronRight, IconCopy, IconFileInvoice, IconFileText, IconPlus, IconSearch, IconSend } from '@tabler/icons-react'
import { useCallback, useMemo, useRef, useState, type ReactNode } from 'react'
import { useSearchParams } from 'react-router-dom'
import { problemTitle } from '@polivalko/shared/api/problem'
import { compareSortableValues, searchRecords, ukCompare } from '@polivalko/shared/lib/searchEngine'
import { usePermissions } from '@/features/auth'
import { read, save, useRegister, type Page, type Partner } from '@/shared/api/accounting'
import { apiFetch } from '@/shared/api/client'
import { withCsrf } from '@/shared/api/csrf'
import { PermissionKeys } from '@/shared/auth/permissionKeys'
import { kyivDay, shiftDay } from '@/shared/lib/kyivTime'
import { serverPassthroughFilter, smartOptionsFilter, useAsyncSelectSearch } from '@/shared/lib/smartSelect'
import { AppDateInput } from '@/shared/ui/AppDateInput'
import { AppEditorModal } from '@/shared/ui/AppEditorModal'
import { MetricLabel } from '@/shared/ui/MetricCard'
import { SupplierFilter } from '@/shared/ui/SupplierFilter'
import { TableChip } from '@/shared/ui/TableChip'
import { dateLabel } from '@/shared/lib/salesFormat'
import './sales-offers.css'

type Focus = 'general' | 'irrigation'
type Draft = { mode: string; basis?: string; name: string; intro: string; items: {
  id: string; name: string; price: number; available: number; purchases: number; related: boolean; reason?: string
}[] }
export type Offer = { id: string; partner: string; day: string; body: string; focus: Focus;
  shipments: number; shipped: number; invoiceNumbers: string | null }
type Invoice = { id: string; number: string | null; day: string; amount: number }
export const uah = (amount: number | null) => amount === null ? '—' :
  amount.toLocaleString('uk-UA', { style: 'currency', currency: 'UAH', maximumFractionDigits: 2 })

function Compose({ initialPartner, opened, onClose, onIssued }: { initialPartner: string | null; opened: boolean; onClose: () => void; onIssued: (day: string) => void }) {
  const [partner, setPartner] = useState(initialPartner)
  const [selectedLabels, setSelectedLabels] = useState<Record<string, string>>({})
  const suppressedLabelRef = useRef<string | null>(null)
  const [focus, setFocus] = useState<Focus>('general')
  const [method, setMethod] = useState('statistics')
  const searchPartners = useCallback(async (q: string, signal: AbortSignal) => {
    const res = await read<Page<Partner>>('partners?q=' + encodeURIComponent(q), { signal })
    if (!res.response.ok) {
      throw new Error(problemTitle(res.error, 'Не вдалося завантажити довідник клієнтів'))
    }
    return res.data?.items ?? []
  }, [])
  const partnerSearch = useAsyncSelectSearch<Partner>({
    search: searchPartners,
    debounceMs: 250,
    minLength: 1,
    fetchWhenEmpty: true,
    enabled: opened,
  })
  const direct = useRegister<{ partner: Partner }>('partners/' + partner, opened && Boolean(partner))
  const options = new Map<string, string>()
  for (const p of partnerSearch.items) options.set(p.id, p.title)
  if (partner && selectedLabels[partner]) options.set(partner, selectedLabels[partner])
  if (direct.data) options.set(direct.data.partner.id, direct.data.partner.title)
  const [draft, setDraft] = useState<Draft>()
  const [body, setBody] = useState('')
  const [manualAmount, setManualAmount] = useState('')
  const [quantities, setQuantities] = useState<Record<string, string>>({})
  const invalidQuantity = draft?.items.some(i => !Number.isFinite(Number(quantities[i.id])) || Number(quantities[i.id]) <= 0 || Number(quantities[i.id]) > i.available)
  const lines = draft?.items.map(i => ({ ...i, qty: Number(quantities[i.id] || 0),
    sum: Math.round(i.price * Number(quantities[i.id] || 0) * 100) / 100 })) ?? []
  const total = lines.reduce((sum, i) => sum + i.sum, 0)
  const offerTotal = lines.length ? total : draft?.mode === 'manual' && manualAmount !== '' ? Number(manualAmount) : null
  const invalidTotal = offerTotal != null && (!Number.isFinite(offerTotal) || offerTotal < 0)
  const finalText = [body.trim(), ...lines.map(i => i.name + ' · ' + i.qty + ' × ' + uah(i.price) + ' = ' + uah(i.sum)),
    ...(offerTotal != null ? ['Разом ' + uah(offerTotal)] : [])].join('\n\n')
  const [day, setDay] = useState(kyivDay(new Date()))
  const [issueId, setIssueId] = useState('')
  const [pending, setPending] = useState<'draft' | 'issue' | null>(null)
  const busy = pending !== null
  const [message, setMessage] = useState('')
  async function generate() {
    if (!partner) return
    setPending('draft')
    setMessage('')
    try {
      const result = await withCsrf(async headers => {
        const response = await apiFetch('/api/v1/console/business-analytics/offer-draft?' +
          new URLSearchParams({ partner, focus, method }), { method: 'POST', headers })
        const payload = await response.json().catch(() => undefined)
        return response.ok ? { data: payload as Draft } : { error: payload }
      })
      if (!result.data) throw new Error(result.error?.title ?? 'Не вдалося підготувати чернетку')
      const next = result.data
      setDraft(next)
      setIssueId(crypto.randomUUID())
      setQuantities(Object.fromEntries(next.items.map(i => [i.id, String(Math.min(i.available, 1))])))
      setBody('Для ' + next.name + '\n\n' + next.intro)
    } catch (error) { setMessage(error instanceof Error ? error.message : 'Сервіс недоступний') }
    finally { setPending(null) }
  }
  async function record() {
    setPending('issue')
    setMessage('')
    try {
      const result = await save('offers/' + issueId, { partnerId: partner, day, focus, body: finalText,
        selectionBasis: draft?.mode === 'manual' ? 'manual' : draft?.basis }, 'PUT')
      if (!result.response.ok) throw new Error(problemTitle(result.error, 'Не вдалося зареєструвати пропозицію'))
      setDraft(undefined)
      setBody('')
      onIssued(day)
    } catch (error) { setMessage(error instanceof Error ? error.message : 'Не вдалося зберегти') }
    finally { setPending(null) }
  }
  function startManual() {
    setDraft({ mode: 'manual', name: '', intro: '', items: [] })
    setBody('')
    setIssueId(crypto.randomUUID())
    setMessage('')
  }
  return <AppEditorModal opened={opened} onClose={() => { if (!busy) onClose() }} dirty={!!draft && !busy} size="standard" className="offer-editor"
    title={<MetricLabel icon={IconFileText}>Нова пропозиція</MetricLabel>}
    footer={draft && <div className="offer-actions"><Button radius="xl" variant="default" leftSection={<IconCopy size={16} />} disabled={!body.trim() || invalidQuantity || invalidTotal || busy} onClick={async () => {
      try { await navigator.clipboard.writeText(finalText); setMessage('Текст пропозиції скопійовано.') }
      catch { setMessage('Копіювання недоступне в цьому браузері.') }
    }}>Скопіювати</Button>
      <Button radius="xl" leftSection={<IconSend size={16} />} loading={pending === 'issue'} disabled={!body.trim() || finalText.length > 8000 || invalidQuantity || invalidTotal || !day || day > kyivDay(new Date()) || busy} onClick={record}>Зареєструвати пропозицію</Button></div>}>
    <div className="offer-section">
      <div className="offer-fields">
        <Select
          searchable
          clearable
          filter={serverPassthroughFilter}
          disabled={!!draft || busy}
          label="Клієнт"
          placeholder="Знайдіть за назвою"
          value={partner}
          rightSection={partnerSearch.loading ? <Loader size={14} /> : undefined}
          onChange={(val) => {
            setPartner(val)
            const chosenLabel = val ? options.get(val) : undefined
            if (val && chosenLabel) {
              setSelectedLabels((prev) => ({ ...prev, [val]: chosenLabel }))
              suppressedLabelRef.current = chosenLabel
              partnerSearch.suppressNextLabelSearch(chosenLabel)
            } else {
              suppressedLabelRef.current = null
            }
          }}
          onSearchChange={(next) => {
            if (suppressedLabelRef.current !== null && next === suppressedLabelRef.current) {
              suppressedLabelRef.current = null
              return
            }
            suppressedLabelRef.current = null
            partnerSearch.onSearchChange(next)
          }}
          data={[...options].map(([value, label]) => ({ value, label }))}
          nothingFoundMessage={partnerSearch.loading ? 'Пошук…' : 'Клієнта не знайдено'}
        />
        <Select disabled={!!draft || busy} label="Напрям пропозиції" value={focus} allowDeselect={false} data={[{value:'general',label:'Асортимент для клієнта'},
          {value:'irrigation',label:'Комплектація поливу'}]} onChange={v => setFocus(v === 'irrigation' ? v : 'general')} />
        <Select disabled={busy} label="Підготовка чернетки" value={method} allowDeselect={false}
          data={[{value:'statistics',label:'За статистикою продажів'}, {value:'openai',label:'Статистика й текст від ШІ'}]}
          onChange={value => setMethod(value ?? 'statistics')} />
      </div>
      {partnerSearch.error && <Button variant="default" onClick={() => partnerSearch.reset('')}>Оновити довідник</Button>}
      <div className="offer-actions">
        <Button variant="default" disabled={!partner || busy} loading={pending === 'draft'} onClick={generate}>{draft ? 'Створити іншу чернетку' : 'Підготувати чернетку'}</Button>
        {!draft && <Button variant="default" disabled={!partner || busy} onClick={startManual}>Внести готовий розрахунок</Button>}
      </div>
    </div>
    {draft && <div className="offer-section">
      <p>{draft.mode === 'manual' ? 'Внесіть підготовлений розрахунок.' :
        draft.basis === 'statistics' ? 'Товари підібрано за статистикою продажів.' : 'Товари підібрано з каталогу.'}
        {draft.mode === 'ai' && ' Вступ підготував ШІ.'}
        {draft.mode === 'provider-unconfigured' && ' ШІ-помічник ще не налаштований — використано стандартний вступ.'}
        {draft.mode === 'provider-unavailable' && ' ШІ-помічник тимчасово недоступний — використано стандартний вступ.'}</p>
      {lines.length > 0 && <div className="offer-lines">{lines.map(i => <div className="offer-line" key={i.id}>
        <div><strong>{i.name}</strong><p>{uah(i.price)} за одиницю · доступно {i.available}</p>
          <small>{i.reason || (i.purchases ? `Кількість покупок клієнта: ${i.purchases}` : i.related ? 'Раніше купував цю категорію' : 'З доступного асортименту')}</small></div>
        <TextInput type="number" min="0.001" step="0.001" max={i.available} label="Кількість" aria-label={'Кількість · ' + i.name}
          value={quantities[i.id] ?? ''} onChange={e => setQuantities({ ...quantities,[i.id]:e.currentTarget.value })} />
        <b className="offer-amount">{uah(i.sum)}</b>
      </div>)}</div>}
      {lines.length > 0 && <strong className="offer-total">{invalidQuantity ? 'Перевірте кількість і залишок.' : 'Разом ' + uah(total)}</strong>}
      <Textarea autosize minRows={5} maxLength={8000} label="Текст для клієнта" value={body} onChange={e => setBody(e.currentTarget.value)} />
      <div className="offer-fields">
        {draft.mode === 'manual' && <TextInput type="number" min="0" step="0.01" label="Сума пропозиції, грн" value={manualAmount}
          onChange={e => setManualAmount(e.currentTarget.value)} error={invalidTotal ? 'Перевірте суму' : undefined} />}
        <AppDateInput label="Дата видачі пропозиції" value={day} max={kyivDay(new Date())} onChange={setDay} />
      </div>
    </div>}
    {message && <p className="offer-feedback" role="status">{message}</p>}
  </AppEditorModal>
}

function LinkInvoice({ offer, changed }: { offer: string; changed: () => void }) {
  const result = useRegister<Invoice[]>('offers/' + offer + '/invoices')
  const [invoice, setInvoice] = useState<string | null>(null)
  const [message, setMessage] = useState('')
  const [busy, setBusy] = useState(false)
  async function link() {
    if (!invoice) return
    setBusy(true)
    try {
      const r = await save('offers/' + offer + '/invoices/' + invoice, {}, 'PUT')
      if (!r.response.ok) throw new Error(problemTitle(r.error, 'Не вдалося пов’язати накладну'))
      setInvoice(null)
      setMessage('Відвантаження пов’язано.')
      changed()
      result.reload()
    } catch (e) { setMessage(e instanceof Error ? e.message : 'Помилка збереження') }
    finally { setBusy(false) }
  }
  return <div className="offer-invoice">
    {result.status === 'error' || result.status === 'forbidden' ? <Button variant="default" onClick={result.reload}>Повторити завантаження накладних</Button>
      : <Select searchable filter={smartOptionsFilter} label="Видаткова накладна клієнта" value={invoice} onChange={setInvoice}
        placeholder={result.isFetching ? 'Завантаження…' : 'Оберіть накладну'} nothingFoundMessage="Немає відповідних накладних"
        data={(result.data ?? []).map(d => ({ value: d.id, label: (d.number ?? 'Без номера') + ' · ' + dateLabel(d.day) + ' · ' + uah(d.amount) }))} />}
    <Button variant="default" disabled={!invoice || busy} onClick={link}>Пов’язати відвантаження</Button>
    {message && <p role="status">{message}</p>}
  </div>
}

type OfferSort = 'day_desc' | 'day_asc' | 'partner_asc' | 'partner_desc' | 'shipped_desc' | 'shipped_asc'

const OFFER_SORT_OPTIONS: { value: OfferSort; label: string }[] = [
  { value: 'day_desc', label: 'Дата: новіші спочатку' },
  { value: 'day_asc', label: 'Дата: старіші спочатку' },
  { value: 'partner_asc', label: 'Клієнт: А → Я' },
  { value: 'partner_desc', label: 'Клієнт: Я → А' },
  { value: 'shipped_desc', label: 'Відвантажено: більше спочатку' },
  { value: 'shipped_asc', label: 'Відвантажено: менше спочатку' },
]

export function OfferLedger({ rows, changed, showFocusFilter = true }: { rows: Offer[]; changed: () => void; showFocusFilter?: boolean }) {
  const { can } = usePermissions()
  const [selectedId, setSelectedId] = useState('')
  const [opened, setOpened] = useState(false)
  const [search, setSearch] = useState('')
  const [focusFilter, setFocusFilter] = useState<'all' | Focus>('all')
  const [statusFilter, setStatusFilter] = useState<'all' | 'shipped' | 'pending'>('all')
  const [sort, setSort] = useState<OfferSort>('day_desc')

  const filteredRows = useMemo(() => {
    let list = rows
    if (showFocusFilter && focusFilter !== 'all') {
      list = list.filter(o => o.focus === focusFilter)
    }
    if (statusFilter === 'shipped') {
      list = list.filter(o => o.shipments > 0)
    } else if (statusFilter === 'pending') {
      list = list.filter(o => o.shipments === 0)
    }
    if (search.trim()) {
      list = searchRecords(list, search, {
        fields: [
          { name: 'partner', weight: 10, value: o => o.partner },
          { name: 'invoices', weight: 9, isCode: true, value: o => o.invoiceNumbers },
          { name: 'day', weight: 6, isCode: true, value: o => o.day },
          { name: 'body', weight: 5, value: o => o.body },
        ],
      }).map(hit => hit.item)
    }
    const [field, dir] = sort.split('_') as ['day' | 'partner' | 'shipped', 'asc' | 'desc']
    const factor = dir === 'desc' ? -1 : 1
    return [...list].sort((a, b) => {
      const av = field === 'shipped' ? (a.shipments > 0 ? a.shipped : null) : a[field]
      const bv = field === 'shipped' ? (b.shipments > 0 ? b.shipped : null) : b[field]
      const aEmpty = av === null || av === undefined || av === ''
      const bEmpty = bv === null || bv === undefined || bv === ''
      if (aEmpty && bEmpty) return ukCompare(a.partner, b.partner)
      if (aEmpty) return 1
      if (bEmpty) return -1
      return compareSortableValues(av, bv) * factor || ukCompare(a.partner, b.partner)
    })
  }, [focusFilter, rows, search, showFocusFilter, sort, statusFilter])

  const selected = rows.find(row => row.id === selectedId)
  // Issued offers persist the sent text. Only the explicit closing total is a quote amount.
  const lastLine = selected?.body.trimEnd().split('\n').pop()?.trim()
  const quoted = lastLine?.match(/^Разом\s+([\d\s.,]+\s*(?:₴|грн\.?|UAH))$/iu)?.[1]
  const hasFilters = Boolean(search.trim() || (showFocusFilter && focusFilter !== 'all') || statusFilter !== 'all' || sort !== 'day_desc')

  if (!rows.length) return <p className="offer-feedback">За вибраний період немає зареєстрованих пропозицій.</p>
  return <>
    <Group gap="xs" wrap="wrap" mb="sm">
      <TextInput
        size="xs"
        radius="xl"
        style={{ flex: '1 1 200px' }}
        aria-label="Пошук пропозицій"
        placeholder="Клієнт, накладна або текст…"
        leftSection={<IconSearch size={14} />}
        rightSection={search ? <CloseButton size="xs" aria-label="Очистити пошук" onClick={() => setSearch('')} /> : null}
        value={search}
        onChange={e => setSearch(e.currentTarget.value)}
      />
      {showFocusFilter && (
        <Select
          size="xs"
          radius="xl"
          aria-label="Напрям пропозиції"
          allowDeselect={false}
          filter={smartOptionsFilter}
          value={focusFilter}
          onChange={v => setFocusFilter(v === 'general' || v === 'irrigation' ? v : 'all')}
          data={[
            { value: 'all', label: 'Усі напрями' },
            { value: 'general', label: 'Асортимент' },
            { value: 'irrigation', label: 'Полив' },
          ]}
          style={{ width: 155 }}
        />
      )}
      <Select
        size="xs"
        radius="xl"
        aria-label="Статус відвантаження"
        allowDeselect={false}
        filter={smartOptionsFilter}
        value={statusFilter}
        onChange={v => setStatusFilter(v === 'shipped' || v === 'pending' ? v : 'all')}
        data={[
          { value: 'all', label: 'Усі статуси' },
          { value: 'shipped', label: 'Є відвантаження' },
          { value: 'pending', label: 'Очікує відвантаження' },
        ]}
        style={{ width: 180 }}
      />
      <Select
        size="xs"
        radius="xl"
        aria-label="Сортування пропозицій"
        allowDeselect={false}
        filter={smartOptionsFilter}
        value={sort}
        onChange={v => { if (v) setSort(v as OfferSort) }}
        data={OFFER_SORT_OPTIONS}
        style={{ width: 215 }}
      />
      {hasFilters && (
        <Button size="xs" variant="subtle" radius="xl" onClick={() => { setSearch(''); setFocusFilter('all'); setStatusFilter('all'); setSort('day_desc') }}>
          Скинути
        </Button>
      )}
    </Group>
    {filteredRows.length === 0 ? (
      <p className="offer-feedback" role="status">За цими фільтрами пропозицій не знайдено.</p>
    ) : (
      <div className="offer-ledger">{filteredRows.map(o => <button type="button" key={o.id} className="offer-row" aria-haspopup="dialog"
        onClick={() => { setSelectedId(o.id); setOpened(true) }}><span className="offer-partner"><IconFileText size={17} aria-hidden="true" /><span><strong>{o.partner}</strong>
          <time dateTime={o.day}>{dateLabel(o.day)}</time></span></span>
          <TableChip tone={o.shipments ? 'success' : 'neutral'} value={o.shipments ? 'Є відвантаження' : 'Очікує відвантаження'} />
          <b className="offer-amount">{o.shipments ? uah(o.shipped) : '—'}</b><IconChevronRight size={16} aria-hidden="true" /></button>)}</div>
    )}
    <AppEditorModal opened={opened && !!selected} onClose={() => setOpened(false)} size="standard" className="offer-editor"
      title={<MetricLabel icon={IconSend}>Видана пропозиція</MetricLabel>}>
      {selected && <div className="offer-card">
        <section className="offer-section">
          <h3>{selected.partner}</h3>
          <div className="offer-card-meta"><time dateTime={selected.day}>{dateLabel(selected.day)}</time>
            <span>{selected.focus === 'irrigation' ? 'Комплектація поливу' : 'Асортимент для клієнта'}</span>
            <TableChip tone={selected.shipments ? 'success' : 'neutral'} value={selected.shipments ? 'Є відвантаження' : 'Очікує відвантаження'} /></div>
          <dl className="offer-card-sums">
            <div><dt>Сума пропозиції</dt><dd>{quoted ?? 'Не вказано окремо'}</dd></div>
            <div><dt>Відвантажено за накладними</dt><dd>{uah(selected.shipped)}</dd></div>
          </dl>
        </section>
        <section className="offer-section"><h3><MetricLabel icon={IconFileText}>Текст пропозиції</MetricLabel></h3>
          <p className="offer-letter">{selected.body}</p></section>
        <section className="offer-section"><h3><MetricLabel icon={IconFileInvoice}>Пов’язані накладні · {selected.shipments}</MetricLabel></h3>
          <p>{selected.invoiceNumbers ?? 'Накладних ще немає.'}</p>
          {opened && can(PermissionKeys.Accounting.Edit) && <LinkInvoice key={selected.id} offer={selected.id} changed={changed} />}
        </section>
      </div>}
    </AppEditorModal></>
}

const ISO_DAY_RE = /^\d{4}-\d{2}-\d{2}$/

function clampOfferRange(
  rawFrom: string,
  rawTo: string,
  today: string,
  defaultFrom: string,
  changed?: 'from' | 'to',
): [string, string] {
  let nextFrom = ISO_DAY_RE.test(rawFrom) ? rawFrom : defaultFrom
  let nextTo = ISO_DAY_RE.test(rawTo) ? rawTo : today
  if (nextFrom > nextTo) [nextFrom, nextTo] = [nextTo, nextFrom]
  if (nextTo > today) nextTo = today
  if (nextFrom > nextTo) nextFrom = nextTo
  const minFrom = shiftDay(nextTo, -365)
  if (nextFrom < minFrom) {
    if (changed === 'from') {
      nextTo = shiftDay(nextFrom, 365)
      if (nextTo > today) {
        nextTo = today
        nextFrom = shiftDay(nextTo, -365)
      }
    } else {
      nextFrom = minFrom
    }
  }
  return [nextFrom, nextTo]
}

export function SalesOffers({ sectionSelect }: { sectionSelect?: ReactNode }) {
  const [params, setParams] = useSearchParams()
  const initialPartner = params.get('partner')
  const [opened, setOpened] = useState(Boolean(initialPartner))
  const [session, setSession] = useState(0)
  const [notice, setNotice] = useState('')
  const { can } = usePermissions()
  const today = kyivDay(new Date())
  const defaultFrom = today.slice(0, 7) + '-01'
  const rawFrom = params.get('from') || defaultFrom
  const rawTo = params.get('to') || today
  const [from, to] = clampOfferRange(rawFrom, rawTo, today, defaultFrom)

  const updateRange = useCallback(
    (nextFrom: string, nextTo: string, changed?: 'from' | 'to') => {
      const [safeFrom, safeTo] = clampOfferRange(nextFrom, nextTo, today, defaultFrom, changed)
      setParams(
        (current) => {
          const next = new URLSearchParams(current)
          if (safeFrom) next.set('from', safeFrom)
          else next.delete('from')
          if (safeTo) next.set('to', safeTo)
          else next.delete('to')
          return next
        },
        { replace: true },
      )
    },
    [defaultFrom, setParams, today],
  )

  const supplier = params.get('supplier')
  const history = useRegister<Offer[]>('offers?' + new URLSearchParams({ from, to, ...(supplier && { supplier }) }),
    Boolean(from && to && from <= to), { keepPrevious: false })
  return <div className="sales-offers">
    <div className="ba-toolbar offer-top-toolbar">
      {sectionSelect}
      <SupplierFilter compact through={to} />
      <div className="offer-date-range">
        <AppDateInput size="xs" radius="xl" aria-label="Від" value={from} max={to || today} onChange={(value) => updateRange(value, to, 'from')} />
        <span className="offer-date-sep" aria-hidden="true">–</span>
        <AppDateInput size="xs" radius="xl" aria-label="До" value={to} min={from || undefined} max={today} onChange={(value) => updateRange(from, value, 'to')} />
      </div>
      {supplier && <span className="offer-supplier-note">Враховано відвантажені позиції постачальника.</span>}
      <div className="offer-top-actions">
        {history.data && <span className="offer-count">Пропозицій <b>{history.data.length}</b></span>}
        {can(PermissionKeys.Accounting.Edit) && (
          <Button size="xs" radius="xl" leftSection={<IconPlus size={14} />} onClick={() => { setNotice(''); setSession(s => s + 1); setOpened(true) }}>
            Нова пропозиція
          </Button>
        )}
      </div>
    </div>
    <section className="pa-card">
      {notice && <p role="status" className="offer-feedback">{notice}</p>}
      {history.data ? <OfferLedger rows={history.data} changed={history.reload} /> : history.isFetching ? <p>Завантаження…</p> :
        <p role="status" className="offer-feedback">{history.problem?.title ?? 'Перевірте період до одного року.'} <Button radius="xl" variant="default" size="xs" onClick={history.reload}>Оновити</Button></p>}
    </section>
    {can(PermissionKeys.Accounting.Edit) && <Compose key={session} opened={opened} initialPartner={initialPartner} onClose={() => setOpened(false)}
      onIssued={day => {
        setOpened(false)
        setNotice('Пропозицію зареєстровано.')
        if (!from || !to || day < from || day > to) updateRange(day, day)
        else history.reload()
      }} />}
  </div>
}
