import { Alert, Button, FileInput, Modal, Select, Stack, Table, Text } from '@mantine/core'
import { useState } from 'react'
import type { components } from '@polivalko/shared/api/schema'
import { problemMessage } from '@/shared/api/problem'
import { Paginator } from '@/shared/ui/paginator/Paginator'
import { Grid } from './RegisterTable'
import { money, save, useRegister, type Page } from './api'
import type { MoneyAccountRow } from './MoneyAccounts'
import { formatPayoutNet } from './lib/payoutFormat'

type History = components['schemas']['PayoutHistoryRow']
type Result = components['schemas']['PayoutResult']
const sample = [
  'payout_id;date;kind;order_number;source_id;amount',
  'BANK-001;2026-12-03;payout;;;980.00',
  'BANK-001;2026-12-03;payment;PV-12345678;11111111-1111-4111-8111-111111111111;1000.00',
  'BANK-001;2026-12-03;fee;;;-20.00',
].join('\r\n')
const sampleUrl = 'data:text/csv;charset=utf-8,' + encodeURIComponent('\uFEFF' + sample)
const format = (value: number | string) => money(Number(value).toFixed(2), 'UAH')

export function PayoutStatements({
  accounts,
  canImport,
  onImported,
  opened: controlledOpen,
  onClose: controlledClose,
}: {
  accounts: MoneyAccountRow[]
  canImport: boolean
  onImported: () => void
  opened?: boolean
  onClose?: () => void
}) {
  const [internalOpen, setInternalOpen] = useState(false)
  const controlled = controlledOpen !== undefined
  const open = controlled ? controlledOpen : internalOpen
  const close = () => {
    if (controlled) controlledClose?.()
    else setInternalOpen(false)
  }
  const [account, setAccount] = useState<string | null>(null)
  const [file, setFile] = useState<File | null>(null)
  const [page, setPage] = useState(1)
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)
  const [message, setMessage] = useState('')
  const options = accounts.filter(a => a.kind === 'bank' && a.currency === 'UAH')
  const effectiveAccount = account ?? (options.length === 1 ? options[0].id : null)
  const path = 'accounts/' + effectiveAccount + '/payout-statements'
  const history = useRegister<Page<History>>(path + '?page=' + page, open && Boolean(effectiveAccount))

  async function upload() {
    if (!effectiveAccount || !file || busy) return
    setMessage('')
    setError('')
    if (file.size > 512000) { setError('Оберіть CSV до 500 КіБ.'); return }
    setBusy(true)
    try {
      const csv = new TextDecoder('utf-8', { fatal: true }).decode(await file.arrayBuffer())
      const res = await save<Result[]>(path, { csv })
      if (!res.response.ok || !res.data) { setError(problemMessage(res.error,'Імпорт не виконано.')); return }
      const previous = res.data.filter(r => r.previouslyImported).length
      setMessage(`Імпортовано виплат: ${res.data.length - previous}. Раніше звірено: ${previous}.`)
      setFile(null)
      setPage(1)
      history.reload()
      onImported()
    } catch (err) {
      setError(err instanceof TypeError && /encod/i.test(err.message)
        ? 'Збережіть CSV у кодуванні UTF-8.' : 'Не вдалося прочитати файл або завершити запит. Повторіть імпорт.')
    } finally { setBusy(false) }
  }
  return <>
    {!controlled && <Button radius="xl" variant="default" onClick={() => setInternalOpen(true)}>Виписки еквайра</Button>}
    <Modal opened={open} onClose={() => { if (!busy) close() }} size="xl" title="Виписки еквайра">
      <Stack>
        <Select searchable label="Банківський рахунок" placeholder="Оберіть рахунок ФОП" value={effectiveAccount} disabled={busy}
          data={options.map(a => ({value:a.id,label:a.title + ' · ' + a.organization}))} onChange={id => {
            setAccount(id); setFile(null); setPage(1); setMessage(''); setError('')
          }} />
        {canImport && effectiveAccount && !options.find(a => a.id === effectiveAccount)?.isArchived && <>
          <details><summary>Формат виписки та зразок CSV</summary>
            <Text size="sm">CSV у UTF-8, роздільник — крапка з комою. Кожна виплата має один рядок payout із чистою сумою. Для payment і refund вкажіть номер замовлення й UUID карткової оплати або повернення. Повернення та сумарну комісію fee записуйте зі знаком мінус.</Text>
            <Text size="sm">Якщо комісію вже проведено, вкажіть UUID витрати з категорією «Комісія еквайрингу» або використайте номер виплати як підставу витрати. Інакше імпорт створить витрату.</Text>
            <a href={sampleUrl} download="payout-example.csv">Завантажити зразок CSV</a>
          </details>
          <FileInput label="Файл виписки CSV" accept=".csv,text/csv" clearable value={file} disabled={busy}
            onChange={v => { setFile(v); setMessage(''); setError('') }} />
          <Button loading={busy} disabled={!file} onClick={upload}>Імпортувати виписку</Button>
        </>}
        {error && <Alert color="red" role="alert">{error}</Alert>}
        {message && <Text role="status">{message}</Text>}
        {effectiveAccount && history.status === 'error' && <Alert color="red">Не вдалося завантажити історію виплат.</Alert>}
        {effectiveAccount && history.data && (history.data.total ? <>
          <Grid columns={['Дата','Виплата','Рух за рахунком','Комісія','Замовлення']}>
            {history.data.items.map(row => <Table.Tr key={row.id}>
              <Table.Td>{row.day}</Table.Td><Table.Td>{row.reference}</Table.Td>
              <Table.Td>{formatPayoutNet(row.net, fixed => money(fixed, 'UAH'))}</Table.Td>
              <Table.Td>{format(row.fees)}</Table.Td><Table.Td>{row.orders}</Table.Td>
            </Table.Tr>)}
          </Grid>
          <Paginator page={page} pageSize={50} totalPages={Math.ceil(history.data.total/50)}
            isLoading={history.isFetching} onPageChange={setPage} onRefresh={history.reload}/>
        </> : <Text size="sm">За цим рахунком ще немає імпортованих виплат.</Text>)}
      </Stack>
    </Modal>
  </>
}
