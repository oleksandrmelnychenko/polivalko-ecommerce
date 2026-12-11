import { ActionIcon, CloseButton, Select, TextInput, Tooltip } from '@mantine/core'
import { IconFilterOff, IconSearch } from '@tabler/icons-react'
import { useCallback, type ReactNode } from 'react'
import type { StaffRole } from '@/shared/auth/permissionsApi'
import { smartOptionsFilter } from '@/shared/lib/smartSelect'
import { useDebouncedSearch } from '@/shared/lib/useDebouncedSearch'
import { FilterBar } from '@/shared/ui/FilterBar'
import { sortRoles } from '../lib/roleText'
import type { StaffFilters as Filters } from '../lib/useStaffFilters'

const ACCESS_OPTIONS = [
  { value: 'active', label: 'Активні' },
  { value: 'locked', label: 'Заблоковані' },
]

type StaffFiltersProps = {
  filters: Filters
  filtered: boolean
  roles: readonly StaffRole[]
  update: (patch: Partial<Record<keyof Filters, string | null>>) => void
  reset: () => void
  actions: ReactNode
}

export function StaffFilters({ filters, filtered, roles, update, reset, actions }: StaffFiltersProps) {
  const commitSearch = useCallback((value: string) => update({ q: value }), [update])
  const search = useDebouncedSearch(filters.q, commitSearch, 250)

  function resetAll() {
    search.cancel()
    reset()
  }

  const roleOptions = sortRoles(roles).map((role) => ({ value: role.id, label: role.name }))
  const activeCount = [filters.role, filters.access].filter(Boolean).length

  return (
    <FilterBar
      activeCount={activeCount}
      search={
        <TextInput
          className="app-filter-wide"
          label="Пошук"
          placeholder="Ім’я, ел. пошта або роль…"
          value={search.text}
          leftSection={<IconSearch size={16} stroke={1.7} />}
          rightSection={search.text ? <CloseButton size="sm" aria-label="Очистити пошук" onClick={search.clear} /> : null}
          autoComplete="off"
          spellCheck={false}
          onChange={(event) => search.changeText(event.currentTarget.value)}
          onKeyDown={(event) => {
            if (event.key === 'Enter') search.flush()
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
        label="Роль"
        placeholder="Будь-яка"
        searchable
        filter={smartOptionsFilter}
        data={roleOptions}
        value={filters.role || null}
        clearable
        onChange={(value) => {
          search.flush()
          update({ role: value })
        }}
      />
      <Select
        label="Доступ"
        placeholder="Будь-який"
        filter={smartOptionsFilter}
        data={ACCESS_OPTIONS}
        value={filters.access || null}
        clearable
        onChange={(value) => {
          search.flush()
          update({ access: value })
        }}
      />
    </FilterBar>
  )
}
