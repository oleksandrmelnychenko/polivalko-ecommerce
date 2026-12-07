import { Alert, Button, Group, Modal, SegmentedControl, Select, Stack, Table, Text, TextInput } from '@mantine/core'
import { IconBuilding } from '@tabler/icons-react'
import { useState, type FormEvent } from 'react'
import { useNavigate, useSearchParams } from 'react-router-dom'
import type { components } from '@polivalko/shared/api/schema'
import { usePermissions } from '@/features/auth'
import { problemMessage } from '@/shared/api/problem'
import { PermissionKeys } from '@/shared/auth/permissionKeys'
import { smartOptionsFilter } from '@/shared/lib/smartSelect'
import { PageHeader } from '@/shared/ui/PageHeader'
import { PageState } from '@/shared/ui/PageState'
import { notifySuccess } from '@/shared/ui/notify'
import { Grid } from './RegisterTable'
import { ReferencesModal } from './ReferencesModal'
import { TaxIncomeRegister } from './TaxIncomeRegister'
import { money, save, txKindLabels, useRegister, type Ref } from './api'

type Profile = components['schemas']['OrganizationTaxProfile']
const vatOptions = [
  { value: 'registered', label: 'Платник ПДВ' },
  { value: 'unregistered', label: 'Не зареєстрований платником ПДВ' },
  { value: 'unknown', label: 'Статус не підтверджено' },
]

function currentKyivMonth() {
  return new Intl.DateTimeFormat('sv-SE', { timeZone: 'Europe/Kyiv' }).format(new Date()).slice(0, 7)
}

export function TaxProfilesPage({ income = false }: { income?: boolean }) {
  const { can } = usePermissions()
  const navigate = useNavigate()
  const refs = useRegister<{ organizations: Ref[] }>('references')
  const [params, setParams] = useSearchParams()
  const [refsOpen, setRefsOpen] = useState(false)
  const organizations = refs.data?.organizations ?? []
  const organization =
    organizations.find((r) => r.id === params.get('org')) ??
    organizations[0]
  const effectiveMonth = params.get('month') || currentKyivMonth()
  const modeSwitch = (
    <SegmentedControl
      className="page-mode-switch"
      aria-label="Розділ ФОПів і податків"
      value={income ? 'income' : 'profiles'}
      data={[
        { value: 'profiles', label: 'Податкові профілі' },
        { value: 'income', label: 'Податкові доходи' },
      ]}
      onChange={(value) => {
        const next = new URLSearchParams(params)
        if (organization && !next.get('org')) next.set('org', organization.id)
        if (value === 'income' && !next.get('month')) next.set('month', effectiveMonth)
        const qs = next.toString()
        navigate((value === 'income' ? '/finance/tax-income' : '/finance/tax-profiles') + (qs ? '?' + qs : ''))
      }}
    />
  )
  return (
    <Stack className="ledger-workspace" gap="md">
      <PageHeader
        title="ФОПи й податки"
        actions={
          <Group gap="xs" wrap="wrap">
            {modeSwitch}
            {can(PermissionKeys.Accounting.Edit) && (
              <Button radius="xl" variant="default" leftSection={<IconBuilding size={16} />} onClick={() => setRefsOpen(true)}>
                Організації (ФОП)
              </Button>
            )}
          </Group>
        }
      />
      {refs.status !== 'ready' ? <PageState kind={refs.status} onRetry={refs.reload} /> :
        <Group align="end" gap="sm" wrap="wrap">
          <Select
            label="Організація (ФОП)"
            searchable
            filter={smartOptionsFilter}
            placeholder="Оберіть організацію"
            allowDeselect={false}
            style={{ minWidth: 280 }}
            data={organizations.map((r) => ({ value: r.id, label: r.title }))}
            value={organization?.id ?? null}
            onChange={(id) => {
              const next = new URLSearchParams(params)
              if (id) next.set('org', id); else next.delete('org')
              setParams(next, { replace: true })
            }}
          />
          {income && (
            <TextInput
              type="month"
              label="Звітний місяць"
              value={effectiveMonth}
              onChange={(e) => {
                const next = new URLSearchParams(params)
                if (e.currentTarget.value) next.set('month', e.currentTarget.value)
                else next.delete('month')
                setParams(next, { replace: true })
              }}
            />
          )}
        </Group>}
      {organization && (income
        ? effectiveMonth && <TaxIncomeRegister key={organization.id + effectiveMonth} orgId={organization.id} orgName={organization.title} month={effectiveMonth} />
        : <ProfileHistory key={organization.id} organization={organization} />)}
      {refsOpen && <ReferencesModal close={() => setRefsOpen(false)} onChanged={refs.reload} />}
    </Stack>
  )
}

function ProfileHistory({ organization }: { organization: Ref }) {
  const { can } = usePermissions()
  const editable = can(PermissionKeys.Accounting.Edit)
  const [asOf, setAsOf] = useState('')
  const [month, setMonth] = useState('')
  const [editing, setEditing] = useState<Profile | 'new' | null>(null)
  const url = 'organizations/' + organization.id + '/tax-profiles'
  const query = useRegister<Profile[]>(url + (asOf ? '?asOf=' + encodeURIComponent(asOf) : ''))
  return (
    <Stack gap="sm">
      <Group align="end">
        <TextInput label="Станом на дату" type="date" value={asOf} onChange={(e) => setAsOf(e.currentTarget.value)} />
        {asOf && <Button variant="subtle" onClick={() => setAsOf('')}>Уся історія</Button>}
        {editable && <Button onClick={() => setEditing('new')}>Додати профіль</Button>}
      </Group>
      {query.status !== 'ready' ? <PageState kind={query.status} onRetry={query.reload} /> :
        query.data?.length ? <Grid columns={['Діє з', 'Країна', 'Організаційна форма', 'Система оподаткування', 'ПДВ', ...(editable ? ['Дії'] : [])]}>
          {query.data.map((r) => <Table.Tr key={r.id}>
            <Table.Td>{r.effectiveFrom}</Table.Td><Table.Td>{r.country}</Table.Td>
            <Table.Td>{r.legalForm}</Table.Td><Table.Td>{r.taxRegime}</Table.Td>
            <Table.Td>{vatOptions.find((o) => o.value === r.vatStatus)?.label ?? r.vatStatus}</Table.Td>
            {editable && <Table.Td><Button size="compact-xs" variant="default" onClick={() => setEditing(r)}>Виправити</Button></Table.Td>}
          </Table.Tr>)}
        </Grid> : <Text>{asOf ? 'На цю дату профіль не задано.' : 'Податковий профіль організації ще не задано.'}</Text>}
      <TextInput type="month" label="Місяць звірки руху коштів" value={month} onChange={(e) => setMonth(e.currentTarget.value)} />
      {month && <CashReview url={url + '/cash-review?month=' + encodeURIComponent(month + '-01')} />}
      {editing && <ProfileEditor initial={editing === 'new' ? undefined : editing} url={url} organization={organization.title}
        close={() => setEditing(null)} refresh={query.reload} saved={() => { setEditing(null); setAsOf(''); query.reload() }} />}
    </Stack>
  )
}

function CashReview({ url }: { url: string }) {
  const query = useRegister<components['schemas']['MonthlyCashReviewRow'][]>(url)
  if (query.status !== 'ready') return <PageState kind={query.status} onRetry={query.reload} />
  if (!query.data?.length) return <Text>До кінця цього місяця для організації не заведено жодної каси чи рахунку.</Text>
  return <Stack gap="xs">
    <Text size="sm">Суми за журналом кас і рахунків. Для визначення податкового доходу звірте призначення платежів і первинні документи.</Text>
    <Grid columns={['Вид руху', 'Валюта', 'Кількість операцій', 'Надходження', 'Видаток']}>
      {query.data.map((r) => <Table.Tr key={r.currency + '/' + r.kind}>
        <Table.Td>{r.kind ? txKindLabels[r.kind] ?? r.kind : 'Рухів за місяць немає'}</Table.Td>
        <Table.Td>{r.currency}</Table.Td><Table.Td>{r.operations}</Table.Td>
        <Table.Td>{money(r.incoming)}</Table.Td><Table.Td>{money(r.outgoing)}</Table.Td>
      </Table.Tr>)}
    </Grid>
  </Stack>
}

function ProfileEditor({ initial, organization, url, close, saved, refresh }: {
  initial?: Profile; organization: string; url: string; close: () => void; saved: () => void; refresh: () => void
}) {
  const [id] = useState(() => initial?.id ?? crypto.randomUUID())
  const [date, setDate] = useState(initial?.effectiveFrom ?? '')
  const [country, setCountry] = useState(initial?.country ?? '')
  const [form, setForm] = useState(initial?.legalForm ?? '')
  const [regime, setRegime] = useState(initial?.taxRegime ?? '')
  const [vat, setVat] = useState<string | null>(initial?.vatStatus ?? null)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  async function submit(e: FormEvent) {
    e.preventDefault()
    if (busy || !vat) return
    setBusy(true)
    setError('')
    try {
      const result = await save<Profile>(url + '/' + id, { effectiveFrom: date, country, legalForm: form, taxRegime: regime,
        vatStatus: vat, expectedRevision: initial?.revision ?? null }, 'PUT')
      if (!result.response.ok) {
        setError(problemMessage(result.error, 'Не вдалося зберегти профіль.'))
        if (result.response.status === 409) refresh()
        return
      }
      notifySuccess('Податковий профіль збережено.')
      saved()
    } catch {
      setError('Немає зв’язку із сервером. Повторіть спробу.')
    } finally {
      setBusy(false)
    }
  }
  return (
    <Modal opened onClose={() => { if (!busy) close() }} title={(initial ? 'Виправлення профілю · ' : 'Новий профіль · ') + organization}>
      <form onSubmit={submit}>
        <Stack>
          <Group grow>
            <TextInput type="date" label="Діє з" required value={date} onChange={(e) => setDate(e.currentTarget.value)} />
            <TextInput label="Код країни" placeholder="UA" maxLength={2} pattern="[A-Za-z]{2}" required value={country}
              onChange={(e) => setCountry(e.currentTarget.value.toUpperCase())} />
          </Group>
          <TextInput label="Організаційна форма" required maxLength={120} value={form} onChange={(e) => setForm(e.currentTarget.value)} />
          <TextInput label="Система оподаткування" description="Для єдиного податку вкажіть також групу." required maxLength={160}
            value={regime} onChange={(e) => setRegime(e.currentTarget.value)} />
          <Select label="Статус ПДВ" required data={vatOptions} value={vat} onChange={setVat} />
          {error && <Alert color="red" role="alert">{error}</Alert>}
          <Group justify="end"><Button variant="default" disabled={busy} onClick={close}>Скасувати</Button>
            <Button type="submit" loading={busy}>Зберегти</Button></Group>
        </Stack>
      </form>
    </Modal>
  )
}
