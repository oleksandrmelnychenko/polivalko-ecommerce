import { Alert, Button, PasswordInput, Select, Stack, Text } from '@mantine/core'
import { useDebouncedValue } from '@mantine/hooks'
import { useState } from 'react'
import type { components } from '@polivalko/shared/api/schema'
import { api } from '@/shared/api/client'
import { withCsrf } from '@/shared/api/csrf'
import { problemMessage } from '@/shared/api/problem'
import { useApiQuery } from '@/shared/api/useApiQuery'

const path = '/api/v1/console/settings/shop/nova'
type Choice = components['schemas']['NovaSenderOption']

type Report = components['schemas']['NovaSenderReport']

function SenderReport({ profile }: { profile: Report }) {
  const { name, business, contacts, contactIssue, paymentControl, controlIssue } = profile
  return (
    <Stack gap={4}>
      <Text fw={600}>{name || 'Відправник без назви'}</Text>
      {business ? (
        <Text size="sm" c={paymentControl === true ? 'green' : 'orange'}>
          {paymentControl === true ? '«Контроль оплати» NovaPay доступний.'
            : paymentControl === false ? '«Контроль оплати» NovaPay вимкнено.'
              : 'Статус «Контролю оплати» NovaPay невідомий.'}
          {controlIssue && ' ' + controlIssue}
        </Text>
      ) : <Text size="sm">Бізнес-профіль не підтверджено.</Text>}
      {contactIssue && <Text size="sm" c="orange">{contactIssue}</Text>}
      {contacts.map(contact => <Text size="sm" key={contact.id}>{contact.label}</Text>)}
    </Stack>
  )
}

export function NovaSenderPanel() {
  const status = useApiQuery('nova-sender', signal => api.GET(path, { signal, cache: 'no-store' }))
  const [key, setKey] = useState('')
  const [reports, setReports] = useState<Report[] | null>(null)
  const choices = reports?.flatMap(profile => profile.contacts) ?? []
  const [sender, setSender] = useState<string | null>(null)
  const [busy, setBusy] = useState<'check' | 'save' | null>(null)
  const [error, setError] = useState('')
  const [saved, setSaved] = useState(false)
  const [search, setSearch] = useState('Буча')
  const [query] = useDebouncedValue(search.trim(), 300)
  const [city, setCity] = useState<Choice | null>(null)
  const [branch, setBranch] = useState<Choice | null>(null)
  const [filter, setFilter] = useState('')
  const [q] = useDebouncedValue(filter.trim(), 300)
  const selected = reports?.find(profile => profile.contacts.some(c => c.id === sender))
  const checked = choices.length > 0
  const cities = useApiQuery('nova-cities:' + query, signal =>
    api.GET('/api/v1/delivery/np/settlements', { params: { query: { q: query } }, signal }),
  { enabled: checked && !city && query.length >= 2 })
  const branches = useApiQuery('nova-branches:' + city?.id + ':' + q, signal =>
    api.GET('/api/v1/delivery/np/warehouses', { params: { query: { settlementRef: city?.id ?? '', type: 'branch', q, limit: 100 } }, signal }),
  { enabled: checked && !!city && !branch })

  async function run(action: 'check' | 'save') {
    if (busy) return
    setBusy(action)
    setError('')
    setSaved(false)
    try {
      const apiKey = key.trim() || null
      if (action === 'check') {
        setReports(null)
        setSender(null)
        const result = await withCsrf(headers => api.POST('/api/v1/console/settings/shop/nova/check', { headers, body: { apiKey } }))
        if (!result.data) return setError(problemMessage(result.error, 'Перевірити API-ключ не вдалося.'))
        setReports(result.data)
        const available = result.data.flatMap(profile => profile.contacts)
        if (available.length === 1) setSender(available[0].id)
      } else {
        const result = await withCsrf(headers => api.PUT(path, { headers, body: {
          apiKey, senderId: sender, warehouseRef: branch?.id ?? null,
        } }))
        if (!result.data) return setError(problemMessage(result.error, 'Зміни не збережено.'))
        setKey('')
        setReports(null)
        setSaved(true)
        status.setData(result.data)
        setCity(null)
        setBranch(null)
        setFilter('')
        setSearch('Буча')
      }
    } catch {
      setError('Не вдалося отримати відповідь. Оновіть налаштування і перевірте стан підключення.')
    } finally {
      setBusy(null)
    }
  }

  return (
    <Stack gap="md" style={{ minWidth: 0, overflowWrap: 'anywhere' }}>
      {status.data?.sender ? <Alert color="blue" title="Відправник для ТТН">
        {status.data.sender}<br />{status.data.branch}
      </Alert> : status.problem ? <Alert color="red">Не вдалося прочитати налаштування. <Button type="button" variant="subtle" onClick={status.reload}>Повторити</Button></Alert>
        : <Text size="sm">{status.isFetching ? 'Завантаження…' : status.data?.hasKey ? 'Використовується серверний ключ. Перевірте доступ до ФОП.' : 'Відправника ще не налаштовано.'}</Text>}
      <PasswordInput label="API-ключ бізнес-кабінету Нової пошти" autoComplete="new-password" maxLength={256}
        description={status.data?.hasKey ? 'Залиште порожнім для поточного ключа. Новий замінить його лише після збереження.' : 'Введіть API-ключ бізнес-кабінету ФОП.'}
        value={key} disabled={!!busy} onChange={event => {
          setKey(event.currentTarget.value)
          setReports(null)
          setSender(null)
          setCity(null)
          setBranch(null)
          setFilter('')
          setSearch('Буча')
          setSaved(false)
          setError('')
        }} onKeyDown={event => { if (event.key === 'Enter') event.preventDefault() }} />
      <Button type="button" variant="light" loading={busy === 'check'} disabled={!!busy || (!key.trim() && !status.data?.hasKey)}
        onClick={() => void run('check')}>Перевірити підключення</Button>
      {reports && <>
        <Text size="sm" c="green" role="status">Нова пошта прийняла API-ключ.</Text>
        {reports.length === 0 && <Text size="sm">У кабінеті немає відправників.</Text>}
        {reports.map((profile, index) => <SenderReport key={index} profile={profile} />)}
      </>}
      {checked && <>
        <Select label="Відправник і контактна особа" data={choices.map(c => ({ value: c.id, label: c.label }))}
          value={sender} onChange={setSender} disabled={!!busy} allowDeselect={false} />
        {selected && selected.paymentControl !== true && (
          <Alert color="yellow">Можна зберегти відправника й створювати ТТН без післяплати. Для післяплати потрібне підтвердження NovaPay.</Alert>
        )}
        {city ? <div>
          <Text size="sm" fw={500}>Місто відправлення</Text>
          <Text size="sm">{city.label}</Text>
          <Button type="button" size="compact-sm" variant="subtle" disabled={!!busy} onClick={() => {
            setCity(null)
            setBranch(null)
            setSearch('')
            setFilter('')
            setError('')
          }}>Змінити місто</Button>
        </div> : <Select label="Місто відправлення" placeholder="Введіть від двох літер" searchable
          searchValue={search} onSearchChange={setSearch} value={null} disabled={!!busy}
          filter={({ options }) => options}
          data={search.trim() === query && query.length >= 2 ? (cities.data ?? []).map(c => ({ value: c.ref, label: c.name + ', ' + c.area })) : []}
          onChange={(id, option) => { if (id && option) setCity({ id, label: option.label }) }}
          nothingFoundMessage={cities.isFetching ? 'Шукаємо…' : cities.problem ? 'Довідник недоступний' : 'Введіть назву міста'} />}
        {city && (branch ? <div>
          <Text size="sm" fw={500}>Відділення відправлення</Text>
          <Text size="sm">{branch.label}</Text>
          <Button type="button" size="compact-sm" variant="subtle" disabled={!!busy} onClick={() => {
            setBranch(null)
            setFilter('')
            setError('')
          }}>Змінити відділення</Button>
        </div> : <Select label="Відділення відправлення" placeholder="Номер або адреса" searchable
          value={null} onChange={(id, option) => { if (id && option) setBranch({ id, label: option.label }) }} disabled={!!busy}
          onSearchChange={setFilter} filter={({ options }) => options}
          data={q === filter.trim() ? (branches.data ?? []).filter(w => w.type === 'branch').map(w => ({ value: w.ref, label: w.name + ' · ' + w.address })) : []}
          nothingFoundMessage={branches.isFetching ? 'Шукаємо…' : branches.problem ? 'Довідник недоступний' : 'Відділень не знайдено'} />)}
        <Button type="button" loading={busy === 'save'} disabled={!sender || !city || !branch || !!busy}
          onClick={() => void run('save')}>Зберегти відправника</Button>
      </>}
      {error && <Alert color="red" role="alert">{error}</Alert>}
      {saved && <Alert color="green">Відправника збережено. Перед створенням ТТН із післяплатою доступ до NovaPay буде перевірено повторно.</Alert>}
    </Stack>
  )
}
