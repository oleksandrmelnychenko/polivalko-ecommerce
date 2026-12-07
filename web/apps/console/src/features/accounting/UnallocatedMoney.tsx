import { Alert, Button, Group, Modal, Select, Stack, Table, Text } from '@mantine/core'
import { useState } from 'react'
import type { components } from '@polivalko/shared/api/schema'
import { PageState } from '@/shared/ui/PageState'
import { Paginator } from '@/shared/ui/paginator/Paginator'
import { usePermissions } from '@/features/auth'
import { PermissionKeys } from '@/shared/auth/permissionKeys'
import { problemMessage } from '@/shared/api/problem'
import { smartOptionsFilter } from '@/shared/lib/smartSelect'
import { Grid } from './RegisterTable'
import { money, save, useRegister } from './api'
import type { MoneyAccountRow } from './MoneyAccounts'

const labels: Record<string,string> = {
  card_payment: 'Карткова оплата замовлення',
  card_refund: 'Повернення на картку',
  order_payment: 'Оплата замовлення',
  order_refund: 'Повернення за замовленням',
  invoice_payment: 'Розрахунок за накладною',
  opening_payment: 'Погашення початкового боргу',
}
const hryvnia = (value: number) => money(value.toFixed(2), 'UAH')

export function UnallocatedMoney({ accounts, onAllocated }: { accounts: MoneyAccountRow[]; onAllocated: () => void }) {
  const [page,setPage] = useState(1)
  const [selected,setSelected] = useState<components['schemas']['UnallocatedMoneyRow'] | null>(null)
  const [accountId,setAccountId] = useState<string | null>(null)
  const [busy,setBusy] = useState(false)
  const [error,setError] = useState('')
  const { can } = usePermissions()
  const canAllocate = can(PermissionKeys.Accounting.Pay)
  const query = useRegister<components['schemas']['UnallocatedMoneyPage']>('unallocated-money?page=' + page)
  const options = accounts.filter(a => selected && (!selected.orgId || a.orgId === selected.orgId)
    && (!selected.accountKind || selected.accountKind === a.kind) && a.openingDay <= selected.day)
  async function allocate() {
    if (!selected || !accountId || busy) return
    setBusy(true)
    setError('')
    try {
      const result = await save('unallocated-money/' + selected.kind + '/' + selected.id + '/allocate', { accountId })
      if (!result.response.ok) { setError(problemMessage(result.error, 'Не вдалося рознести операцію.')); return }
      setSelected(null)
      query.reload()
      onAllocated()
    } catch {
      setError('Перевірте з’єднання й повторіть дію.')
    } finally { setBusy(false) }
  }
  if (query.data?.totals.count === 0) return null
  return <section className="ledger-card">
    <header className="ledger-card-head"><h2>Нерознесені оплати й повернення</h2></header>
    {!query.data ? <PageState kind={query.status === 'ready' ? 'empty' : query.status} onRetry={query.reload} /> : <>
      <Text size="sm">Оберіть рахунок за випискою або первинним документом, щоб включити операцію в його залишок.</Text>
      <Group my="sm"><Text>Надходження · {hryvnia(query.data.totals.incoming)}</Text>
        <Text>Видатки · {hryvnia(query.data.totals.outgoing)}</Text>
        <Text>Різниця · {hryvnia(query.data.totals.incoming - query.data.totals.outgoing)}</Text></Group>
      <Grid columns={['Дата','Операція','Документ','Назва рахунку в документі','Підстава','Сума', ...(canAllocate ? ['Дія'] : [])]}>
        {query.data.items.map(row => <Table.Tr key={row.kind + row.id}>
          <Table.Td>{row.day}</Table.Td><Table.Td>{labels[row.kind] ?? row.kind}</Table.Td><Table.Td>{row.document}</Table.Td>
          <Table.Td>{row.accountTitle || 'Не вказано'}</Table.Td><Table.Td>{row.reference}</Table.Td><Table.Td>{hryvnia(row.amount)}</Table.Td>
          {canAllocate && <Table.Td>{row.kind === 'card_refund' && !row.orgId ? <Text size="xs">Спочатку рознесіть оплату</Text> : <Button size="compact-xs" variant="default" onClick={() => {
            setSelected(row); setAccountId(null); setError('')
          }}>Рознести</Button>}</Table.Td>}
        </Table.Tr>)}
      </Grid>
      <Paginator page={page} pageSize={50} totalPages={Math.ceil(query.data.totals.count / 50)}
        isLoading={query.isFetching} onPageChange={setPage} onRefresh={query.reload}/>
    </>}
    <Modal opened={Boolean(selected)} onClose={() => { if (!busy) setSelected(null) }} title="Рознести операцію на рахунок">
      {selected && <Stack>
        <Text>{selected.document} · {selected.day} · {hryvnia(selected.amount)}</Text>
        <Select label="Каса або рахунок" placeholder="Оберіть рахунок за первинним документом" required searchable filter={smartOptionsFilter}
          value={accountId} onChange={setAccountId} data={options.map(a => ({value:a.id,label:a.title + ' · ' + a.organization}))}/>
        {!options.length && <Text size="sm">Потрібен активний рахунок, відкритий на дату цієї операції.</Text>}
        {error && <Alert color="red">{error}</Alert>}
        <Button disabled={!accountId} loading={busy} onClick={allocate}>Провести рознесення</Button>
      </Stack>}
    </Modal>
  </section>
}
