import { Alert, Button, Group, Modal, Select, Stack, Table, Text, TextInput, Title } from '@mantine/core'
import { IconArrowsExchange, IconRotateClockwise } from '@tabler/icons-react'
import { useEffect, useMemo, useState, type FormEvent } from 'react'
import { useSearchParams } from 'react-router-dom'
import { usePermissions } from '@/features/auth'
import { PermissionKeys } from '@/shared/auth/permissionKeys'
import { problemMessage } from '@/shared/api/problem'
import { AppDateInput } from '@/shared/ui/AppDateInput'
import { MetricLabel } from '@/shared/ui/MetricCard'
import { notifySuccess } from '@/shared/ui/notify'
import { PageState } from '@/shared/ui/PageState'
import { Grid } from './RegisterTable'
import { ACCOUNTING_DOCUMENT_CHANGED, money, remove, save, useRegister } from './api'

type OffsetTargetItem = {
  id: string
  targetType: string
  orgId: string
  organization: string
  day: string
  label: string
  total: string
  due: string
}

type SettlementOffsetRow = {
  isAutomatic?: boolean
  id: string
  orgId: string
  organization: string
  day: string
  amount: string
  receivableLabel: string
  payableLabel: string
  note: string | null
  createdBy: string
  createdAt: string
}

type PartnerOffsetsState = {
  receivables: OffsetTargetItem[]
  payables: OffsetTargetItem[]
  offsets: SettlementOffsetRow[]
}

function todayKyiv() {
  return new Intl.DateTimeFormat('sv-SE', { timeZone: 'Europe/Kyiv' }).format(new Date())
}

// The register returns fixed two-decimal amounts, including values above Number's safe cent range.
function maximumOffset(receivable: OffsetTargetItem | undefined, payable: OffsetTargetItem | undefined) {
  if (!receivable || !payable) return ''
  return BigInt(receivable.due.replace('.', '')) <= BigInt(payable.due.replace('.', '')) ? receivable.due : payable.due
}

export function PartnerOffsets({
  partnerId,
  refresh,
  onDialogChange,
}: {
  partnerId: string
  refresh: () => void
  onDialogChange: (open: boolean) => void
}) {
  const { can } = usePermissions()
  const [params] = useSearchParams()
  const query = useRegister<PartnerOffsetsState>('partners/' + partnerId + '/offsets')
  const [creating, setCreating] = useState(false)
  const [reversing, setReversing] = useState<SettlementOffsetRow | null>(null)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')

  const dialogOpen = creating || reversing !== null
  useEffect(() => {
    onDialogChange(dialogOpen)
    return () => onDialogChange(false)
  }, [dialogOpen, onDialogChange])

  const eligibleOrgs = useMemo(() => {
    if (!query.data) return []
    const recOrgs = new Map(query.data.receivables.map((r) => [r.orgId, r.organization]))
    const result: { id: string; title: string }[] = []
    const seen = new Set<string>()
    for (const p of query.data.payables) {
      if (recOrgs.has(p.orgId) && !seen.has(p.orgId)) {
        seen.add(p.orgId)
        result.push({ id: p.orgId, title: p.organization })
      }
    }
    return result
  }, [query.data])

  const canPay = can(PermissionKeys.Accounting.Pay)
  const canPost = can(PermissionKeys.Accounting.Post)
  const requestedId = params.get('receivable')
  const requested = query.data?.receivables.find(r => r.id === requestedId)
  const canOffset = requestedId ? eligibleOrgs.some(org => org.id === requested?.orgId) : eligibleOrgs.length > 0
  function reloadBalances() {
    window.dispatchEvent(new Event(ACCOUNTING_DOCUMENT_CHANGED))
  }

  async function confirmReverse() {
    if (!reversing || busy) return
    setBusy(true)
    setError('')
    try {
      const result = await remove('offsets/' + reversing.id)
      if (!result.response.ok) {
        if (result.response.status === 404) {
          setReversing(null)
          setError('Цей взаємозалік уже скасовано. Перевірте залишки за обома документами.')
          reloadBalances()
        } else {
          setError(problemMessage(result.error, 'Не вдалося скасувати взаємозалік.'))
        }
        return
      }
      notifySuccess('Взаємозалік скасовано.')
      setReversing(null)
      query.reload()
      refresh()
    } catch {
      setError('Немає зв’язку із сервером.')
    } finally {
      setBusy(false)
    }
  }

  return (
    <Stack gap="xs" className="partner-offsets-list">
      <Group justify="space-between" wrap="wrap">
        <Title order={2}>
          <MetricLabel icon={IconArrowsExchange}>Взаємозалік боргів</MetricLabel>
        </Title>
        {canPay && canOffset && (
          <Button size="xs" leftSection={<IconArrowsExchange size={14} />} onClick={() => { setError(''); setCreating(true) }}>
            Провести взаємозалік
          </Button>
        )}
      </Group>
      {error && !reversing && <Alert color="orange">{error}</Alert>}
      {requestedId && query.data && !canOffset && <Text size="sm">Для цього повернення немає відкритих зустрічних боргів у тій самій організації.</Text>}

      {!query.data ? (
        <PageState kind={query.status === 'ready' ? 'empty' : query.status} onRetry={query.reload} />
      ) : query.data.offsets.length === 0 ? (
        <Text size="sm" c="dimmed">
          {eligibleOrgs.length > 0
            ? 'У контрагента є зустрічні борги («До отримання» і «До сплати») в одній організації — їх можна закрити взаємозаліком без руху грошей.'
            : 'Проведених взаємозаліків немає.'}
        </Text>
      ) : (
        <Grid columns={['Дата', 'Сума', 'Організація', 'До отримання', 'До сплати', 'Коментар', ...(canPost ? ['Дії'] : [])]}>
          {query.data.offsets.map((row) => (
            <Table.Tr key={row.id}>
              <Table.Td data-label="Дата" className="ledger-number">{row.day}</Table.Td>
              <Table.Td data-label="Сума" className="register-money">{money(row.amount, 'UAH')}</Table.Td>
              <Table.Td data-label="Організація">{row.organization}</Table.Td>
              <Table.Td data-label="До отримання">{row.receivableLabel}</Table.Td>
              <Table.Td data-label="До сплати">{row.payableLabel}</Table.Td>
              <Table.Td data-label="Коментар">{row.isAutomatic ? 'Автоматично за поверненням до закупівлі' : row.note || '—'}</Table.Td>
              {canPost && (
                <Table.Td data-label="Дії">
                  {!row.isAutomatic && <Button
                    size="compact-xs"
                    variant="subtle"
                    color="red"
                    leftSection={<IconRotateClockwise size={13} />}
                    onClick={() => {
                      setError('')
                      setReversing(row)
                    }}
                  >
                    Скасувати
                  </Button>}
                </Table.Td>
              )}
            </Table.Tr>
          ))}
        </Grid>
      )}

      {creating && query.data && (
        <CreateOffsetModal
          partnerId={partnerId}
          orgs={eligibleOrgs}
          initialReceivable={requested}
          receivables={query.data.receivables}
          payables={query.data.payables}
          refreshTargets={reloadBalances}
          close={() => setCreating(false)}
          saved={() => {
            setCreating(false)
            query.reload()
            refresh()
          }}
        />
      )}

      <Modal
        opened={reversing !== null}
        onClose={() => { if (!busy) setReversing(null) }}
        title="Скасувати взаємозалік?"
        size="sm"
      >
        <Stack>
          {reversing && (
            <Text size="sm">
              Скасувати взаємозалік на суму <b>{money(reversing.amount, 'UAH')}</b> від {reversing.day} ({reversing.receivableLabel} ↔ {reversing.payableLabel})? Залишки боргів за обома документами перерахуються автоматично.
            </Text>
          )}
          {error && <Alert color="red">{error}</Alert>}
          <Group justify="end">
            <Button variant="default" disabled={busy} onClick={() => setReversing(null)}>Назад</Button>
            <Button color="red" loading={busy} onClick={confirmReverse}>Скасувати взаємозалік</Button>
          </Group>
        </Stack>
      </Modal>
    </Stack>
  )
}

function CreateOffsetModal({
  partnerId,
  orgs,
  initialReceivable,
  receivables,
  payables,
  refreshTargets,
  close,
  saved,
}: {
  partnerId: string
  orgs: { id: string; title: string }[]
  initialReceivable?: OffsetTargetItem
  receivables: OffsetTargetItem[]
  payables: OffsetTargetItem[]
  refreshTargets: () => void
  close: () => void
  saved: () => void
}) {
  const [id] = useState(() => crypto.randomUUID())
  const [orgId, setOrgId] = useState<string>(initialReceivable?.orgId ?? orgs[0]?.id ?? '')
  const orgReceivables = useMemo(() => receivables.filter((r) => r.orgId === orgId), [receivables, orgId])
  const orgPayables = useMemo(() => payables.filter((p) => p.orgId === orgId), [payables, orgId])
  const [recKey, setRecKey] = useState<string>(() => {
    const first = initialReceivable ?? orgReceivables[0]
    return first ? `${first.targetType}:${first.id}` : ''
  })
  const [payKey, setPayKey] = useState<string>(() => (orgPayables[0] ? `${orgPayables[0].targetType}:${orgPayables[0].id}` : ''))

  const selectedRec = orgReceivables.find((r) => `${r.targetType}:${r.id}` === recKey)
  const selectedPay = orgPayables.find((p) => `${p.targetType}:${p.id}` === payKey)
  const maxAmount = maximumOffset(selectedRec, selectedPay)
  const minDay = [selectedRec?.day, selectedPay?.day].filter(Boolean).sort().at(-1) ?? todayKyiv()

  const [amount, setAmount] = useState(maxAmount)
  const [day, setDay] = useState(() => [minDay, todayKyiv()].sort()[1])
  const [note, setNote] = useState('')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')

  function handleOrgChange(nextOrg: string | null) {
    if (!nextOrg || nextOrg === orgId) return
    setError('')
    setOrgId(nextOrg)
    const nextRec = receivables.find((r) => r.orgId === nextOrg)
    const nextPay = payables.find((p) => p.orgId === nextOrg)
    setRecKey(nextRec ? `${nextRec.targetType}:${nextRec.id}` : '')
    setPayKey(nextPay ? `${nextPay.targetType}:${nextPay.id}` : '')
    if (nextRec && nextPay) {
      setAmount(maximumOffset(nextRec, nextPay))
      const nextMin = [nextRec.day, nextPay.day].sort()[1]
      setDay([nextMin, todayKyiv()].sort()[1])
    }
  }

  function syncDefaults(nextRec: OffsetTargetItem | undefined, nextPay: OffsetTargetItem | undefined) {
    setError('')
    if (nextRec && nextPay) {
      setAmount(maximumOffset(nextRec, nextPay))
      const nextMin = [nextRec.day, nextPay.day].sort()[1]
      setDay((prev) => (prev < nextMin ? nextMin : prev))
    }
  }

  async function onSubmit(e: FormEvent) {
    e.preventDefault()
    if (busy || !selectedRec || !selectedPay) return
    setBusy(true)
    try {
      const result = await save('partners/' + partnerId + '/offsets', {
        id,
        orgId,
        day,
        amount,
        receivableType: selectedRec.targetType,
        receivableId: selectedRec.id,
        payableType: selectedPay.targetType,
        payableId: selectedPay.id,
        note: note.trim() || null,
      })
      if (!result.response.ok) {
        setError(result.response.status === 404 ? 'Один із вибраних документів більше недоступний. Перевірте поточні залишки.'
          : problemMessage(result.error, 'Не вдалося провести взаємозалік.'))
        if (result.response.status === 409 || result.response.status === 404) refreshTargets()
        return
      }
      notifySuccess('Взаємозалік проведено.')
      saved()
    } catch {
      setError('Немає зв’язку із сервером.')
    } finally {
      setBusy(false)
    }
  }

  return (
    <Modal opened onClose={() => { if (!busy) close() }} title="Провести взаємозалік боргів" size="md">
      <form onSubmit={onSubmit}>
        <Stack gap="sm">
          <Select
            label="Організація"
            required
            value={orgId}
            onChange={handleOrgChange}
            data={orgs.map((o) => ({ value: o.id, label: o.title }))}
          />
          <Select
            label="Документ «До отримання» (борг контрагента нам)"
            required
            value={selectedRec ? `${selectedRec.targetType}:${selectedRec.id}` : null}
            onChange={(v) => {
              if (!v || v === recKey) return
              setRecKey(v)
              const nextRec = orgReceivables.find((r) => `${r.targetType}:${r.id}` === v)
              syncDefaults(nextRec, selectedPay)
            }}
            data={orgReceivables.map((r) => ({
              value: `${r.targetType}:${r.id}`,
              label: `${r.label} від ${r.day} · залишок ${money(r.due, 'UAH')}`,
            }))}
          />
          <Select
            label="Документ «До сплати» (наш борг або повернення)"
            required
            value={selectedPay ? `${selectedPay.targetType}:${selectedPay.id}` : null}
            onChange={(v) => {
              if (!v || v === payKey) return
              setPayKey(v)
              const nextPay = orgPayables.find((p) => `${p.targetType}:${p.id}` === v)
              syncDefaults(selectedRec, nextPay)
            }}
            data={orgPayables.map((p) => ({
              value: `${p.targetType}:${p.id}`,
              label: `${p.label} від ${p.day} · залишок ${money(p.due, 'UAH')}`,
            }))}
          />
          <Group grow>
            <TextInput
              label="Сума взаємозаліку, грн"
              type="number"
              required
              min="0.01"
              max={maxAmount || undefined}
              step="0.01"
              value={amount}
              onChange={(e) => setAmount(e.currentTarget.value)}
            />
            <AppDateInput
              label="Дата взаємозаліку"
              required
              clearable={false}
              min={minDay}
              value={day}
              onChange={setDay}
            />
          </Group>
          <TextInput
            label="Примітка (необов’язково)"
            placeholder="Наприклад, взаємозалік за поверненням"
            maxLength={300}
            value={note}
            onChange={(e) => setNote(e.currentTarget.value)}
          />
          {error && <Alert color="red">{error}</Alert>}
          <Group justify="end">
            <Button variant="default" disabled={busy} onClick={close}>Скасувати</Button>
            <Button type="submit" loading={busy} disabled={!selectedRec || !selectedPay || !maxAmount || maxAmount === '0.00'}>
              Провести взаємозалік
            </Button>
          </Group>
        </Stack>
      </form>
    </Modal>
  )
}
