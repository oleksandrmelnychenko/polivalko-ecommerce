import { ActionIcon, CloseButton, Select, TextInput, Tooltip } from '@mantine/core'
import { IconFilterOff, IconSearch } from '@tabler/icons-react'
import { useCallback, type ReactNode } from 'react'
import { useDebouncedSearch } from '@/shared/lib/useDebouncedSearch'
import { DateRangeFilter } from '@/shared/ui/DateRangeFilter'
import { FilterBar } from '@/shared/ui/FilterBar'
import { STATUS_OPTIONS } from '../lib/returnsLabels'
import type { ReturnsPatch, ReturnsState } from '../lib/returnsState'

const STATUS_FILTER_OPTIONS = [{ value: '', label: 'Усі повернення' }, ...STATUS_OPTIONS]

const CHANNEL_OPTIONS = [
  { value: 'card', label: 'На картку' },
  { value: 'offline', label: 'Готівка / переказ' },
]

type ReturnsFiltersProps = {
  state: ReturnsState
  filtered: boolean
  update: (patch: ReturnsPatch) => void
  reset: () => void
  actions: ReactNode
}

export function ReturnsFilters({ state, filtered, update, reset, actions }: ReturnsFiltersProps) {
  const commitQ = useCallback((value: string) => update({ q: value }), [update])
  const { text, changeText, clear, flush, cancel } = useDebouncedSearch(state.q, commitQ, 300)

  function updateWithSearch(patch: ReturnsPatch) {
    flush()
    update(patch)
  }

  function resetAll() {
    cancel()
    reset()
  }

  const activeCount = [state.channel, state.from || state.to].filter(Boolean).length

  return (
    <FilterBar
      activeCount={activeCount}
      inlineMinWidth={640}
      search={
        <>
          <Select
            className="app-status-select"
            aria-label="Стан повернення"
            allowDeselect={false}
            data={STATUS_FILTER_OPTIONS}
            value={state.status}
            onChange={(value) => updateWithSearch({ status: value ?? '' })}
            renderOption={({ option }) => (
              <div className="app-status-option">
                <span>{option.label}</span>
              </div>
            )}
          />
          <TextInput
            className="app-filter-wide"
            aria-label="Пошук повернень"
            placeholder="Замовлення, телефон, покупець або причина…"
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
        className="app-filter-date"
        aria-label="Спосіб"
        placeholder="Спосіб"
        data={CHANNEL_OPTIONS}
        value={state.channel || null}
        clearable
        comboboxProps={{ withinPortal: false }}
        onChange={(value) => updateWithSearch({ channel: value })}
      />
      <DateRangeFilter hideLabel className="app-filter-range" from={state.from} to={state.to} onChange={(range) => updateWithSearch(range)} />
    </FilterBar>
  )
}
