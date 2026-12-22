import { IconCreditCard, IconPlus, IconRotateClockwise } from '@tabler/icons-react'
import { Alert, Button, Group, Modal, Select, Stack, Table, Text, TextInput } from '@mantine/core'
import { useMemo, useState, type FormEvent } from 'react'
import { formatDateTime, formatMoney } from '@polivalko/shared/lib/format'
import { usePermissions } from '@/features/auth'
import { withCsrf } from '@/shared/api/csrf'
import { problemMessage } from '@/shared/api/problem'
import { useApiQuery } from '@/shared/api/useApiQuery'
import { PermissionKeys } from '@/shared/auth/permissionKeys'
import { smartOptionsFilter } from '@/shared/lib/smartSelect'
import { AppDateInput } from '@/shared/ui/AppDateInput'
import { notifySuccess } from '@/shared/ui/notify'
import { TableChip } from '@/shared/ui/TableChip'
import {
  deleteOrderManualPayment,
  getOrderManualPayments,
  getOrderPaymentAccounts,
  getOrderPayments,
  recordOrderManualPayment,
  type ConsoleOrder,
  type OrderManualPayment,
} from '../api/orderDetailApi'
import { attemptLabel, outcomeTone } from '../lib/orderDetail'
import { OrderCard, OrderCardBody, OrderLoadState } from './OrderCard'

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
                <Table.Th scope="col" className="is-num">
                  Сума
                </Table.Th>
                <Table.Th scope="col">Платіжний сервіс</Table.Th>
                <Table.Th scope="col">Стан</Table.Th>
                <Table.Th scope="col" className="is-num">
                  Повідомлень
                </Table.Th>
              </Table.Tr>
            </Table.Thead>
            <Table.Tbody>
              {rows.map((row) => (
                <Table.Tr key={row.id}>
                  <Table.Td className="is-nowrap">{formatDateTime(row.createdAt)}</Table.Td>
                  <Table.Td className="is-num is-strong"><span className="money">{formatMoney(row.amount)}</span></Table.Td>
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

  const manualTotal = rows.reduce((sum, r) => sum + (Number(r.amount) || 0), 0)
  const paidTotal = order.receivedPayments ? Number(order.receivedPayments.value) : manualTotal
  const online = paidTotal - manualTotal
  const fullPrepayment = order.codPrepayment && Number(order.codPrepayment.onDelivery.value) === 0
  const locked = Boolean(order.localWaybill && ['new', 'confirmed', 'paid'].includes(order.status))
  const orderTotal = Number(order.total.value) || 0
  const remaining = Math.max(0, Number((orderTotal - paidTotal).toFixed(2)))
  const canRecord = !locked && can(PermissionKeys.Accounting.Pay) && order.status !== 'cancelled' && remaining > 0
  const showAccount = can(PermissionKeys.Accounting.Pay) || can(PermissionKeys.Finance.ViewAccounts)
  const canReverse = !locked && can(PermissionKeys.Accounting.Pay) && can(PermissionKeys.Accounting.Post) && order.refunds.every((r) => r.status === 'failed')

  async function confirmReverse() {
    if (!reversing || busyReverse) return
    setBusyReverse(true)
    setReverseError('')
    try {
      const result = await withCsrf((headers) => deleteOrderManualPayment(headers, order.number, reversing.id))
      if (!result.data) {
        setReverseError(problemMessage(result.error, 'Не вдалося скасувати оплату.'))
        return
      }
      notifySuccess('Оплату замовлення скасовано.')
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
        title={fullPrepayment ? 'Повна передоплата' : order.paymentMethod === 'bank_transfer' ? 'Оплата за IBAN' : 'Оплата (готівка / післяплата)'}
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
        {(order.codPrepayment || (payments.status === 'ready' && online > 0)) && (
          <OrderCardBody>
            <Stack gap="xs" align="stretch">
              {payments.status === 'ready' && online > 0 && <Text size="sm">Покупець сплатив онлайн {uah(online)}.</Text>}
              {order.codPrepayment && (
                <Alert color={order.codPrepayment.isDue ? 'orange' : 'green'}>
                  {order.codPrepayment.isDue
                    ? `До відправлення потрібно отримати ще ${formatMoney(order.codPrepayment.due)}.`
                    : fullPrepayment ? 'Товари оплачено повністю. Без післяплати.' : 'Передоплату отримано.'}
                  {!fullPrepayment && ` Післяплата за товари — ${formatMoney(order.codPrepayment.onDelivery)}.`}
                </Alert>
              )}
            </Stack>
          </OrderCardBody>
        )}
        <OrderLoadState
          state={payments}
          empty={
            payments.status === 'ready' && rows.length === 0
              ? online > 0 ? 'Ручних платежів немає.' : 'Оплат ще не зафіксовано. Після отримання коштів натисніть «Зафіксувати оплату», щоб зарахувати суму в касу або на рахунок.'
              : undefined
          }
        >
          <Table.ScrollContainer minWidth={620} type="native">
            <Table className="order-table" verticalSpacing={8} horizontalSpacing={14}>
              <Table.Thead>
                <Table.Tr>
                  <Table.Th scope="col">Дата</Table.Th>
                  <Table.Th scope="col" className="is-num">Сума</Table.Th>
                  <Table.Th scope="col">Спосіб</Table.Th>
                  <Table.Th scope="col">Каса / рахунок</Table.Th>
                  <Table.Th scope="col">Підстава</Table.Th>
                  {canReverse && <Table.Th scope="col" />}
                </Table.Tr>
              </Table.Thead>
              <Table.Tbody>
                {rows.map((row) => (
                  <Table.Tr key={row.id}>
                    <Table.Td className="is-nowrap">{row.day}</Table.Td>
                    <Table.Td className="is-num is-strong"><span className="money">{uah(Number(row.amount))}</span></Table.Td>
                    <Table.Td>{row.method === 'bank' ? 'Банк' : 'Готівка'}</Table.Td>
                    <Table.Td>
                      <span>{row.organization ? row.organization + ' · ' : ''}{row.accountTitle}</span>
                      {showAccount && !row.accountId && <Text size="xs" c="orange">Нерозподілена оплата</Text>}
                      <Text size="xs" c="dimmed">{row.recordedBy}</Text>
                    </Table.Td>
                    <Table.Td>{row.reference}</Table.Td>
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
                          Скасувати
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
        title="Скасувати оплату замовлення?"
        size="sm"
      >
        <Stack>
          {reversing && (
            <Text size="sm">
              Скасувати оплату <b>{uah(Number(reversing.amount))}</b> від {reversing.day} ({reversing.reference})? Запис у «Касах і рахунках» також видалиться.
            </Text>
          )}
          {reverseError && <Alert color="red">{reverseError}</Alert>}
          <Group justify="end">
            <Button variant="default" disabled={busyReverse} onClick={() => setReversing(null)}>Назад</Button>
            <Button color="red" loading={busyReverse} onClick={confirmReverse}>Скасувати оплату</Button>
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
  const [id] = useState(() => crypto.randomUUID())
  const [day, setDay] = useState(todayKyiv)
  const [amount, setAmount] = useState(order.codPrepayment?.isDue ? order.codPrepayment.due.value : remaining.toFixed(2))
  const [method, setMethod] = useState(order.paymentMethod === 'pay_on_pickup' ? 'cash' : 'bank')
  const [orgId, setOrgId] = useState<string | null>(null)
  const [accountId, setAccountId] = useState<string | null>(null)
  const [reference, setReference] = useState(
    order.paymentMethod === 'bank_transfer'
      ? `Оплата IBAN за №${order.number}`
      : order.paymentMethod === 'cash_on_delivery'
        ? `${order.codPrepayment?.isDue ? 'Передоплата' : 'Післяплата'} Нова пошта №${order.number}`
        : `Оплата під час самовивозу № ${order.number}`,
  )
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')

  const accountsQuery = useApiQuery('order-payment-accounts', getOrderPaymentAccounts, { staleTime: 180_000 })
  const organizations = useMemo(() => Array.from(
    new Map((accountsQuery.data ?? []).map((a) => [a.orgId, a.organization])),
    ([value, label]) => ({ value, label }),
  ), [accountsQuery.data])
  const matchingAccounts = useMemo(
    () => (accountsQuery.data ?? []).filter((a) => a.orgId === orgId && a.kind === method),
    [accountsQuery.data, orgId, method],
  )
  const selectedAccount = useMemo(
    () => matchingAccounts.find((a) => a.id === accountId) ?? (matchingAccounts.length === 1 ? matchingAccounts[0] : null),
    [matchingAccounts, accountId],
  )

  async function onSubmit(e: FormEvent) {
    e.preventDefault()
    if (busy || !selectedAccount) return
    setBusy(true)
    setError('')
    try {
      const result = await withCsrf((headers) =>
        recordOrderManualPayment(headers, order.number, {
          id,
          day,
          amount,
          method,
          orgId: selectedAccount.orgId,
          accountId: selectedAccount.id,
          accountTitle: selectedAccount.title,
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
            <AppDateInput
              label="Дата оплати"
              required
              clearable={false}
              value={day}
              onChange={setDay}
            />
          </Group>
          <Select required searchable filter={smartOptionsFilter} label="Отримувач коштів" placeholder="Оберіть ФОП або організацію"
            data={organizations} value={orgId} onChange={(value) => { setOrgId(value); setAccountId(null) }} />
          <Select
            label="Спосіб зарахування"
            value={method}
            onChange={(v) => {
              if (!v) return
              setMethod(v)
              setAccountId(null)
            }}
            data={[
              { value: 'bank', label: 'Банківський рахунок' },
              { value: 'cash', label: 'Готівкова каса' },
            ]}
          />
          <Select
            label={method === 'bank' ? 'Рахунок із розділу «Каси й рахунки»' : 'Каса із розділу «Каси й рахунки»'}
            placeholder="Оберіть рахунок або касу"
            disabled={!orgId}
            required
            searchable
            filter={smartOptionsFilter}
            value={selectedAccount?.id ?? null}
            onChange={setAccountId}
            data={matchingAccounts.map((a) => ({
              value: a.id,
              label: `${a.title} (${a.organization})`,
            }))}
          />
          {accountsQuery.status === 'ready' && (organizations.length === 0 || (orgId && matchingAccounts.length === 0)) &&
            <Text size="sm">Додайте рахунок потрібного типу в «Касах і рахунках».</Text>}
          {accountsQuery.status === 'error' &&
            <Button variant="subtle" onClick={accountsQuery.reload}>Повторити завантаження рахунків</Button>}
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
            <Button type="submit" loading={busy} disabled={!selectedAccount}>
              Зафіксувати оплату
            </Button>
          </Group>
        </Stack>
      </form>
    </Modal>
  )
}
