import { Button, CloseButton, Group, InputBase, Popover } from '@mantine/core'
import { DatePicker, type DatePickerPreset } from '@mantine/dates'
import { IconCalendar } from '@tabler/icons-react'
import { useState } from 'react'
import { kyivDay, shiftDay } from '../lib/kyivTime'
import { AppDateInput } from './AppDateInput'
import './date-range-filter.css'

export type DateRange = { from: string; to: string }

type DateRangeFilterProps = {
  from: string
  to: string
  min?: string
  max?: string
  label?: string
  hideLabel?: boolean
  presets?: DatePickerPreset<'range'>[]
  className?: string
  onChange: (range: DateRange) => void
}

const EMPTY: DateRange = { from: '', to: '' }

export function DateRangeFilter({ from, to, min, max, label = 'Період', hideLabel = false, presets, className, onChange }: DateRangeFilterProps) {
  const [opened, setOpened] = useState(false)
  const [draft, setDraft] = useState<DateRange>({ from, to })
  const invalid = Boolean(
    (draft.from && draft.to && draft.from > draft.to) ||
    (min && ((draft.from && draft.from < min) || (draft.to && draft.to < min))) ||
    (max && ((draft.from && draft.from > max) || (draft.to && draft.to > max))),
  )
  const selected = Boolean(from || to)
  const summary = selected ? rangeText(from, to) : 'Увесь період'

  function changeOpened(next: boolean) {
    if (next) setDraft({ from, to })
    setOpened(next)
  }

  return (
    <Popover
      opened={opened}
      onChange={changeOpened}
      position="bottom-start"
      middlewares={{ shift: { crossAxis: true, padding: 8 } }}
      withinPortal
      returnFocus
      trapFocus
      shadow="md"
    >
      <Popover.Target>
        <InputBase
          component="button"
          type="button"
          className={['app-date-range', className].filter(Boolean).join(' ')}
          label={hideLabel ? undefined : label}
          pointer
          aria-haspopup="dialog"
          aria-expanded={opened}
          aria-label={`${label}: ${summary}`}
          onClick={() => changeOpened(!opened)}
          rightSection={
            selected ? (
              <CloseButton
                size="sm"
                aria-label="Скинути період"
                onClick={(event) => {
                  event.stopPropagation()
                  setDraft(EMPTY)
                  setOpened(false)
                  onChange(EMPTY)
                }}
              />
            ) : (
              <IconCalendar aria-hidden="true" size={15} stroke={1.6} />
            )
          }
          rightSectionPointerEvents={selected ? 'all' : 'none'}
        >
          <span className={selected ? 'app-date-range-value' : 'app-date-range-placeholder'}>{summary}</span>
        </InputBase>
      </Popover.Target>
      <Popover.Dropdown className="app-date-range-menu" role="dialog" aria-label={label}>
        <form
          className="app-date-range-panel"
          onSubmit={(event) => {
            event.preventDefault()
            if (invalid) return
            onChange(draft)
            setOpened(false)
          }}
        >
          <DatePicker
            allowSingleDateInRange
            className="app-date-range-calendar"
            attributes={{ month: { role: 'grid' } }}
            defaultDate={draft.to || draft.from || undefined}
            minDate={min || undefined}
            maxDate={max || undefined}
            presets={presets ?? buildPresets()}
            size="sm"
            type="range"
            value={[draft.from || null, draft.to || null]}
            onChange={([nextFrom, nextTo]) => setDraft({ from: nextFrom ?? '', to: nextTo ?? '' })}
          />
          <div className="app-date-range-fields">
            <AppDateInput
              label="Від"
              min={min || undefined}
              max={max || undefined}
              popoverProps={{ withinPortal: false }}
              value={draft.from}
              onChange={(value) => setDraft((current) => ({ ...current, from: value }))}
            />
            <AppDateInput
              label="До"
              min={min || undefined}
              max={max || undefined}
              popoverProps={{ withinPortal: false }}
              value={draft.to}
              onChange={(value) => setDraft((current) => ({ ...current, to: value }))}
            />
          </div>
          {invalid ? (
            <span className="app-date-range-error" role="alert">
              {draft.from && draft.to && draft.from > draft.to
                ? 'Дата «Від» має бути не пізніше за дату «До»'
                : 'Дата виходить за допустимі межі періоду'}
            </span>
          ) : null}
          <Group className="app-date-range-actions" justify="space-between" gap={8} wrap="nowrap">
            <Button variant="subtle" color="gray" disabled={!draft.from && !draft.to} onClick={() => setDraft(EMPTY)}>
              Очистити
            </Button>
            <Group gap={8} wrap="nowrap">
              <Button variant="default" onClick={() => setOpened(false)}>
                Скасувати
              </Button>
              <Button type="submit" disabled={invalid}>
                Застосувати
              </Button>
            </Group>
          </Group>
        </form>
      </Popover.Dropdown>
    </Popover>
  )
}

function rangeText(from: string, to: string) {
  if (from && to) return `${displayDate(from)}-${displayDate(to)}`
  return from ? `з ${displayDate(from)}` : `до ${displayDate(to)}`
}

function displayDate(value: string) {
  return value ? value.split('-').reverse().join('.') : '…'
}

function buildPresets(): DatePickerPreset<'range'>[] {
  const end = kyivDay(new Date())
  const shifted = (days: number) => shiftDay(end, -days)
  const monthStart = `${end.slice(0, 8)}01`
  const previousMonthEnd = shiftDay(monthStart, -1)
  return [
    { label: 'Сьогодні', value: [end, end] },
    { label: 'Вчора', value: [shifted(1), shifted(1)] },
    { label: '7 днів', value: [shifted(6), end] },
    { label: '30 днів', value: [shifted(29), end] },
    { label: 'Цей місяць', value: [monthStart, end] },
    { label: 'Минулий місяць', value: [`${previousMonthEnd.slice(0, 8)}01`, previousMonthEnd] },
  ]
}
