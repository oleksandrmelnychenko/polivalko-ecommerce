import { IconClipboardCheck, IconCreditCard, IconInbox, IconShoppingBag } from '@tabler/icons-react'
import type { OrderStatus } from '@polivalko/shared/api/types'
import { orderStatusLabel } from '@polivalko/shared/lib/labels'
import { ScreenTabs, type ScreenTab } from '@/shared/ui/ScreenTabs'
import type { OrderCounts } from '../api/ordersApi'

const primary = [
  { value: '' as const, label: 'Усі замовлення', icon: IconShoppingBag },
  { value: 'new' as const, label: 'Нові', icon: IconInbox },
  { value: 'awaitingConfirmation' as const, label: 'Очікують підтвердження', icon: IconClipboardCheck },
  { value: 'awaitingPayment' as const, label: 'Очікують оплати', icon: IconCreditCard },
]
const remaining = (Object.keys(orderStatusLabel) as OrderStatus[]).filter((value) => !primary.some((card) => card.value === value))

export function OrdersStatusTabs({ status, counts, onChange }: { status: string; counts?: OrderCounts; onChange: (status: string) => void }) {
  const countOf = (value: OrderStatus | '') => (value ? counts?.byStatus.find((entry) => entry.status === value)?.count ?? 0 : counts?.all ?? 0)

  const tabs: ScreenTab<string>[] = [
    ...primary.map(({ value, label, icon: Icon }) => ({
      value,
      label: (
        <>
          <Icon size={15} stroke={1.7} aria-hidden="true" />
          <span>{label}</span>
        </>
      ),
      count: counts ? countOf(value) : null,
      hot: value === 'new' || value === 'awaitingConfirmation',
    })),
    ...remaining.map((value) => ({
      value,
      label: orderStatusLabel[value],
      count: counts ? countOf(value) : null,
    })),
  ]

  return (
    <ScreenTabs<string>
      label="Статус замовлення"
      variant="pills"
      wrap
      tabs={tabs}
      value={status}
      onChange={onChange}
    />
  )
}
