import { ActionIcon, CloseButton, Select, Switch, TextInput, Tooltip } from '@mantine/core'
import { IconFilterOff, IconSearch } from '@tabler/icons-react'
import { useCallback, type ReactNode } from 'react'
import { deliveryMethodLabel, paymentStatusLabel } from '@polivalko/shared/lib/labels'
import { useDebouncedSearch } from '@/shared/lib/useDebouncedSearch'
import { DateRangeFilter } from '@/shared/ui/DateRangeFilter'
import { FilterBar } from '@/shared/ui/FilterBar'
import type { OrdersState } from '../lib/orderFilters'
import type { OrdersPatch } from '../lib/useOrdersState'

const PAYMENT_OPTIONS = Object.entries(paymentStatusLabel).map(([value, label]) => ({ value, label }))
const DELIVERY_OPTIONS = Object.entries(deliveryMethodLabel).map(([value, label]) => ({ value, label }))

type OrdersFiltersProps = {
  state: OrdersState
  filtered: boolean
  update: (patch: OrdersPatch) => void
  reset: () => void
  actions: ReactNode
}

export function OrdersFilters({ state, filtered, update, reset, actions }: OrdersFiltersProps) {
  const commitQ = useCallback((value: string) => update({ q: value }), [update])
  const { text, changeText, clear, flush, cancel } = useDebouncedSearch(state.q, commitQ, 300)

  function updateWithSearch(patch: OrdersPatch) {
    flush()
    update(patch)
  }

  function resetAll() {
    cancel()
    reset()
  }

  const activeCount = [state.paymentStatus, state.delivery, state.from, state.to, state.shortage].filter(Boolean).length

  return (
    <FilterBar
      activeCount={activeCount}
      search={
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
        label="Оплата"
        placeholder="Будь-яка"
        data={PAYMENT_OPTIONS}
        value={state.paymentStatus || null}
        clearable
        onChange={(value) => updateWithSearch({ paymentStatus: value })}
      />
      <Select
        label="Отримання"
        placeholder="Будь-яке"
        data={DELIVERY_OPTIONS}
        value={state.delivery || null}
        clearable
        onChange={(value) => updateWithSearch({ delivery: value })}
      />
      <DateRangeFilter className="app-filter-range" from={state.from} to={state.to} onChange={(range) => updateWithSearch(range)} />
      <Switch
        pt={22}
        size="xs"
        label="Потребують дозабору"
        checked={state.shortage === 'true'}
        onChange={(e) => updateWithSearch({ shortage: e.currentTarget.checked ? 'true' : null })}
      />
    </FilterBar>
  )
}
