import type { StaffRole } from '@/shared/auth/permissionsApi'
import type { DataTableColumn } from '@/shared/ui/data-table/types'
import { TableChip } from '@/shared/ui/TableChip'
import type { StaffUser } from '../api/staffApi'
import { StaffAvatar } from './StaffAvatar'

type ColumnOptions = {
  isSelf: (user: StaffUser) => boolean
  rolesById: ReadonlyMap<string, StaffRole>
}

export function staffColumns({ isSelf, rolesById }: ColumnOptions): DataTableColumn<StaffUser>[] {
  return [
    {
      id: 'name',
      header: 'Працівник',
      accessor: (row) => row.displayName,
      enableSorting: true,
      width: 164,
      minWidth: 150,
      fill: true,
      cell: (row) => {
        const login = row.userName || row.email
        const sub = row.email && row.email.toLowerCase() !== login.toLowerCase() ? `${login} · ${row.email}` : login
        return (
          <span className="app-split-name-cell">
            <StaffAvatar name={row.displayName} size="sm" locked={row.lockedOut} />
            <span className="staff-person">
              <span className="app-split-item-name">
                {row.displayName}
                {isSelf(row) ? <span className="staff-self"> (ви)</span> : null}
              </span>
              <span className="staff-person-email">{sub}</span>
            </span>
          </span>
        )
      },
    },
    {
      id: 'role',
      header: 'Роль',
      accessor: (row) => row.roleName,
      enableSorting: true,
      width: 120,
      cell: (row) => <TableChip tone={rolesById.get(row.roleId)?.isSuperuser ? 'document' : 'neutral'} value={row.roleName} />,
    },
    {
      id: 'access',
      header: 'Доступ',
      accessor: (row) => (row.lockedOut ? 1 : 0),
      enableSorting: true,
      width: 112,
      cell: (row) => (row.lockedOut ? <TableChip dot tone="danger" value="Заблоковано" /> : <TableChip dot tone="success" value="Активний" />),
    },
    {
      id: 'twoFactor',
      header: <span title="Двофакторна перевірка">Захист</span>,
      accessor: (row) => (row.twoFactorEnabled ? 1 : 0),
      enableSorting: true,
      width: 92,
      cell: (row) => (row.twoFactorEnabled ? <TableChip tone="success" value="Увімкнено" /> : <span className="app-split-item-meta is-off">вимкнено</span>),
    },
  ]
}
