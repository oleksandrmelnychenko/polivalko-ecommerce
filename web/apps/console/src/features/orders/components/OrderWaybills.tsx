import { Button, CopyButton } from '@mantine/core'
import { IconRefresh } from '@tabler/icons-react'
import { useRef } from 'react'
import { useApiQuery } from '@/shared/api/useApiQuery'
import { CreateWaybill } from './CreateWaybill'
import { getOrderWaybills, type ConsoleOrder } from '../api/orderDetailApi'

export function OrderWaybills({ order }: { order: ConsoleOrder }) {
  const { number } = order
  const refresh = useRef(false)
  const query = useApiQuery(`order-waybills:${number}`, () => {
    const force = refresh.current
    refresh.current = false
    return getOrderWaybills(number, force)
  })
  const result = query.data
  if (result?.status === 'not_applicable') return null
  const bills = result?.status === 'complete' ? result.waybills : undefined
  let message = ''
  if (query.isFetching) message = 'Звіряємо з кабінетом відправника…'
  else if (result?.status === 'rate_limited') message = 'Нова пошта обмежила частоту запитів. Спробуйте пізніше.'
  else if (result?.status === 'not_configured') message = 'Для перевірки потрібен ключ кабінету відправника.'
  else if (query.status === 'error' || !bills) message = 'Не вдалося перевірити реєстр Нової пошти.'
  else if (!bills.length && !order.localWaybill) message = 'ТТН у реєстрі ще немає.'

  return <div>
    <dt>ТТН Нової пошти</dt>
    <dd>
      {order.deliveryMethod === 'nova_poshta' && !bills?.length &&
        <CreateWaybill order={order} checked={!!bills && !query.isFetching} />}
      {message && <span role="status">{message}</span>}
      {bills?.map(bill => <div key={bill.number}>
        <strong>{bill.number}</strong>{' · '}<time dateTime={bill.date}>{bill.date.split('-').reverse().join('.')}</time>{' '}
        <CopyButton value={bill.number}>{({ copied, copy }) =>
          <Button variant="subtle" size="compact-xs" onClick={copy} aria-label={`Скопіювати ТТН ${bill.number}`}>
            {copied ? 'Скопійовано' : 'Скопіювати'}
          </Button>}</CopyButton>
      </div>)}
      <Button
        type="button"
        size="xs"
        color="dark"
        radius="sm"
        mt={4}
        style={{ alignSelf: 'flex-start' }}
        leftSection={<IconRefresh size={14} aria-hidden />}
        loading={query.isFetching}
        aria-busy={query.isFetching}
        onClick={() => {
          refresh.current = true
          query.reload()
        }}
      >
        Перевірити ТТН
      </Button>
    </dd>
  </div>
}
