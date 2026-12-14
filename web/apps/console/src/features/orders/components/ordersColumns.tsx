import { Group } from '@mantine/core'
import { Link, useLocation } from 'react-router-dom'
import { IconShoppingBag } from '@tabler/icons-react'
import { formatDateTime } from '@polivalko/shared/lib/format'
import { deliveryMethodLabel } from '@polivalko/shared/lib/labels'
import { CopyText } from '@/shared/ui/CopyText'
import type { DataTableColumn } from '@/shared/ui/data-table/types'
import { Money, NumberValue } from '@/shared/ui/Money'
import { OrderStatusChip, PaymentStatusChip } from '@/shared/ui/StatusChip'
import { TableChip } from '@/shared/ui/TableChip'
import type { OrderRow } from '../api/ordersApi'
import { orderHref, SORT_COLUMN, type OrderSort } from '../lib/orderFilters'
import { useOrdersState } from '../lib/useOrdersState'

function OrderRowLink({ number }: { number: string }) {
  const location = useLocation()
  return (
    <Link
      to={orderHref(number)}
      state={{ backTo: `/sales/orders${location.search}` }}
      aria-label={`Відкрити замовлення ${number}`}
    >
      <IconShoppingBag size={15} stroke={1.7} aria-hidden="true" />
    </Link>
  )
}

function OrderPayment({ row }: { row: OrderRow }) {
  return row.awaitingPrepayment
    ? <TableChip tone="warning" value="Очікує передоплати" />
    : <PaymentStatusChip status={row.paymentStatus} />
}

function OrderStatuses({ row }: { row: OrderRow }) {
  return (
    <Group gap={4} wrap="wrap">
      <OrderStatusChip status={row.status} />
      {row.invoicePending && <TableChip tone="warning" value="Надіслати рахунок" />}
      {row.hasShortage && (
        <TableChip
          tone="warning"
          value={row.shortageQuantity && row.shortageQuantity > 0 ? `Дозакупівля · ${row.shortageQuantity}` : 'Дозакупівля'}
        />
      )}
    </Group>
  )
}

const sortLabels: Record<OrderSort, string> = {
  newest: 'Спочатку нові',
  oldest: 'Спочатку старі',
  totalDesc: 'Сума від більшої',
  totalAsc: 'Сума від меншої',
  number_asc: 'Номер за зростанням',
  number_desc: 'Номер за спаданням',
  customer_asc: 'Покупець А–Я',
  customer_desc: 'Покупець Я–А',
}

function MobileOrderSort() {
  const { state, update } = useOrdersState()
  return (
    <select className="orders-mobile-sort" aria-label="Сортування замовлень" value={state.sort}
      onChange={(event) => update({ sort: event.currentTarget.value })}>
      {Object.entries(sortLabels).map(([value, label]) => <option key={value} value={value}>{label}</option>)}
    </select>
  )
}

export const mobileOrdersColumns: DataTableColumn<OrderRow>[] = [
  {
    id: 'order',
    header: <MobileOrderSort />,
    fill: true,
    enableSorting: false,
    cell: (row) => (
      <div className="orders-mobile">
        <div className="orders-mobile-head">
          <span className="orders-number app-cell-code">
            <OrderRowLink number={row.number} />
            <CopyText value={row.number} />
          </span>
          <time className="orders-date" dateTime={row.createdAt}>{formatDateTime(row.createdAt)}</time>
        </div>
        <strong>{row.customerName}</strong>
        <span className="app-number">{row.phone}</span>
        <div className="orders-mobile-total">
          <Money value={row.total} />
          <span className="orders-total-count"><NumberValue value={row.itemsCount} /> поз.</span>
        </div>
        <Group gap={4}>
          <OrderStatuses row={row} />
          <OrderPayment row={row} />
        </Group>
        <span>{deliveryMethodLabel[row.deliveryMethod] ?? row.deliveryMethod}</span>
      </div>
    ),
  },
]

export const ordersColumns: DataTableColumn<OrderRow>[] = [
  {
    id: SORT_COLUMN.number,
    header: 'Номер',
    accessor: (row) => row.number,
    enableSorting: true,
    sortDescFirst: true,
    // A click on the number copies it; the bag icon and the rest of the row open the order.
    cell: (row) => (
      <span className="orders-number app-cell-code">
        <OrderRowLink number={row.number} />
        <CopyText value={row.number} />
      </span>
    ),
  },
  {
    id: SORT_COLUMN.date,
    header: 'Дата',
    accessor: (row) => row.createdAt,
    enableSorting: true,
    sortDescFirst: true,
    cell: (row) => <time className="orders-date" dateTime={row.createdAt}>{formatDateTime(row.createdAt)}</time>,
  },
  {
    id: SORT_COLUMN.customer,
    header: 'Покупець',
    accessor: (row) => row.customerName,
    enableSorting: true,
    cell: (row) => (
      <div className="orders-customer">
        <span className="app-cell-title" title={row.customerName}>{row.customerName}</span>
      </div>
    ),
  },
  {
    id: 'phone',
    header: 'Телефон',
    cell: (row) => <span className="app-number" style={{ whiteSpace: 'nowrap' }}>{row.phone || '—'}</span>,
  },
  {
    id: SORT_COLUMN.total,
    header: 'Сума',
    accessor: (row) => Number(row.total.value),
    enableSorting: true,
    sortDescFirst: true,
    align: 'right',
    numeric: true,
    cell: (row) => (
      <div className="orders-total">
        <Money value={row.total} />
        <span className="orders-total-count"><NumberValue value={row.itemsCount} /> поз.</span>
      </div>
    ),
  },
  {
    id: 'status',
    header: 'Статус',
    cell: (row) => <OrderStatuses row={row} />,
  },
  { id: 'paymentStatus', header: 'Оплата', cell: (row) => <OrderPayment row={row} /> },
  {
    id: 'delivery',
    header: 'Отримання',
    cell: (row) => {
      const label = deliveryMethodLabel[row.deliveryMethod] ?? row.deliveryMethod
      return <span className="orders-delivery" title={label}>{label}</span>
    },
  },
]
