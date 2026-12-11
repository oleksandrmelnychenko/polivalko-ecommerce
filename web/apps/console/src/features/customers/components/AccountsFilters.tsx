import { ActionIcon, CloseButton, Select, TextInput, Tooltip } from '@mantine/core'
import { IconFilterOff, IconSearch } from '@tabler/icons-react'
import { useCallback, type ReactNode } from 'react'
import { useDebouncedSearch } from '@/shared/lib/useDebouncedSearch'
import { FilterBar } from '@/shared/ui/FilterBar'
import {
  ACCOUNT_SORT_OPTIONS,
  ACCOUNT_STATUS_OPTIONS,
  DEFAULT_ACCOUNT_SORT,
  isAccountSort,
  isAccountStatus,
  type AccountsPatch,
  type AccountsState,
} from '../lib/accountsState'

type AccountsFiltersProps = {
  state: AccountsState
  update: (patch: AccountsPatch) => void
  actions: ReactNode
}

export function AccountsFilters({ state, update, actions }: AccountsFiltersProps) {
  const commitQ = useCallback((value: string) => update({ q: value }), [update])
  const { text, changeText, clear, flush, cancel } = useDebouncedSearch(state.q, commitQ, 300)

  function resetAll() {
    cancel()
    update({ q: null, status: null, sort: null })
  }

  const filtered = Boolean(state.q || state.status !== 'all' || state.sort !== DEFAULT_ACCOUNT_SORT)
  const activeCount = (state.status === 'all' ? 0 : 1) + (state.sort === DEFAULT_ACCOUNT_SORT ? 0 : 1)

  return (
    <FilterBar
      activeCount={activeCount}
      search={
        <TextInput
          className="app-filter-wide"
          label="Пошук"
          placeholder="Ім’я, ел. пошта, телефон або адреса…"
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
        label="Стан"
        data={ACCOUNT_STATUS_OPTIONS}
        value={state.status}
        allowDeselect={false}
        onChange={(value) => {
          flush()
          update({ status: isAccountStatus(value) ? value : null })
        }}
      />
      <Select
        label="Порядок"
        data={ACCOUNT_SORT_OPTIONS}
        value={state.sort}
        allowDeselect={false}
        onChange={(value) => {
          flush()
          update({ sort: isAccountSort(value) ? value : DEFAULT_ACCOUNT_SORT })
        }}
      />
    </FilterBar>
  )
}
