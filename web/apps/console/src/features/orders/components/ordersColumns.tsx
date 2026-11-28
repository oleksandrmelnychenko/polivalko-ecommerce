import { Link } from 'react-router-dom'
import { IconShoppingBag } from '@tabler/icons-react'
import { formatDateTime } from '@polivalko/shared/lib/format'
import { deliveryMethodLabel } from '@polivalko/shared/lib/labels'
import { CopyText } from '@/shared/ui/CopyText'
import type { DataTableColumn } from '@/shared/ui/data-table/types'
import { Money, NumberValue } from '@/shared/ui/Money'
import { OrderStatusChip, PaymentStatusChip } from '@/shared/ui/StatusChip'
import type { OrderRow } from '../api/ordersApi'
import { orderHref, SORT_COLUMN } from '../lib/orderFilters'

export const ordersColumns: DataTableColumn<OrderRow>[] = [
  {
    id: 'number',
    header: 'Номер',
    width: 118,
    // A click on the number copies it; the bag icon and the rest of the row open the order.
    cell: (row) => (
      <span className="orders-number app-cell-code">
        <Link to={orderHref(row.number)} aria-label={`Відкрити замовлення ${row.number}`}>
          <IconShoppingBag size={15} stroke={1.7} aria-hidden="true" />
        </Link>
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
    width: 118,
    cell: (row) => <span className="app-number">{formatDateTime(row.createdAt)}</span>,
  },
  {
    id: 'customer',
    header: 'Покупець',
    fill: true,
    width: 132,
    minWidth: 120,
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
    width: 98,
    cell: (row) => (
      <div className="orders-total">
        <Money value={row.total} />
        <span className="orders-total-count"><NumberValue value={row.itemsCount} /> поз.</span>
      </div>
    ),
  },
  { id: 'status', header: 'Статус', width: 128, cell: (row) => <OrderStatusChip status={row.status} /> },
  { id: 'paymentStatus', header: 'Оплата', width: 134, cell: (row) => <PaymentStatusChip status={row.paymentStatus} /> },
  {
    id: 'delivery',
    header: 'Отримання',
    width: 96,
    cell: (row) => {
      const label = deliveryMethodLabel[row.deliveryMethod] ?? row.deliveryMethod
      return <span className="orders-delivery" title={label}>{label}</span>
    },
  },
]
