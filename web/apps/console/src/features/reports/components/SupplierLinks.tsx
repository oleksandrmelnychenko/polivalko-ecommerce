import { Alert, Button, Checkbox, Loader, Modal, SegmentedControl, Select, TextInput } from '@mantine/core'
import { IconLink, IconSearch } from '@tabler/icons-react'
import { useMemo, useState } from 'react'
import type { components } from '@polivalko/shared/api/schema'
import { useRegister, save, remove } from '@/shared/api/accounting'
import { problemMessage } from '@/shared/api/problem'
import { invalidateApiCache } from '@/shared/api/useApiQuery'
import { kyivDay } from '@/shared/lib/kyivTime'
import { AppDateInput } from '@/shared/ui/AppDateInput'
import './supplier-links.css'

type Data = components['schemas']['SupplierLinkList']
type Input = components['schemas']['SupplierLinkInput']
type Props = { from: string; to: string; disabled: boolean; onChanged: () => void }
const price = new Intl.NumberFormat('uk-UA', { style: 'currency', currency: 'UAH' })
const dayLabel = (value: string) => value.split('-').reverse().join('.')

export function SupplierLinks(props: Props) {
  const [opened, setOpened] = useState(false)
  const [busy, setBusy] = useState(false)
  return (
    <>
      <Button size="xs" radius="sm" variant="default" leftSection={<IconLink size={14} />}
        disabled={props.disabled} onClick={() => setOpened(true)}>Прив’язки</Button>
      <Modal opened={opened} onClose={() => { if (!busy) setOpened(false) }} size={800}
        title="Прив’язки постачальників" centered radius="md" closeButtonProps={{ 'aria-label': 'Закрити' }}>
        {opened && <Editor key={props.from + props.to} {...props} busy={busy} setBusy={setBusy} />}
      </Modal>
    </>
  )
}

function Editor({ from, to, onChanged, busy, setBusy }: Props & { busy: boolean; setBusy: (v: boolean) => void }) {
  const path = 'supplier-links?' + new URLSearchParams({ from, to })
  const query = useRegister<Data>(path, true, { keepPrevious: false, reloadOnDocumentChange: false })
  const [tab, setTab] = useState('add')
  const [search, setSearch] = useState('')
  const [keys, setKeys] = useState<string[]>([])
  const [partnerId, choose] = useState<string | null>(null)
  const [day, setDay] = useState('')
  const [document, setDocument] = useState('')
  const [confirm, setConfirm] = useState('')
  const [error, setError] = useState('')
  const [notice, setNotice] = useState('')
  const today = kyivDay(new Date())
  const maxDay = to < today ? to : today
  const data = query.data
  const options = useMemo(() => {
    const counts = new Map<string, number>()
    for (const p of data?.partners ?? []) counts.set(p.title, (counts.get(p.title) ?? 0) + 1)
    return data?.partners.map(p => ({
      value: p.id, label: counts.get(p.title) === 1 ? p.title : p.title + ' · ' + p.id.slice(-8),
    })) ?? []
  }, [data])
  const matches = (text: string) => text.toLocaleLowerCase('uk').includes(search.trim().toLocaleLowerCase('uk'))
  const selected = new Set(keys)
  const shown = data?.products.filter(p => matches(p.code + ' ' + p.name)) ?? []
  const history = data?.history.filter(r => matches([r.name, r.code, r.partner, r.document].join(' '))) ?? []
  const ready = !!partnerId && !!day && day <= maxDay && day >= '1900-01-01' && !!document.trim()
    && keys.length > 0 && keys.length <= 100 && !query.isFetching && !busy

  async function submit(revoke?: string) {
    if (busy || (!revoke && !ready)) return
    setBusy(true)
    setError('')
    setNotice('')
    try {
      const body: Input = { from, to, partnerId: partnerId ?? '', keys, day, document: document.trim() }
      const result = revoke ? await remove('supplier-links/' + revoke) : await save<number>('supplier-links', body)
      if (!result.response.ok) {
        setError(problemMessage(result.error, 'Не вдалося змінити прив’язки.'))
        if (result.response.status === 409) { setKeys([]); query.reload() }
        return
      }
      setNotice(revoke ? 'Прив’язку скасовано. Звіти оновлено.' : 'Прив’язку збережено. Кількість товарів — ' + keys.length + '.')
      setKeys([])
      setConfirm('')
      setSearch('')
      if (!revoke) { choose(null); setDay(''); setDocument('') }
      invalidateApiCache()
      query.reload()
      onChanged()
    } catch {
      setError('Не отримали відповіді. Перевірте історію перед повторним збереженням.')
    } finally {
      setBusy(false)
    }
  }

  return <div className="rep-links">
    <SegmentedControl fullWidth size="sm" value={tab} disabled={busy} onChange={v => {
      setTab(v); setConfirm(''); setSearch(''); setError(''); setNotice('')
    }} data={[{ label: 'Без постачальника', value: 'add' }, { label: 'Історія', value: 'history' }]} />
    {error && <Alert color="red" role="alert">{error}</Alert>}
    {notice && <div role="status" className="rep-links-notice">{notice}</div>}
    {query.isLoading && <Loader size="sm" />}
    {(query.status === 'error' || query.status === 'forbidden') ?
      <Alert color="red">{problemMessage(query.problem, 'Не вдалося завантажити прив’язки.')}
        <Button size="xs" variant="subtle" onClick={query.reload}>Повторити</Button>
      </Alert> : data && <>
      <div className="rep-links-note">{tab === 'add'
        ? 'Облікові продажі за всіма каналами з ' + dayLabel(from) + ' до ' + dayLabel(to) + '. Виберіть товари з одного документа.'
        : 'Усі ручні записи за датою створення. Скасування змінить розрахунок у звітах за відповідні періоди.'}</div>
      <TextInput size="sm" value={search} disabled={busy} leftSection={<IconSearch size={15} />}
        placeholder={tab === 'add' ? 'Код або назва товару' : 'Код, товар, постачальник або документ'}
        aria-label="Пошук у прив’язках" onChange={e => setSearch(e.currentTarget.value)} />
      {tab === 'add' ? <>
        <div className="rep-links-stats">
          <span>Знайдено {shown.length} · Вибрано {keys.length} із 100</span>
          {keys.length > 0 && <button type="button" disabled={busy} onClick={() => setKeys([])}>Скинути вибір</button>}
        </div>
        <div className="rep-links-items" key={search}>
          {shown.map(p => <label className="rep-links-row" key={p.key}>
            <Checkbox size="xs" checked={selected.has(p.key)} disabled={busy || (!selected.has(p.key) && keys.length >= 100)}
              onChange={() => setKeys(selected.has(p.key) ? keys.filter(k => k !== p.key) : [...keys, p.key])}
              aria-label={p.code + ' ' + p.name} />
            <span>{p.name}<small>Код {p.code}{p.key.startsWith('dntrade:') ? ' · Архів' : ''}</small></span>
            <strong>{price.format(p.net)}</strong>
          </label>)}
          {!shown.length && <p>{data.products.length ? 'За запитом товарів не знайдено.' : 'За цей період немає товарів для прив’язки.'}</p>}
        </div>
        <div className="rep-links-inputs">
          <Select searchable clearable required label="Постачальник" data={options} value={partnerId} onChange={choose}
            disabled={busy} placeholder="Знайти постачальника" nothingFoundMessage="Постачальників не знайдено" />
          <AppDateInput required label="Дата документа" min="1900-01-01" max={maxDay} value={day} onChange={setDay} disabled={busy} />
        </div>
        <TextInput required label="Документ-підстава" placeholder="Наприклад, прибуткова накладна №1593"
          value={document} maxLength={200} disabled={busy} onChange={e => setDocument(e.currentTarget.value)} />
        <div className="rep-links-note">Діє з дати документа. Прибуткова накладна тієї самої або пізнішої дати має пріоритет. Залишки, собівартість і розрахунки з постачальником не змінюються.</div>
        <Button color="dark" radius="sm" disabled={!ready} loading={busy} onClick={() => void submit()}>
          {keys.length ? 'Прив’язати · ' + keys.length : 'Прив’язати'}
        </Button>
      </> : <div className="rep-links-items rep-links-history">
        {history.map(r => <div className="rep-links-row" key={r.id}>
          <span><b>{r.code} · {r.name}</b><small>{r.partner} · {dayLabel(r.day)} · {r.document}</small></span>
          {r.revokedAt ? <small>Скасовано</small> : confirm === r.id ?
            <div className="rep-links-confirm">
              <Button color="red" size="xs" loading={busy} onClick={() => void submit(r.id)}>Так, скасувати</Button>
              <Button variant="default" size="xs" disabled={busy} onClick={() => setConfirm('')}>Назад</Button>
            </div> :
            <Button variant="default" size="xs" disabled={busy} onClick={() => setConfirm(r.id)}>Скасувати</Button>}
        </div>)}
        {!history.length && <p>Записів не знайдено.</p>}
      </div>}
    </>}
  </div>
}
