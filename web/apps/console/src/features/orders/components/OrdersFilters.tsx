import { ActionIcon, CloseButton, Select, TextInput, Tooltip } from '@mantine/core'
import { IconFilterOff, IconSearch } from '@tabler/icons-react'
import { useCallback, useMemo, type ReactNode } from 'react'
import type { OrderStatus } from '@polivalko/shared/api/types'
import { deliveryMethodLabel, orderStatusLabel, paymentStatusLabel } from '@polivalko/shared/lib/labels'
import { useDebouncedSearch } from '@/shared/lib/useDebouncedSearch'
import { DateRangeFilter } from '@/shared/ui/DateRangeFilter'
import { FilterBar } from '@/shared/ui/FilterBar'
import type { OrderCounts } from '../api/ordersApi'
import type { OrdersState } from '../lib/orderFilters'
import type { OrdersPatch } from '../lib/useOrdersState'

const PAYMENT_OPTIONS = Object.entries(paymentStatusLabel).map(([value, label]) => ({ value, label }))
const DELIVERY_OPTIONS = Object.entries(deliveryMethodLabel).map(([value, label]) => ({ value, label }))

const PRIMARY_STATUSES = [
  { value: '' as const, label: 'Усі замовлення' },
  { value: 'new' as const, label: 'Нові' },
  { value: 'awaitingConfirmation' as const, label: 'Очікують підтвердження' },
  { value: 'awaitingPayment' as const, label: 'Очікують оплати' },
]
const REMAINING_STATUSES = (Object.keys(orderStatusLabel) as OrderStatus[]).filter(
  (value) => !PRIMARY_STATUSES.some((item) => item.value === value),
)
const ALL_STATUSES: Array<{ value: OrderStatus | ''; label: string }> = [
  ...PRIMARY_STATUSES,
  ...REMAINING_STATUSES.map((value) => ({ value, label: orderStatusLabel[value] })),
]

type OrdersFiltersProps = {
  state: OrdersState
  counts?: OrderCounts
  filtered: boolean
  update: (patch: OrdersPatch) => void
  reset: () => void
  actions: ReactNode
}

export function OrdersFilters({ state, counts, filtered, update, reset, actions }: OrdersFiltersProps) {
  const commitQ = useCallback((value: string) => update({ q: value }), [update])
  const { text, changeText, clear, flush, cancel } = useDebouncedSearch(state.q, commitQ, 300)

  const statusCounts = useMemo(() => {
    const map = new Map<string, number>()
    if (!counts) return map
    map.set('', counts.all)
    for (const entry of counts.byStatus) map.set(entry.status, entry.count)
    return map
  }, [counts])

  const statusOptions = useMemo(
    () =>
      ALL_STATUSES.map(({ value, label }) => {
        const count = counts ? (statusCounts.get(value) ?? 0) : null
        return {
          value,
          label: count !== null ? `${label} (${count})` : label,
        }
      }),
    [counts, statusCounts],
  )

  function updateWithSearch(patch: OrdersPatch) {
    flush()
    update(patch)
  }

  function resetAll() {
    cancel()
    reset()
  }

  const extraCount = [state.paymentStatus, state.delivery, state.from || state.to].filter(Boolean).length

  return (
    <FilterBar
      activeCount={extraCount}
      inlineMinWidth={830}
      search={
        <>
          <Select
            className="orders-status-select"
            aria-label="Статус замовлення"
            allowDeselect={false}
            data={statusOptions}
            value={state.status}
            onChange={(value) => updateWithSearch({ status: value ?? '' })}
            renderOption={({ option }) => {
              const base = ALL_STATUSES.find((item) => item.value === option.value)
              const count = counts ? (statusCounts.get(option.value) ?? 0) : null
              return (
                <div className="orders-status-option">
                  <span>{base?.label ?? option.label}</span>
                  {count !== null ? <span className="orders-status-option-count">{count}</span> : null}
                </div>
              )
            }}
          />
          <TextInput
            className="app-filter-wide"
            aria-label="Пошук замовлень"
            placeholder="Номер, телефон, ім’я, ТТН або товар…"
            value={text}
            leftSection={<IconSearch size={16} stroke={1.7} />}
            rightSection={text ? <CloseButton size="sm" aria-label="Очистити пошук" onClick={clear} /> : null}
            autoComplete="off"
            spellCheck={false}
            onChange={(event) => changeText(event.currentTarget.value)}
            onKeyDown={(event) => {
              if (event.key === 'Enter') flush()
            }}
          />
        </>
      }
      actions={
        <>
          {filtered ? (
            <Tooltip label="Скинути фільтри">
              <ActionIcon variant="default" aria-label="Скинути фільтри" onClick={resetAll}>
                <IconFilterOff size={17} stroke={1.7} />
              </ActionIcon>
            </Tooltip>
          ) : null}
          {actions}
        </>
      }
    >
      <Select
        className="orders-filter-select"
        aria-label="Оплата"
        placeholder="Оплата"
        data={PAYMENT_OPTIONS}
        value={state.paymentStatus || null}
        clearable
        comboboxProps={{ withinPortal: false }}
        onChange={(value) => updateWithSearch({ paymentStatus: value })}
      />
      <Select
        className="orders-filter-select"
        aria-label="Отримання"
        placeholder="Отримання"
        data={DELIVERY_OPTIONS}
        value={state.delivery || null}
        clearable
        comboboxProps={{ withinPortal: false }}
        onChange={(value) => updateWithSearch({ delivery: value })}
      />
      <DateRangeFilter
        hideLabel
        className="orders-filter-range"
        from={state.from}
        to={state.to}
        onChange={(range) => updateWithSearch(range)}
      />
    </FilterBar>
  )
}
