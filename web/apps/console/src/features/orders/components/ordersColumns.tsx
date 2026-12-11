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
import { orderHref, SORT_COLUMN } from '../lib/orderFilters'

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
        <span className="app-number">{row.phone}</span>
      </div>
    ),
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
    cell: (row) => (
      <Group gap={4} wrap="wrap">
        <OrderStatusChip status={row.status} />
        {row.hasShortage && (
          <TableChip
            tone="warning"
            value={row.shortageQuantity && row.shortageQuantity > 0 ? `Дозакупівля · ${row.shortageQuantity}` : 'Дозакупівля'}
          />
        )}
      </Group>
    ),
  },
  { id: 'paymentStatus', header: 'Оплата', cell: (row) => <PaymentStatusChip status={row.paymentStatus} /> },
  {
    id: 'delivery',
    header: 'Отримання',
    cell: (row) => {
      const label = deliveryMethodLabel[row.deliveryMethod] ?? row.deliveryMethod
      return <span className="orders-delivery" title={label}>{label}</span>
    },
  },
]
