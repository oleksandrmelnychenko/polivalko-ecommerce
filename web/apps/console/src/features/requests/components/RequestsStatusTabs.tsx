import { IconChecklist, IconClipboardList, IconClock, IconInbox } from '@tabler/icons-react'
import { ScreenTabs } from '@/shared/ui/ScreenTabs'
import type { RequestCounts, RequestStatus } from '../api/requestsApi'

const filters = [
  { value: '' as const, label: 'Усі заявки', icon: IconClipboardList },
  { value: 'new' as const, label: 'Нові', icon: IconInbox },
  { value: 'inProgress' as const, label: 'У роботі', icon: IconClock },
  { value: 'done' as const, label: 'Виконані', icon: IconChecklist },
]

export function RequestsStatusTabs({ status, counts, onChange }: { status: RequestStatus | ''; counts?: RequestCounts; onChange: (value: RequestStatus | '') => void }) {
  return (
    <ScreenTabs<RequestStatus | ''>
      label="Статус заявки"
      variant="pills"
      value={status}
      onChange={onChange}
      tabs={filters.map(({ value, label, icon: Icon }) => {
        const count = value ? counts?.byStatus[value] : counts?.all
        return {
          value,
          label: (
            <>
              <Icon size={15} stroke={1.7} aria-hidden="true" />
              <span>{label}</span>
            </>
          ),
          count: count === undefined ? null : count,
          hot: value === 'new',
        }
      })}
    />
  )
}
