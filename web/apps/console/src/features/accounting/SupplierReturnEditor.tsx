import { ProductCode } from '@/shared/ui/ProductCode'
import { Alert, Button, CloseButton, Group, Modal, Stack, Table, Text, Textarea, TextInput } from '@mantine/core'
import { IconSearch } from '@tabler/icons-react'
import { useCallback, useRef, useState, type FormEvent } from 'react'
import { useLocation, useNavigate } from 'react-router-dom'
import { problemMessage } from '@/shared/api/problem'
import { useDebouncedSearch } from '@/shared/lib/useDebouncedSearch'
import { AppDateInput } from '@/shared/ui/AppDateInput'
import { DocumentLink } from '@/shared/ui/DocumentLink'
import { PageState } from '@/shared/ui/PageState'
import { notifySuccess } from '@/shared/ui/notify'
import { ACCOUNTING_DOCUMENT_CHANGED, formatKopecks, money, quantityText, read, save, statusNames, useRegister, type Doc, type Page } from './api'
import { Grid } from './RegisterTable'
import { isInteractiveClick, useRowNavigate } from './lib/rowNav'
import { supplierReturnAmount, supplierSelection, type SupplierReceipt, type SupplierReturn } from './lib/supplierReturn'

const quantity = (value: number) => quantityText(String(value))
const currency = (value: string | number) => money(String(value), 'UAH')
const today = () => new Intl.DateTimeFormat('sv-SE', { timeZone: 'Europe/Kyiv' }).format(new Date())
const valuesFrom = (draft?: SupplierReturn): Record<number, string> =>
  Object.fromEntries(draft?.lines.map(line => [line.position, String(line.quantity)]) ?? [])

export function SupplierReturnHistory({ receipt }: { receipt: SupplierReceipt }) {
  const { openDocument } = useRowNavigate()
  if (!receipt.returns.length) return null
  return <details open>
    <summary>Повернення за поставкою ({receipt.returns.length})</summary>
    <Grid columns={['Документ', 'Дата', 'Стан', 'Сума', 'Причина']}>
      {receipt.returns.map(r => <Table.Tr
        key={r.id}
        className="app-row-clickable"
        onClick={(e) => {
          if (isInteractiveClick(e)) return
          openDocument(r.id)
        }}
      >
        <Table.Td><DocumentLink id={r.id}>№ {r.number}</DocumentLink></Table.Td>
        <Table.Td>{r.day}</Table.Td><Table.Td>{statusNames[r.status] ?? r.status}</Table.Td>
        <Table.Td className="register-money">{currency(r.total)}</Table.Td><Table.Td>{r.reason}</Table.Td>
      </Table.Tr>)}
    </Grid>
  </details>
}

export function SupplierReceiptPicker({ onPick, onClose }: { onPick: (id: string) => void; onClose: () => void }) {
  const [committedTerm, setCommittedTerm] = useState('')
  const [page, setPage] = useState(1)
  const commitSearch = useCallback((nextQuery: string) => {
    setCommittedTerm(nextQuery.trim())
    setPage(1)
  }, [])
  const searchInput = useDebouncedSearch(committedTerm, commitSearch, 300)
  const query = useRegister<Page<Doc>>(
    'documents?' + new URLSearchParams({ register: 'in', queue: 'postedPurchases', q: committedTerm, page: String(page) }),
  )
  const choices = query.data?.items ?? []
  return <Modal opened onClose={onClose} title="Оберіть прибуткову накладну" size="lg">
    <Stack>
      <TextInput
        label="Пошук поставки"
        placeholder="Номер або постачальник"
        leftSection={<IconSearch size={16} />}
        rightSection={
          searchInput.text ? (
            <CloseButton size="sm" aria-label="Очистити пошук" onClick={searchInput.clear} />
          ) : undefined
        }
        value={searchInput.text}
        maxLength={160}
        onChange={(e) => searchInput.changeText(e.currentTarget.value)}
        onKeyDown={(e) => {
          if (e.key === 'Enter') searchInput.flush()
        }}
      />
      {!query.data ? <PageState kind={query.status === 'ready' ? 'empty' : query.status} onRetry={query.reload} /> :
        choices.length ? <Grid columns={['Прибуткова накладна', 'Постачальник', 'Дата', 'Сума']}>
          {choices.map(d => <Table.Tr
            key={d.id}
            className="app-row-clickable"
            onClick={(e) => {
              if (isInteractiveClick(e)) return
              onPick(d.id)
            }}
          >
            <Table.Td><Button variant="subtle" onClick={() => onPick(d.id)}>№ {d.number || d.sourceId}</Button></Table.Td>
            <Table.Td>{d.partnerTitle}</Table.Td><Table.Td>{d.day}</Table.Td><Table.Td className="register-money">{money(d.amount, d.currency)}</Table.Td>
          </Table.Tr>)}
        </Grid> : <Text>Проведених прибуткових накладних за цими умовами на сторінці немає.</Text>}
      {query.data && query.data.total > 50 && <Group justify="space-between"><Button variant="default" disabled={page <= 1} onClick={() => setPage(page - 1)}>Назад</Button>
        <Text>{page} / {Math.ceil(query.data.total / 50)}</Text>
        <Button variant="default" disabled={page * 50 >= query.data.total} onClick={() => setPage(page + 1)}>Далі</Button></Group>}
    </Stack>
  </Modal>
}

export function SupplierReturnEditor({ receiptId, draft, onClose, onSaved }: {
  receiptId: string; draft?: SupplierReturn; onClose: () => void; onSaved: () => void
}) {
  const query = useRegister<SupplierReceipt>('documents/' + receiptId + '/supplier-returns')
  const navigate = useNavigate(), location = useLocation()
  const [id] = useState(() => draft?.id ?? crypto.randomUUID())
  const [revision, setRevision] = useState(draft?.revision)
  const [day, setDay] = useState(draft?.day ?? today)
  const [reason, setReason] = useState(draft?.reason ?? '')
  const [quantities, setQuantities] = useState<Record<number, string>>(() => valuesFrom(draft))
  const [error, setError] = useState(''), [conflict, setConflict] = useState(false), [busy, setBusy] = useState(false)
  const sending = useRef(false)
  const source = query.data
  const selection = supplierSelection(source?.lines ?? [], quantities)
  async function reloadDraft() {
    if (!draft) return
    setBusy(true)
    try {
      const { data } = await read<SupplierReturn>('supplier-returns/' + id)
      if (!data || data.status !== 'draft') { setError('Чернетка більше недоступна. Відкрийте картку документа.'); return }
      setRevision(data.revision); setDay(data.day); setReason(data.reason); setQuantities(valuesFrom(data)); setError(''); setConflict(false); query.reload()
    } catch { setError('Не вдалося завантажити актуальну чернетку.') } finally { setBusy(false) }
  }
  async function submit(e: FormEvent) {
    e.preventDefault()
    if (!source || sending.current || !reason.trim() || !selection.selected.length || selection.invalid || day < source.day || conflict) return
    sending.current = true
    setBusy(true); setError('')
    const body = { id, receiptId, day, reason: reason.trim(), lines: selection.selected }
    try {
      const result = draft
        ? await save<string>('supplier-returns/' + id, { revision, draft: body }, 'PUT')
        : await save<string>('supplier-returns', body)
      if (!result.response.ok) {
        setError(problemMessage(result.error, 'Не вдалося зберегти повернення.'))
        if (result.response.status === 409) { query.reload(); setConflict(Boolean(draft)) }
        return
      }
      notifySuccess('Чернетку повернення збережено.')
      window.dispatchEvent(new Event(ACCOUNTING_DOCUMENT_CHANGED))
      onSaved()
      if (!draft) {
        const withinCard = location.pathname.startsWith('/finance/documents/')
        navigate('/finance/documents/' + id, { replace: withinCard, state: { documentBackground: withinCard ? location.state?.documentBackground : location } })
      }
    } catch { setError('Немає зв’язку із сервером. Повторіть збереження, коли з’єднання відновиться.') }
    finally { sending.current = false; setBusy(false) }
  }
  return <Modal opened onClose={() => { if (!busy) onClose() }} title={draft ? 'Редагування повернення постачальнику' : 'Нове повернення постачальнику'} size="xl">
    {!source ? <PageState kind={query.status === 'ready' ? 'empty' : query.status} onRetry={query.reload} /> :
      <form onSubmit={submit}><Stack gap="sm">
        <Text fw={600}>Прибуткова накладна № {source.number} · {source.partner}</Text>
        <Text size="sm">{source.organization} · {source.store}</Text>
        <AppDateInput required clearable={false} label="Дата повернення" value={day} min={source.day} onChange={setDay} />
        <Textarea required label="Причина повернення" value={reason} maxLength={500} onChange={e => setReason(e.currentTarget.value)} />
        <Grid columns={['Позиція поставки', 'Ціна', 'Прийнято', 'Повернуто', 'Можна повернути', 'Вільно на складі', 'Кількість', 'Сума']}>
          {source.lines.map(l => {
            const qty = selection.selected.find(s => s.position === l.position)?.quantity ?? 0
            return <Table.Tr key={l.position}>
              <Table.Td>№ {l.position} · {l.title}<ProductCode id={l.productId} /><small>{l.sku}{l.archived && ' · Архівний товар'}</small></Table.Td>
              <Table.Td>{currency(l.price)}</Table.Td><Table.Td>{quantity(l.quantity)}</Table.Td><Table.Td>{quantity(l.returnedQuantity)}</Table.Td>
              <Table.Td>{quantity(l.remainingQuantity)}</Table.Td><Table.Td>{quantity(Math.round((l.warehouseQuantity - l.reservedQuantity) * 1000) / 1000)}</Table.Td>
              <Table.Td><TextInput aria-label={`Кількість до повернення, позиція ${l.position}`} type="number" min="0" max={l.remainingQuantity} step="0.001" placeholder="0"
                disabled={busy || (l.remainingQuantity <= 0 && !quantities[l.position])} value={quantities[l.position] ?? ''}
                onChange={e => setQuantities({ ...quantities, [l.position]: e.currentTarget.value })} /></Table.Td>
              <Table.Td>{formatKopecks(qty ? supplierReturnAmount(l, qty) : 0n)}</Table.Td>
            </Table.Tr>
          })}
        </Grid>
        {source.status !== 'posted' && <Alert color="orange">Первинну поставку скасовано. Нове повернення за нею недоступне.</Alert>}
        {source.lines.every(line => line.remainingQuantity <= 0) && <Text size="sm">Усі товари з цієї поставки вже повернуто.</Text>}
        <Text fw={600}>Сума повернення · {formatKopecks(selection.invalid ? null : selection.total)}</Text>
        <SupplierReturnHistory receipt={source} />
        {selection.invalid && <Alert color="orange">Перевірте кількість у рядках. Дозволено до трьох десяткових знаків у межах залишку поставки.</Alert>}
        {selection.shortage && <Alert color="orange">Для передачі товару «{selection.shortage.title}» бракує вільного залишку на складі.</Alert>}
        {error && <Alert color="red" role="alert">{error}</Alert>}
        {conflict && <Button type="button" variant="default" onClick={reloadDraft} disabled={busy}>Завантажити актуальну чернетку</Button>}
        <Group justify="end"><Button type="button" variant="default" onClick={onClose} disabled={busy}>Скасувати</Button>
          <Button type="submit" loading={busy} disabled={source.status !== 'posted' || !selection.selected.length || selection.invalid || !reason.trim() || !day || conflict}>Зберегти чернетку</Button></Group>
      </Stack></form>}
  </Modal>
}
