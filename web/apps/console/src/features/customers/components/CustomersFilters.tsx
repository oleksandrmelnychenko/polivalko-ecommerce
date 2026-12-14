import { ActionIcon, CloseButton, Select, TextInput, Tooltip } from '@mantine/core'
import { IconFilterOff, IconSearch } from '@tabler/icons-react'
import { useCallback, type ReactNode } from 'react'
import { useDebouncedSearch } from '@/shared/lib/useDebouncedSearch'
import { FilterBar } from '@/shared/ui/FilterBar'
import { DEFAULT_SORT, isCustomerSort, sortLabel, type CustomersState } from '../lib/customersState'
import type { CustomersPatch } from '../lib/useCustomersState'

const SORT_OPTIONS = Object.entries(sortLabel).map(([value, label]) => ({ value, label }))

type CustomersFiltersProps = {
  state: CustomersState
  update: (patch: CustomersPatch) => void
  actions: ReactNode
}

export function CustomersFilters({ state, update, actions }: CustomersFiltersProps) {
  const commitQ = useCallback((value: string) => update({ q: value }), [update])
  const { text, changeText, clear, flush, cancel } = useDebouncedSearch(state.q, commitQ, 300)

  function resetAll() {
    cancel()
    update({ q: null, sort: null })
  }

  const filtered = Boolean(state.q || state.sort !== DEFAULT_SORT)

  return (
    <FilterBar
      search={
        <>
          <TextInput
            className="app-filter-wide"
            aria-label="Пошук покупців"
            placeholder="Пошук: ім’я, телефон, ел. пошта або номер замовлення…"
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
          <Select
            className="customers-filter-sort"
            aria-label="Порядок"
            data={SORT_OPTIONS}
            value={state.sort}
            allowDeselect={false}
            onChange={(value) => {
              flush()
              update({ sort: isCustomerSort(value) ? value : DEFAULT_SORT })
            }}
          />
        </>
      }
      actions={
        <>
          {filtered ? (
            <Tooltip label="Скинути">
              <ActionIcon variant="default" aria-label="Скинути" onClick={resetAll}>
                <IconFilterOff size={17} stroke={1.7} />
              </ActionIcon>
            </Tooltip>
          ) : null}
          {actions}
        </>
      }
    />
  )
}
