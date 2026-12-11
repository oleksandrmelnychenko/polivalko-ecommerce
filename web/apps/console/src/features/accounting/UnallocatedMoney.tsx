import { Alert, Button, Group, Modal, Select, Stack, Table, Text } from '@mantine/core'
import { IconInbox } from '@tabler/icons-react'
import { useState } from 'react'
import type { components } from '@polivalko/shared/api/schema'
import { MetricLabel } from '@/shared/ui/MetricCard'
import { PageState } from '@/shared/ui/PageState'
import { Paginator } from '@/shared/ui/paginator/Paginator'
import { TableChip } from '@/shared/ui/TableChip'
import { usePermissions } from '@/features/auth'
import { PermissionKeys } from '@/shared/auth/permissionKeys'
import { problemMessage } from '@/shared/api/problem'
import { smartOptionsFilter } from '@/shared/lib/smartSelect'
import { Grid } from './RegisterTable'
import { money, save, useRegister } from './api'
import type { MoneyAccountRow } from './MoneyAccounts'

const labels: Record<string, string> = {
  card_payment: 'Карткова оплата замовлення',
  card_refund: 'Повернення на картку',
  order_payment: 'Оплата замовлення',
  order_refund: 'Повернення за замовленням',
  invoice_payment: 'Розрахунок за накладною',
  opening_payment: 'Погашення початкового боргу',
}
const hryvnia = (value: number) => money(value.toFixed(2), 'UAH')

export function UnallocatedMoney({ accounts, onAllocated }: { accounts: MoneyAccountRow[]; onAllocated: () => void }) {
  const [page, setPage] = useState(1)
  const [selected, setSelected] = useState<components['schemas']['UnallocatedMoneyRow'] | null>(null)
  const [accountId, setAccountId] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const { can } = usePermissions()
  const canAllocate = can(PermissionKeys.Accounting.Pay)
  const query = useRegister<components['schemas']['UnallocatedMoneyPage']>('unallocated-money?page=' + page)
  const options = accounts.filter(
    (a) =>
      selected &&
      (!selected.orgId || a.orgId === selected.orgId) &&
      (!selected.accountKind || selected.accountKind === a.kind) &&
      a.openingDay <= selected.day,
  )

  async function allocate() {
    if (!selected || !accountId || busy) return
    setBusy(true)
    setError('')
    try {
      const result = await save('unallocated-money/' + selected.kind + '/' + selected.id + '/allocate', { accountId })
      if (!result.response.ok) {
        setError(problemMessage(result.error, 'Не вдалося розподілити операцію.'))
        return
      }
      setSelected(null)
      query.reload()
      onAllocated()
    } catch {
      setError('Перевірте з’єднання й повторіть дію.')
    } finally {
      setBusy(false)
    }
  }

  if (query.data?.totals.count === 0) return null

  const totals = query.data?.totals
  const diff = totals ? totals.incoming - totals.outgoing : 0
  const totalPages = totals ? Math.ceil(totals.count / 50) : 1

  return (
    <section className="ledger-card unallocated-money-card">
      <header className="ledger-card-head">
        <h2>
          <MetricLabel icon={IconInbox}>Нерозподілені оплати й повернення</MetricLabel>
        </h2>
        {totals && (
          <Group gap="xs" wrap="wrap" align="center">
            <span className="ledger-count">Операцій · {totals.count.toLocaleString('uk-UA')}</span>
            <Paginator
              page={page}
              pageSize={50}
              totalPages={totalPages}
              isLoading={query.isFetching}
              onPageChange={setPage}
              onRefresh={query.reload}
            />
          </Group>
        )}
      </header>

      {!query.data ? (
        <PageState kind={query.status === 'ready' ? 'empty' : query.status} onRetry={query.reload} />
      ) : (
        <>
          <div className="unallocated-money-meta">
            <Text size="sm" c="dimmed">
              Оберіть рахунок за випискою або первинним документом, щоб включити операцію в його залишок.
            </Text>
            <div className="unallocated-money-totals" role="group" aria-label="Підсумки нерозподілених операцій">
              <span className="unallocated-money-pill">
                <span className="unallocated-money-pill-label">Надходження</span>
                <strong className="unallocated-money-pill-value is-in">{hryvnia(query.data.totals.incoming)}</strong>
              </span>
              <span className="unallocated-money-pill">
                <span className="unallocated-money-pill-label">Видатки</span>
                <strong className="unallocated-money-pill-value is-out">{hryvnia(query.data.totals.outgoing)}</strong>
              </span>
              <span className="unallocated-money-pill">
                <span className="unallocated-money-pill-label">Різниця</span>
                <strong className={`unallocated-money-pill-value${diff < 0 ? ' is-out' : ''}`}>{hryvnia(diff)}</strong>
              </span>
            </div>
          </div>

          <Grid columns={['Дата', 'Операція', 'Документ', 'Назва рахунку в документі', 'Підстава', 'Сума', ...(canAllocate ? ['Дія'] : [])]}>
            {query.data.items.map((row) => {
              const inflow = row.amount >= 0
              return (
                <Table.Tr key={row.kind + row.id}>
                  <Table.Td data-label="Дата" className="ledger-number">
                    {row.day}
                  </Table.Td>
                  <Table.Td data-label="Операція">
                    <TableChip tone={inflow ? 'success' : 'neutral'} value={labels[row.kind] ?? row.kind} />
                  </Table.Td>
                  <Table.Td data-label="Документ" className="doc-code">
                    {row.document}
                  </Table.Td>
                  <Table.Td data-label="Назва рахунку в документі">
                    <Text size="sm" c={row.accountTitle ? undefined : 'dimmed'}>
                      {row.accountTitle || 'Не вказано'}
                    </Text>
                  </Table.Td>
                  <Table.Td data-label="Підстава">{row.reference}</Table.Td>
                  <Table.Td data-label="Сума" className="register-money">
                    <Text fw={600} c={inflow ? 'teal' : 'red'}>
                      {inflow ? '+' : ''}
                      {hryvnia(row.amount)}
                    </Text>
                  </Table.Td>
                  {canAllocate && (
                    <Table.Td data-label="Дія">
                      {row.kind === 'card_refund' && !row.orgId ? (
                        <Text size="xs" c="dimmed">
                          Спочатку розподіліть оплату
                        </Text>
                      ) : (
                        <Button
                          size="compact-xs"
                          variant="default"
                          onClick={() => {
                            setSelected(row)
                            setAccountId(null)
                            setError('')
                          }}
                        >
                          Розподілити
                        </Button>
                      )}
                    </Table.Td>
                  )}
                </Table.Tr>
              )
            })}
          </Grid>
        </>
      )}

      <Modal opened={Boolean(selected)} onClose={() => { if (!busy) setSelected(null) }} title="Розподілити операцію на рахунок">
        {selected && (
          <Stack>
            <Text size="sm">
              {selected.document} · {selected.day} · <b>{hryvnia(selected.amount)}</b>
            </Text>
            <Select
              label="Каса або рахунок"
              placeholder="Оберіть рахунок за первинним документом"
              required
              searchable
              filter={smartOptionsFilter}
              value={accountId}
              onChange={setAccountId}
              data={options.map((a) => ({ value: a.id, label: a.title + ' · ' + a.organization }))}
            />
            {!options.length && <Text size="sm" c="dimmed">Потрібен активний рахунок, відкритий на дату цієї операції.</Text>}
            {error && <Alert color="red">{error}</Alert>}
            <Button disabled={!accountId} loading={busy} onClick={allocate}>
              Прив’язати до рахунку
            </Button>
          </Stack>
        )}
      </Modal>
    </section>
  )
}
