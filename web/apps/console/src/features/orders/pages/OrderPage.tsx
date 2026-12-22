import { ActionIcon, Button, Tooltip } from '@mantine/core'
import { IconArrowLeft, IconPhone, IconPrinter, IconReceipt } from '@tabler/icons-react'
import { Link, useLocation, useParams } from 'react-router-dom'
import { usePermissions } from '@/features/auth'
import { useApiQuery } from '@/shared/api/useApiQuery'
import { PermissionKeys } from '@/shared/auth/permissionKeys'
import { PageHeader } from '@/shared/ui/PageHeader'
import { PageState } from '@/shared/ui/PageState'
import { getOrder } from '../api/orderDetailApi'
import { OrderAccountingCard } from '../components/OrderAccountingCard'
import { OrderBuyerCard } from '../components/OrderBuyerCard'
import { OrderHero } from '../components/OrderHero'
import { OrderHistoryCard } from '../components/OrderHistoryCard'
import { OrderItemsCard } from '../components/OrderItemsCard'
import { OrderNoteCard } from '../components/OrderNoteCard'
import { OrderOthersCard } from '../components/OrderOthersCard'
import { OrderPaymentsCard } from '../components/OrderPaymentsCard'
import { OrderReceiptsCard } from '../components/OrderReceiptsCard'
import { OrderRefundsCard } from '../components/OrderRefundsCard'
import { OrderStatusPanel } from '../components/OrderStatusPanel'
import { usePrintedAt } from '../lib/orderDetail'
import { useOrderStatusChange } from '../lib/useOrderStatusChange'
import './order.css'
import './order-print.css'

export function OrderPage() {
  const { number = '' } = useParams()
  return <OrderDetail key={number} number={number} />
}

function OrderDetail({ number }: { number: string }) {
  const location = useLocation()
  const rawBackTo = (location.state as { backTo?: unknown } | null)?.backTo
  const backTo =
    typeof rawBackTo === 'string' && (rawBackTo === '/sales/orders' || rawBackTo.startsWith('/sales/orders?'))
      ? rawBackTo
      : '/sales/orders'
  const order = useApiQuery(`order:${number}`, () => getOrder(number))
  const status = useOrderStatusChange(number, order.setData)
  const printedAt = usePrintedAt()
  const { can } = usePermissions()
  const data = order.data
  const canHandOffToPos = Boolean(
    data
      && can(PermissionKeys.Accounting.View)
      && can(PermissionKeys.Accounting.Edit)
      && can(PermissionKeys.Accounting.Post)
      && (can(PermissionKeys.Accounting.Pay) || can(PermissionKeys.Accounting.PosSales))
      && data.deliveryMethod === 'pickup'
      && data.status !== 'completed'
      && data.status !== 'cancelled'
      && data.status !== 'shipped'
      && data.status !== 'paid'
      && (data.paymentStatus === 'notRequired' || data.paymentStatus === 'pending' || data.paymentStatus === 'failed'),
  )

  const header = (
    <PageHeader
      title={`Замовлення ${number}`}
      heading={
        <div className="console-detail-heading">
          <Tooltip label="Назад до замовлень" openDelay={300}>
            <ActionIcon component={Link} to={backTo} variant="subtle" color="gray" radius="xl" size="sm" aria-label="Назад до замовлень">
              <IconArrowLeft size={16} stroke={1.8} />
            </ActionIcon>
          </Tooltip>
          <h1>Замовлення {number}</h1>
        </div>
      }
      actions={
        data ? (
          <>
            {canHandOffToPos ? (
              <Button
                component={Link}
                to={`/sales/pos?orderId=${encodeURIComponent(data.number)}`}
                leftSection={<IconReceipt size={16} stroke={1.8} />}
              >
                Видати через касу
              </Button>
            ) : null}
            <Button component="a" href={`tel:${data.phone}`} variant="default" leftSection={<IconPhone size={16} stroke={1.8} />}>
              Подзвонити
            </Button>
            <Button variant="default" leftSection={<IconPrinter size={16} stroke={1.8} />} onClick={() => window.print()}>
              Друк
            </Button>
          </>
        ) : null
      }
    />
  )

  if (!data) {
    return (
      <>
        {header}
        {order.status === 'loading' ? (
          <PageState kind="loading" />
        ) : (
          <PageState
            kind={order.status === 'forbidden' ? 'forbidden' : 'error'}
            title={order.problem?.title}
            description={order.problem?.detail ?? 'Спробуйте ще раз. Якщо помилка повториться, повідомте розробника.'}
            onRetry={order.status === 'forbidden' ? undefined : order.reload}
          />
        )}
      </>
    )
  }

  const version = `${data.paymentStatus}-${data.refunds.length}-${data.status}`

  return (
    <div className="order-page">
      {header}
      <OrderHero order={data} printedAt={printedAt} />
      <div className="order-layout">
        <div className="order-col">
          <OrderItemsCard order={data} onChange={order.setData} />
          <OrderHistoryCard order={data} />
          <OrderRefundsCard order={data} onChange={order.setData} />
          <OrderPaymentsCard order={data} version={version} onOrderChange={order.setData} />
          <OrderReceiptsCard number={data.number} version={version} />
        </div>
        <div className="order-col order-col-side">
          {can(PermissionKeys.Orders.ChangeStatus) ? <OrderStatusPanel order={data} status={status} onOrderChange={order.setData} /> : null}
          <OrderNoteCard order={data} onSaved={order.setData} />
          <OrderBuyerCard order={data} />
          <OrderOthersCard phone={data.phone} current={data.number} />
          <OrderAccountingCard order={data} />
        </div>
      </div>
    </div>
  )
}
