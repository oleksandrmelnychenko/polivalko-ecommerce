import { ActionIcon, CloseButton, Select, TextInput, Tooltip } from '@mantine/core'
import { IconFilterOff, IconInfoCircle, IconSearch } from '@tabler/icons-react'
import { useCallback, type ReactNode } from 'react'
import { kyivDay } from '@/shared/lib/kyivTime'
import { smartOptionsFilter } from '@/shared/lib/smartSelect'
import { useDebouncedSearch } from '@/shared/lib/useDebouncedSearch'
import { DateRangeFilter } from '@/shared/ui/DateRangeFilter'
import { FilterBar } from '@/shared/ui/FilterBar'
import type { AuditPatch, AuditState } from '../lib/auditFilters'
import { ENTITY_TYPE_OPTIONS } from '@/shared/audit/auditLabels'

const SEARCH_HELP = "Пошук: точний номер чи код об'єкта, ім'я працівника або частина коду дії."

type AuditFiltersProps = {
  state: AuditState
  update: (patch: AuditPatch) => void
  reset: () => void
  actions: ReactNode
}

export function AuditFilters({ state, update, reset, actions }: AuditFiltersProps) {
  const commitSearch = useCallback((value: string) => update({ q: value }), [update])
  const search = useDebouncedSearch(state.q, commitSearch, 350)
  const today = kyivDay(new Date())

  function resetAll() {
    search.cancel()
    reset()
  }

  const hasRange = Boolean(state.from || state.to)
  const activeCount = (state.entityType ? 1 : 0) + (hasRange ? 1 : 0)
  const filtered = Boolean(state.q || state.entityType || hasRange || state.sort !== 'at_desc')

  return (
    <FilterBar
      activeCount={activeCount}
      search={
        <TextInput
          className="app-filter-wide"
          label={
            <span className="audit-search-label">
              Пошук
              <Tooltip label={SEARCH_HELP} multiline w={280} withArrow>
                <IconInfoCircle size={14} stroke={1.8} aria-hidden="true" />
              </Tooltip>
            </span>
          }
          placeholder="Код об’єкта, ім’я або дія"
          value={search.text}
          leftSection={<IconSearch size={16} stroke={1.7} />}
          rightSection={search.text ? <CloseButton size="sm" aria-label="Очистити пошук" onClick={search.clear} /> : null}
          autoComplete="off"
          spellCheck={false}
          aria-describedby="audit-search-help"
          onChange={(event) => search.changeText(event.currentTarget.value)}
          onKeyDown={(event) => {
            if (event.key === 'Enter') search.flush()
          }}
        />
      }
      actions={
        <>
          <span id="audit-search-help" className="visually-hidden">
            {SEARCH_HELP}
          </span>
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
        label="Об'єкт"
        placeholder="Усі"
        searchable
        filter={smartOptionsFilter}
        data={ENTITY_TYPE_OPTIONS}
        value={state.entityType || null}
        clearable
        onChange={(value) => {
          search.flush()
          update({ entityType: value })
        }}
      />
      <DateRangeFilter
        label="Період"
        from={state.from}
        to={state.to}
        max={today}
        onChange={({ from, to }) => {
          search.flush()
          update({ from: from || null, to: to || null })
        }}
      />
    </FilterBar>
  )
}
