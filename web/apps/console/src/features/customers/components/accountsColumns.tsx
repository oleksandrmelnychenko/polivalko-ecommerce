import { shortWhen } from '@/shared/lib/when'
import type { DataTableColumn } from '@/shared/ui/data-table/types'
import { NumberValue } from '@/shared/ui/Money'
import { SplitAvatar } from '@/shared/ui/split/SplitAvatar'
import { TableChip } from '@/shared/ui/TableChip'
import type { AccountRow } from '../api/accountsApi'

function AccountState({ row }: { row: AccountRow }) {
  if (row.lockedOut) return <TableChip dot tone="danger" value="Вхід заблоковано" />
  return row.emailConfirmed ? <TableChip dot tone="success" value="Пошта підтверджена" /> : <TableChip dot tone="warning" value="Пошта не підтверджена" />
}

export function accountsColumns(select: (row: AccountRow) => void, compact: boolean, showTotals: boolean): DataTableColumn<AccountRow>[] {
  const columns: DataTableColumn<AccountRow>[] = [
    {
      id: 'account',
      header: 'Покупець',
      accessor: (row) => row.name || row.email,
      enableSorting: true,
      fill: true,
      width: compact ? 145 : 210,
      minWidth: compact ? 125 : 160,
      cell: (row) => (
        <button type="button" className="customer-trigger" aria-haspopup="dialog" onClick={() => select(row)}>
          <SplitAvatar name={row.name || row.email} size="sm" muted={row.lockedOut} />
          <span className="app-split-row-text">
            <span className="app-split-item-name">{row.name || 'Без імені'}</span>
            {compact && <span className="app-split-row-sub">{row.email}</span>}
          </span>
        </button>
      ),
    },
    {
      id: 'email',
      header: 'Email',
      fill: true,
      width: 300,
      minWidth: 220,
      accessor: (row) => row.email,
      enableSorting: true,
      cell: (row) => <span className="app-split-item-meta">{row.email || '—'}</span>,
    },
    {
      id: 'state',
      header: 'Стан',
      width: compact ? 124 : 190,
      cell: (row) => <AccountState row={row} />,
    },
    {
      id: 'ordersCount',
      header: 'Замовлень',
      align: 'right',
      numeric: true,
      width: 110,
      cell: (row) => row.ordersCount == null ? null : <NumberValue value={row.ordersCount} />,
    },
    {
      id: 'createdAt',
      header: 'Зареєстровано',
      accessor: (row) => row.createdAt,
      enableSorting: true,
      sortDescFirst: true,
      width: 195,
      cell: (row) => <span className="app-split-item-meta">{shortWhen(row.createdAt)}</span>,
    },
  ]
  return compact ? columns.filter((column) => column.id === 'account' || column.id === 'state') : columns.filter(column => showTotals || column.id !== 'ordersCount')
}
