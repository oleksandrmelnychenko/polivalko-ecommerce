import { ActionIcon, CloseButton, Select, TextInput, Tooltip } from '@mantine/core'
import { IconAlertTriangle, IconArrowBackUp, IconCheck, IconClock, IconFilterOff, IconSearch } from '@tabler/icons-react'
import { useCallback, type ReactNode } from 'react'
import { useDebouncedSearch } from '@/shared/lib/useDebouncedSearch'
import { DateRangeFilter } from '@/shared/ui/DateRangeFilter'
import { FilterBar } from '@/shared/ui/FilterBar'
import { ScreenTabs } from '@/shared/ui/ScreenTabs'
import { STATUS_OPTIONS } from '../lib/returnsLabels'
import type { ReturnsPatch, ReturnsState } from '../lib/returnsState'

const STATUS_ICONS = {
  '': IconArrowBackUp,
  pending: IconClock,
  succeeded: IconCheck,
  failed: IconAlertTriangle,
} as const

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

  const activeCount = [state.channel, state.from, state.to].filter(Boolean).length

  return (
    <>
      <ScreenTabs<string>
        label="Стан повернення"
        variant="pills"
        value={state.status}
        onChange={(status) => updateWithSearch({ status })}
        tabs={[{ value: '', label: 'Усі повернення' }, ...STATUS_OPTIONS].map(({ value, label }) => {
          const Icon = STATUS_ICONS[value as keyof typeof STATUS_ICONS] ?? IconArrowBackUp
          return {
            value,
            label: (
              <>
                <Icon size={15} stroke={1.7} aria-hidden="true" />
                <span>{label}</span>
              </>
            ),
          }
        })}
      />
      <FilterBar
        activeCount={activeCount}
        search={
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
          label="Спосіб"
          placeholder="Будь-який"
          data={CHANNEL_OPTIONS}
          value={state.channel || null}
          clearable
          onChange={(value) => updateWithSearch({ channel: value })}
        />
        <DateRangeFilter className="app-filter-range" from={state.from} to={state.to} onChange={(range) => updateWithSearch(range)} />
      </FilterBar>
    </>
  )
}
