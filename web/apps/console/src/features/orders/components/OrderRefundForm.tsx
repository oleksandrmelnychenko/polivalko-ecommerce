import { ProductMeta } from '@/shared/ui/ProductCode'
import { Alert, Button, Checkbox, Select, Text, Textarea } from '@mantine/core'
import { IconAlertTriangle, IconInfoCircle, IconMinus, IconPlus, IconReceiptRefund } from '@tabler/icons-react'
import { formatMoney } from '@polivalko/shared/lib/format'
import { usePermissions } from '@/features/auth'
import { useApiQuery } from '@/shared/api/useApiQuery'
import { PermissionKeys } from '@/shared/auth/permissionKeys'
import { groupMoneyAccountOptions } from '@/shared/lib/moneyAccounts'
import { smartOptionsFilter } from '@/shared/lib/smartSelect'
import { AppDateInput } from '@/shared/ui/AppDateInput'
import { getOrderPaymentAccounts, type ConsoleOrder } from '../api/orderDetailApi'
import type { OrderRefundState } from '../lib/useRefund'

const uah = (value: number) => formatMoney({ value: value.toFixed(2), currency: 'UAH' })

export function OrderRefundForm({ order, refund, onCancel }: { order: ConsoleOrder; refund: OrderRefundState; onCancel: () => void }) {
  const { can } = usePermissions()
  const { quantities, setQuantity, reason, setReason, returnToStock, setReturnToStock, cancelOrderOnSuccess, setCancelOrderOnSuccess, isFullOrderRefund, accountId, setAccountId, busy, error, refundable, amount, canSubmit, submit } = refund
  const canAutoCancel = isFullOrderRefund && can(PermissionKeys.Orders.ChangeStatus)
  const locked = busy || refund.awaitingConfirmation
  const method = refund.awaitingConfirmation ? (accountId ? 'manual' : 'provider') : order.refundMethod
  const accountsQuery = useApiQuery('order-payment-accounts', getOrderPaymentAccounts, { enabled: method === 'manual', staleTime: 180_000 })
  const activeAccounts = accountsQuery.data ?? []
  const accountOptions = groupMoneyAccountOptions(
    activeAccounts.map((a) => ({ ...a, currency: 'UAH', isArchived: false })),
    { showOrg: true },
  )
  if (refund.awaitingConfirmation && accountId && !activeAccounts.some((a) => a.id === accountId)) {
    accountOptions.push({ group: 'Інше', items: [{ value: accountId, label: `Рахунок ${accountId}` }] })
  }
  const lines = order.items.filter((item) => refund.awaitingConfirmation ? quantities[item.productId] > 0 : refundable.has(item.productId))
  const allPicked = lines.every((item) => (quantities[item.productId] ?? 0) === refundable.get(item.productId))

  function pickAll() {
    for (const item of lines) setQuantity(item.productId, allPicked ? 0 : (refundable.get(item.productId) ?? 0))
  }

  return (
    <form className="order-refund-form" onSubmit={(event) => void submit(event)} noValidate>
      <p className="order-refund-hint">
        <IconInfoCircle size={16} stroke={1.8} aria-hidden="true" />
        {method === 'provider'
          ? 'Платіжна система поверне кошти на картку покупця. Чек повернення сайт видасть автоматично.'
          : 'Повернення готівкою чи переказом поза сайтом. Сайт зафіксує його й видасть чек повернення, якщо продаж фіскалізував сайт.'}
      </p>

      <div className="order-refund-pick">
        <div className="order-refund-pick-head">
          <span>Що повертаємо</span>
          <Button variant="subtle" size="compact-xs" onClick={pickAll} disabled={locked}>
            {allPicked ? 'Очистити' : 'Усі товари'}
          </Button>
        </div>
        <ul>
          {lines.map((item) => {
            const max = refundable.get(item.productId) ?? 0
            const qty = quantities[item.productId] ?? 0
            const price = Number(item.unitPrice.value)
            return (
              <li key={item.productId} data-picked={qty > 0 || undefined}>
                <span className="order-refund-pick-text">
                  <span className="order-refund-pick-name">{item.name}</span>
                  <ProductMeta id={item.productId} sku={item.sku} />
                  <span className="order-refund-pick-sub">
                    <span className="money">{formatMoney(item.unitPrice)}</span> за шт. · {refund.awaitingConfirmation ? `у запиті ${qty}` : `можна до ${max}`} шт.
                  </span>
                </span>
                <span className="order-qty" role="group" aria-label={`Скільки повернути: ${item.name}`}>
                  <button type="button" aria-label="Менше" disabled={locked || qty <= 0} onClick={() => setQuantity(item.productId, qty - 1)}>
                    <IconMinus size={14} stroke={2} />
                  </button>
                  <input
                    inputMode="numeric"
                    aria-label={`Кількість: ${item.name}`}
                    value={qty}
                    disabled={locked}
                    onFocus={(event) => event.currentTarget.select()}
                    onChange={(event) => setQuantity(item.productId, Number(event.currentTarget.value.replace(/\D/g, '')))}
                  />
                  <button type="button" aria-label="Більше" disabled={locked || qty >= max} onClick={() => setQuantity(item.productId, qty + 1)}>
                    <IconPlus size={14} stroke={2} />
                  </button>
                </span>
                <span className="order-refund-pick-sum money">{uah(qty * price)}</span>
              </li>
            )
          })}
        </ul>
      </div>

      <Textarea
        label="Причина повернення"
        placeholder="Наприклад: товар прийшов пошкодженим"
        value={reason}
        maxLength={500}
        required
        autosize
        minRows={2}
        maxRows={5}
        disabled={locked}
        onChange={(event) => setReason(event.currentTarget.value)}
      />

      {order.status === 'shipped' || order.status === 'completed' ? (
        <Checkbox
          label="Повернути товар на склад"
          description={
            method === 'provider'
              ? 'Відновить залишок повернених позицій на складі та вітрині після підтвердження повернення платіжною системою.'
              : 'Відновить залишок повернених позицій на складі та вітрині.'
          }
          checked={returnToStock}
          disabled={locked}
          onChange={(event) => setReturnToStock(event.currentTarget.checked)}
        />
      ) : (
        <Text size="xs" c="dimmed">
          {method === 'provider'
            ? 'Товар ще не відвантажено: резерв за поверненими позиціями зніметься автоматично після підтвердження повернення платіжною системою.'
            : 'Товар ще не відвантажено: резерв за поверненими позиціями зніметься автоматично.'}
        </Text>
      )}

      {canAutoCancel ? (
        <Checkbox
          label="Скасувати замовлення після повного повернення"
          description={
            method === 'provider'
              ? 'Замовлення перейде в статус «Скасоване» автоматично після підтвердження повернення платіжною системою.'
              : 'Замовлення одразу перейде в статус «Скасоване».'
          }
          checked={cancelOrderOnSuccess}
          disabled={locked}
          onChange={(event) => setCancelOrderOnSuccess(event.currentTarget.checked)}
        />
      ) : null}

      {method === 'manual' && (
        <AppDateInput label="Дата виплати" required clearable={false} disabled={locked} value={refund.paymentDay}
          onChange={refund.setPaymentDay} />
      )}
      {method === 'manual' && (
        <Select
          label="Списати повернення з каси або рахунку"
          placeholder="Оберіть активну касу або рахунок"
          required
          searchable
          filter={smartOptionsFilter}
          disabled={locked}
          value={accountId}
          onChange={setAccountId}
          data={accountOptions}
        />
      )}
      {method === 'manual' && accountsQuery.status === 'ready' && activeAccounts.length === 0 &&
        <Text size="sm">Додайте активний рахунок у розділі «Каси й рахунки».</Text>}
      {method === 'manual' && accountsQuery.status === 'error' &&
        <Button variant="subtle" onClick={accountsQuery.reload}>Повторити завантаження рахунків</Button>}
      {order.refundLimit && <Text size="sm">Доступно до повернення · {formatMoney(order.refundLimit)}</Text>}

      {error ? (
        <Alert color="red" variant="light" icon={<IconAlertTriangle size={16} />} role="alert">
          {error}
        </Alert>
      ) : null}

      <div className="order-refund-actions">
        <span className="order-refund-total">
          До повернення <strong className="money">{uah(amount)}</strong>
        </span>
        <Button variant="default" onClick={onCancel} disabled={locked}>
          Скасувати
        </Button>
        <Button type="submit" leftSection={<IconReceiptRefund size={16} stroke={1.8} />} disabled={!canSubmit} loading={busy}>
          {refund.reviewExpired ? 'Звірити замовлення' : refund.awaitingConfirmation ? 'Повторити запит' : 'Повернути'}
        </Button>
      </div>
    </form>
  )
}
