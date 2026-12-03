import { Alert, Button, Group, Modal, Select, Stack, Table, Text, TextInput } from '@mantine/core'
import { useState, type FormEvent } from 'react'
import { Link } from 'react-router-dom'
import type { components } from '@polivalko/shared/api/schema'
import { usePermissions } from '@/features/auth'
import { problemMessage } from '@/shared/api/problem'
import { PermissionKeys } from '@/shared/auth/permissionKeys'
import { DocumentLink } from '@/shared/ui/DocumentLink'
import { PageState } from '@/shared/ui/PageState'
import { Paginator } from '@/shared/ui/paginator/Paginator'
import { Grid } from './RegisterTable'
import { money, save, txKindLabels, useRegister } from './api'

type Line = components['schemas']['TaxIncomeLine']
const treatments: Record<string,string> = {
  receipt: 'Отриманий дохід', refund: 'Повернення покупцю', transfer: 'Між власними рахунками', excluded: 'Виключено',
  review: 'Звірити документ', profile: 'Звірити податковий профіль або валюту', unmatched_transfer: 'Звірити пару переказу',
}

export function TaxIncomeRegister({ orgId, orgName, month }: { orgId: string; orgName: string; month: string }) {
  const [page, setPage] = useState(1)
  const [editing, setEditing] = useState<Line | null>(null)
  const [confirmClose, setConfirmClose] = useState(false)
  const [closing, setClosing] = useState(false)
  const [closeError, setCloseError] = useState('')
  const { can } = usePermissions()
  const url = 'organizations/' + orgId + '/tax-income'
  const query = useRegister<components['schemas']['TaxIncomeMonth']>(url + '?month=' + encodeURIComponent(month + '-01') + '&page=' + page)
  if (!query.data) return <PageState kind={query.status === 'ready' ? 'empty' : query.status} onRetry={query.reload} />
  const { totals, lines, closure } = query.data
  async function closeMonth() {
    if (closing) return
    setClosing(true)
    setCloseError('')
    try {
      const result = await save(url + '/close?month=' + encodeURIComponent(month + '-01'))
      if (!result.response.ok) setCloseError(problemMessage(result.error, 'Не вдалося закрити місяць.'))
      setConfirmClose(false)
      query.reload()
    } catch { setCloseError('Немає зв’язку із сервером.'); setConfirmClose(false) } finally { setClosing(false) }
  }
  return <Stack>
    <Text size="sm">Джерело реєстру — рознесені операції кас і банківських рахунків цього ФОП.</Text>
    <Group><Text>Отримано · {money(totals.receipts, 'UAH')}</Text><Text>Повернено · {money(totals.refunds, 'UAH')}</Text>
      <Text fw={700}>Дохід за місяць · {money(totals.net, 'UAH')}</Text></Group>
    {totals.pending > 0 && <Alert color="yellow">Очікують звірки: {totals.pending}. Підсумок охоплює підтверджені рядки.</Alert>}
    {closure ? <Alert color="teal" title="Місяць закрито">
      {closure.closedBy} · {new Date(closure.closedAt).toLocaleString('uk-UA', { timeZone: 'Europe/Kyiv' })} (Київ)
    </Alert> : can(PermissionKeys.Accounting.Post) && <Group><Button variant="light" disabled={totals.pending > 0}
      onClick={() => { setCloseError(''); setConfirmClose(true) }}>Закрити місяць</Button></Group>}
    {closeError && <Alert color="red" role="alert">{closeError}</Alert>}
    {lines.length ? <Grid columns={['Дата', 'Каса / рахунок', 'Документ', 'Рух коштів', 'Облік', 'У доході, грн']}>
      {lines.map((r) => <Table.Tr key={r.id}>
        <Table.Td>{r.day}</Table.Td><Table.Td>{r.account}</Table.Td>
        <Table.Td>{r.orderNumber ? <Link to={'/sales/orders/' + encodeURIComponent(r.orderNumber)}>{r.orderNumber}</Link>
          : r.documentId ? <DocumentLink id={r.documentId}>{r.reference}</DocumentLink> : r.reference}
          {r.orderNumber && <Text size="xs">{r.reference}</Text>}
          {r.proof && <Text size="xs">{r.proof}</Text>}</Table.Td>
        <Table.Td>{money(r.amount, r.currency)}<Text size="xs">{txKindLabels[r.kind] ?? r.kind}</Text></Table.Td>
        <Table.Td>{treatments[r.treatment] ?? r.treatment}
          {!closure && r.rule === 'review' && can(PermissionKeys.Accounting.Edit) &&
            <Button variant="subtle" size="compact-xs" onClick={() => setEditing(r)}>Звірити</Button>}</Table.Td>
        <Table.Td>{r.treatment === 'receipt' || r.treatment === 'refund' ? money(r.amount)
          : r.treatment === 'excluded' || r.treatment === 'transfer' ? '0,00' : '—'}</Table.Td>
      </Table.Tr>)}</Grid> : <Text>За цей місяць у журналі немає грошових операцій.</Text>}
    <Paginator page={page} pageSize={50} totalPages={Math.ceil(totals.total / 50)} onPageChange={setPage} onRefresh={query.reload} />
    {editing && <Review line={editing} url={url} close={() => setEditing(null)} reload={query.reload} />}
    <Modal opened={confirmClose} onClose={() => { if (!closing) setConfirmClose(false) }} title="Закриття місяця">
      <Stack><Text fw={600}>{orgName} · {month}</Text>
        <Text>До реєстру увійдуть усі операції, проведені на момент закриття. Після цього операції за цей місяць будуть заблоковані.</Text>
        <Group justify="flex-end"><Button variant="default" disabled={closing} onClick={() => setConfirmClose(false)}>Скасувати</Button>
          <Button loading={closing} onClick={closeMonth}>Підтвердити закриття</Button></Group>
      </Stack></Modal>
  </Stack>
}

function Review({ line, url, close, reload }: { line: Line; url: string; close: () => void; reload: () => void }) {
  const [choice, setChoice] = useState<string | null>(line.revision ? line.treatment : null)
  const [proof, setProof] = useState(line.proof ?? '')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const direction = line.amount.startsWith('-') ? 'refund' : 'receipt'
  async function submit(e: FormEvent) {
    e.preventDefault()
    if (busy || !choice || !proof.trim()) return
    setBusy(true)
    try {
      const response = await save(url + '/' + line.id + '/review', { treatment: choice, proof, expectedRevision: line.revision }, 'PUT')
      if (!response.response.ok) { setError(problemMessage(response.error, 'Не вдалося записати рішення.')); reload(); return }
      close(); reload()
    } catch { setError('Немає зв’язку із сервером.') } finally { setBusy(false) }
  }
  return <Modal title="Звірка з первинним документом" opened onClose={() => { if (!busy) close() }}>
    <form onSubmit={submit}><Stack>
      <Text>{line.day} · {line.account} · {money(line.amount, line.currency)} · {line.reference}</Text>
      <Select label="Рішення" required data={[direction, 'excluded'].map(value => ({ value, label: treatments[value] }))} value={choice} onChange={setChoice} />
      <TextInput label="Первинний документ і підстава" maxLength={300} required value={proof} onChange={e => setProof(e.currentTarget.value)} />
      {error && <Alert role="alert" color="red">{error}</Alert>}
      <Button type="submit" loading={busy}>Зберегти рішення</Button>
    </Stack></form></Modal>
}
