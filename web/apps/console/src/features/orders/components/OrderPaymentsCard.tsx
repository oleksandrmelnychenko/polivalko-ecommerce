import { IconCreditCard, IconPlus, IconRotateClockwise } from '@tabler/icons-react'
import { Alert, Button, Group, Modal, Select, Stack, Table, Text, TextInput } from '@mantine/core'
import { useMemo, useState, type FormEvent } from 'react'
import { Link } from 'react-router-dom'
import { formatDateTime, formatMoney } from '@polivalko/shared/lib/format'
import { usePermissions } from '@/features/auth'
import { useRegister, type MoneyAccountRow } from '@/shared/api/accounting'
import { withCsrf } from '@/shared/api/csrf'
import { problemMessage } from '@/shared/api/problem'
import { useApiQuery } from '@/shared/api/useApiQuery'
import { PermissionKeys } from '@/shared/auth/permissionKeys'
import { notifySuccess } from '@/shared/ui/notify'
import { TableChip } from '@/shared/ui/TableChip'
import {
  deleteOrderManualPayment,
  getOrderManualPayments,
  getOrderPayments,
  recordOrderManualPayment,
  type ConsoleOrder,
  type OrderManualPayment,
} from '../api/orderDetailApi'
import { attemptLabel, outcomeTone } from '../lib/orderDetail'
import { OrderCard, OrderLoadState } from './OrderCard'

function todayKyiv() {
  return new Intl.DateTimeFormat('sv-SE', { timeZone: 'Europe/Kyiv' }).format(new Date())
}

const uah = (value: number) => formatMoney({ value: value.toFixed(2), currency: 'UAH' })

export function OrderPaymentsCard({
  order,
  version,
  onOrderChange,
}: {
  order: ConsoleOrder
  version: string
  onOrderChange: (next: ConsoleOrder) => void
}) {
  if (order.paymentMethod === 'card') {
    return <OnlinePaymentsCard number={order.number} version={version} />
  }
  return <ManualPaymentsCard order={order} version={version} onOrderChange={onOrderChange} />
}

function OnlinePaymentsCard({ number, version }: { number: string; version: string }) {
  const payments = useApiQuery(`order-payments:${number}:${version}`, () => getOrderPayments(number), { keepPrevious: true })
  const rows = payments.data ?? []

  return (
    <OrderCard icon={IconCreditCard} className="order-area-payments order-no-print" title="Онлайн-оплата">
      <OrderLoadState state={payments} empty={payments.status === 'ready' && rows.length === 0 ? 'Спроб онлайн-оплати не було.' : undefined}>
        <Table.ScrollContainer minWidth={620} type="native">
          <Table className="order-table" verticalSpacing={8} horizontalSpacing={14}>
            <Table.Thead>
              <Table.Tr>
                <Table.Th scope="col">Створено</Table.Th>
                <Table.Th scope="col">Провайдер</Table.Th>
                <Table.Th scope="col">Стан</Table.Th>
                <Table.Th scope="col" className="is-num">
                  Сума
                </Table.Th>
                <Table.Th scope="col" className="is-num">
                  Повідомлень
                </Table.Th>
              </Table.Tr>
            </Table.Thead>
            <Table.Tbody>
              {rows.map((row) => (
                <Table.Tr key={row.id}>
                  <Table.Td className="is-nowrap">{formatDateTime(row.createdAt)}</Table.Td>
                  <Table.Td>
                    <span className="app-cell-stack">
                      <span>{row.provider}</span>
                      {row.providerPaymentId ? <span className="app-cell-sub order-code">{row.providerPaymentId}</span> : null}
                    </span>
                  </Table.Td>
                  <Table.Td>
                    <span className="order-wrap-stack">
                      <span>
                        <TableChip tone={outcomeTone(row.status)} value={attemptLabel[row.status] ?? row.status} />
                      </span>
                      {row.failureReason ? <span className="order-muted">{row.failureReason}</span> : null}
                    </span>
                  </Table.Td>
                  <Table.Td className="is-num is-strong"><span className="money">{formatMoney(row.amount)}</span></Table.Td>
                  <Table.Td className="is-num">{row.eventsCount}</Table.Td>
                </Table.Tr>
              ))}
            </Table.Tbody>
          </Table>
        </Table.ScrollContainer>
      </OrderLoadState>
    </OrderCard>
  )
}

function ManualPaymentsCard({
  order,
  version,
  onOrderChange,
}: {
  order: ConsoleOrder
  version: string
  onOrderChange: (next: ConsoleOrder) => void
}) {
  const { can } = usePermissions()
  const payments = useApiQuery(`order-manual-payments:${order.number}:${version}`, () => getOrderManualPayments(order.number), { keepPrevious: true })
  const rows = payments.data ?? []
  const [recording, setRecording] = useState(false)
  const [reversing, setReversing] = useState<OrderManualPayment | null>(null)
  const [busyReverse, setBusyReverse] = useState(false)
  const [reverseError, setReverseError] = useState('')

  const paidTotal = rows.reduce((sum, r) => sum + (Number(r.amount) || 0), 0)
  const orderTotal = Number(order.total.value) || 0
  const remaining = Math.max(0, Number((orderTotal - paidTotal).toFixed(2)))
  const canRecord = (can(PermissionKeys.Accounting.Pay) || can(PermissionKeys.Orders.ChangeStatus)) && order.status !== 'cancelled' && remaining > 0
  const canReverse = (can(PermissionKeys.Accounting.Post) || can(PermissionKeys.Orders.ChangeStatus)) && order.refunds.every((r) => r.status === 'failed')

  async function confirmReverse() {
    if (!reversing || busyReverse) return
    setBusyReverse(true)
    setReverseError('')
    try {
      const result = await withCsrf((headers) => deleteOrderManualPayment(headers, order.number, reversing.id))
      if (!result.data) {
        setReverseError(problemMessage(result.error, 'Не вдалося сторнувати оплату.'))
        return
      }
      notifySuccess('Оплату замовлення сторновано.')
      setReversing(null)
      onOrderChange(result.data)
      payments.reload()
    } catch {
      setReverseError('Немає зв’язку із сервером.')
    } finally {
      setBusyReverse(false)
    }
  }

  return (
    <>
      <OrderCard
        icon={IconCreditCard}
        className="order-area-payments order-no-print"
        title={order.paymentMethod === 'bank_transfer' ? 'Оплата за IBAN' : 'Оплата (готівка / післяплата)'}
        aside={
          <>
            <span className="order-card-meta">
              сплачено <span className="money">{uah(paidTotal)}</span> з <span className="money">{formatMoney(order.total)}</span>
            </span>
            {canRecord && (
              <Button size="compact-xs" leftSection={<IconPlus size={13} />} onClick={() => setRecording(true)}>
                Зафіксувати оплату
              </Button>
            )}
          </>
        }
      >
        <OrderLoadState
          state={payments}
          empty={
            payments.status === 'ready' && rows.length === 0
              ? 'Оплат ще не зафіксовано. Після отримання коштів натисніть «Зафіксувати оплату», щоб зарахувати суму в касу або на рахунок.'
              : undefined
          }
        >
          <Table.ScrollContainer minWidth={620} type="native">
            <Table className="order-table" verticalSpacing={8} horizontalSpacing={14}>
              <Table.Thead>
                <Table.Tr>
                  <Table.Th scope="col">Дата</Table.Th>
                  <Table.Th scope="col">Спосіб</Table.Th>
                  <Table.Th scope="col">Каса / рахунок</Table.Th>
                  <Table.Th scope="col">Підстава</Table.Th>
                  <Table.Th scope="col" className="is-num">Сума</Table.Th>
                  {canReverse && <Table.Th scope="col" />}
                </Table.Tr>
              </Table.Thead>
              <Table.Tbody>
                {rows.map((row) => (
                  <Table.Tr key={row.id}>
                    <Table.Td className="is-nowrap">{row.day}</Table.Td>
                    <Table.Td>{row.method === 'bank' ? 'Банк' : 'Готівка'}</Table.Td>
                    <Table.Td>
                      <span>{row.accountTitle}</span>
                      <Text size="xs" c="dimmed">{row.recordedBy}</Text>
                    </Table.Td>
                    <Table.Td>{row.reference}</Table.Td>
                    <Table.Td className="is-num is-strong"><span className="money">{uah(Number(row.amount))}</span></Table.Td>
                    {canReverse && (
                      <Table.Td>
                        <Button
                          size="compact-xs"
                          variant="subtle"
                          color="red"
                          leftSection={<IconRotateClockwise size={13} />}
                          onClick={() => {
                            setReverseError('')
                            setReversing(row)
                          }}
                        >
                          Сторнувати
                        </Button>
                      </Table.Td>
                    )}
                  </Table.Tr>
                ))}
              </Table.Tbody>
            </Table>
          </Table.ScrollContainer>
        </OrderLoadState>
      </OrderCard>

      {recording && (
        <RecordManualPaymentModal
          order={order}
          remaining={remaining}
          close={() => setRecording(false)}
          onRecorded={(next) => {
            setRecording(false)
            onOrderChange(next)
            payments.reload()
          }}
        />
      )}

      <Modal
        opened={reversing !== null}
        onClose={() => { if (!busyReverse) setReversing(null) }}
        title="Сторнувати оплату замовлення?"
        size="sm"
      >
        <Stack>
          {reversing && (
            <Text size="sm">
              Сторнувати оплату <b>{uah(Number(reversing.amount))}</b> від {reversing.day} ({reversing.reference})? Проводка в «Касах і рахунках» також видалиться.
            </Text>
          )}
          {reverseError && <Alert color="red">{reverseError}</Alert>}
          <Group justify="end">
            <Button variant="default" disabled={busyReverse} onClick={() => setReversing(null)}>Скасувати</Button>
            <Button color="red" loading={busyReverse} onClick={confirmReverse}>Сторнувати</Button>
          </Group>
        </Stack>
      </Modal>
    </>
  )
}

function RecordManualPaymentModal({
  order,
  remaining,
  close,
  onRecorded,
}: {
  order: ConsoleOrder
  remaining: number
  close: () => void
  onRecorded: (next: ConsoleOrder) => void
}) {
  const { can } = usePermissions()
  const [id] = useState(() => crypto.randomUUID())
  const [day, setDay] = useState(todayKyiv)
  const [amount, setAmount] = useState(remaining.toFixed(2))
  const [method, setMethod] = useState(order.paymentMethod === 'pay_on_pickup' ? 'cash' : 'bank')
  const [accountId, setAccountId] = useState<string | null>(null)
  const [manualAccount, setManualAccount] = useState(false)
  const [accountTitle, setAccountTitle] = useState('')
  const [reference, setReference] = useState(
    order.paymentMethod === 'bank_transfer'
      ? `Оплата IBAN за №${order.number}`
      : order.paymentMethod === 'cash_on_delivery'
        ? `Післяплата Нова пошта №${order.number}`
        : `Оплата при самовивозі №${order.number}`,
  )
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')

  const accountsQuery = useRegister<MoneyAccountRow[]>('accounts', can(PermissionKeys.Accounting.View))
  const matchingAccounts = useMemo(
    () => (accountsQuery.data ?? []).filter((a) => !a.isArchived && a.kind === method),
    [accountsQuery.data, method],
  )
  const selectedAccount = useMemo(
    () => matchingAccounts.find((a) => a.id === accountId) ?? (!manualAccount && matchingAccounts.length === 1 ? matchingAccounts[0] : null),
    [matchingAccounts, accountId, manualAccount],
  )

  async function onSubmit(e: FormEvent) {
    e.preventDefault()
    if (busy) return
    setBusy(true)
    setError('')
    try {
      const result = await withCsrf((headers) =>
        recordOrderManualPayment(headers, order.number, {
          id,
          day,
          amount,
          method,
          accountId: selectedAccount && !manualAccount ? selectedAccount.id : null,
          accountTitle: selectedAccount && !manualAccount ? selectedAccount.title : accountTitle,
          reference,
        }),
      )
      if (!result.data) {
        setError(problemMessage(result.error, 'Не вдалося зафіксувати оплату.'))
        return
      }
      notifySuccess('Оплату замовлення зафіксовано.')
      onRecorded(result.data)
    } catch {
      setError('Немає зв’язку із сервером.')
    } finally {
      setBusy(false)
    }
  }

  return (
    <Modal opened onClose={() => { if (!busy) close() }} title={`Зафіксувати оплату · № ${order.number}`} size="md">
      <form onSubmit={onSubmit}>
        <Stack gap="sm">
          <Text size="sm">
            Залишок до сплати · <strong>{uah(remaining)}</strong>
          </Text>
          <Group grow>
            <TextInput
              label="Сума, грн"
              type="number"
              required
              min="0.01"
              max={remaining.toFixed(2)}
              step="0.01"
              value={amount}
              onChange={(e) => setAmount(e.currentTarget.value)}
            />
            <TextInput
              label="Дата оплати"
              type="date"
              required
              value={day}
              onChange={(e) => setDay(e.currentTarget.value)}
            />
          </Group>
          <Select
            label="Спосіб зарахування"
            value={method}
            onChange={(v) => {
              if (!v) return
              setMethod(v)
              setAccountId(null)
              setManualAccount(false)
            }}
            data={[
              { value: 'bank', label: 'Банківський рахунок' },
              { value: 'cash', label: 'Готівкова каса' },
            ]}
          />
          {matchingAccounts.length > 0 && !manualAccount ? (
            <Stack gap={4}>
              <Select
                label={method === 'bank' ? 'Рахунок із розділу «Каси й рахунки»' : 'Каса із розділу «Каси й рахунки»'}
                placeholder="Оберіть рахунок або касу"
                required
                searchable
                value={selectedAccount?.id ?? null}
                onChange={setAccountId}
                data={matchingAccounts.map((a) => ({
                  value: a.id,
                  label: `${a.title} (${a.organization}) · ${uah(Number(a.balance))}`,
                }))}
              />
              <Button size="compact-xs" variant="subtle" style={{ alignSelf: 'flex-start' }} onClick={() => setManualAccount(true)}>
                Вказати назву вручну без проводки в касу
              </Button>
            </Stack>
          ) : (
            <Stack gap={4}>
              <TextInput
                label={method === 'bank' ? 'Рахунок' : 'Каса'}
                required
                maxLength={150}
                value={accountTitle}
                onChange={(e) => setAccountTitle(e.currentTarget.value)}
              />
              {matchingAccounts.length > 0 ? (
                <Button size="compact-xs" variant="subtle" style={{ alignSelf: 'flex-start' }} onClick={() => setManualAccount(false)}>
                  Обрати зі списку кас і рахунків
                </Button>
              ) : (
                <Text size="xs" c="dimmed">
                  Створіть рахунок у <Link to="/finance/accounts">«Каси й рахунки»</Link>, щоб баланс оновлювався автоматично.
                </Text>
              )}
            </Stack>
          )}
          <TextInput
            label="Підстава / номер платежу"
            required
            maxLength={150}
            value={reference}
            onChange={(e) => setReference(e.currentTarget.value)}
          />
          {error && <Alert color="red">{error}</Alert>}
          <Group justify="end">
            <Button variant="default" disabled={busy} onClick={close}>Скасувати</Button>
            <Button type="submit" loading={busy} disabled={matchingAccounts.length > 0 && !manualAccount && !selectedAccount}>
              Зафіксувати оплату
            </Button>
          </Group>
        </Stack>
      </form>
    </Modal>
  )
}
