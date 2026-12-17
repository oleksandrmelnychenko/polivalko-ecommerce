import { SupplierFilter } from '@/shared/ui/SupplierFilter'
import { ActionIcon, Button, Loader, Menu, SegmentedControl, Select, Tooltip } from '@mantine/core'
import {
  IconCalendarEvent,
  IconCheck,
  IconChevronDown,
  IconChevronLeft,
  IconChevronRight,
  IconInfoCircle,
} from '@tabler/icons-react'
import { useRef } from 'react'
import { formatPrice, plural } from '@polivalko/shared/lib/format'
import { AppDateInput } from '@/shared/ui/AppDateInput'
import { DateRangeFilter } from '@/shared/ui/DateRangeFilter'
import { kyivDay, shiftDay } from '@/shared/lib/kyivTime'
import { moneyAmount, type SalesReport } from '../api/reportsApi'
import {
  channelLabel,
  comparisonLabel,
  formatPeriodCaption,
  isSingleDayState,
  pickSingleDay,
  presetLabel,
  resolveActiveDay,
  resolveCustomRangeDefault,
  resolveOptimisticPeriod,
  stepReportDay,
  type ReportChannel,
  type ReportCompare,
  type ReportPreset,
  type ReportQueryState,
} from '../lib/reportPeriod'

type ReportFiltersProps = {
  state: ReportQueryState
  report: SalesReport | undefined
  canAccounting: boolean
  canFilterSupplier: boolean
  isFetching?: boolean
  onChange: (next: ReportQueryState) => void
}

const PRIMARY_PRESETS: { value: ReportPreset; label: string }[] = [
  { value: 'today', label: 'Сьогодні' },
  { value: 'yesterday', label: 'Вчора' },
  { value: 'week', label: 'Цей тиждень' },
  { value: 'last_7d', label: '7 днів' },
  { value: 'day', label: 'Обрати день' },
  { value: 'custom', label: 'Свій період' },
]

const EXTRA_PRESETS: { value: ReportPreset; label: string; hint: string }[] = [
  { value: 'last_week', label: 'Минулий тиждень', hint: 'Пн–Нд попереднього тижня' },
  { value: 'last_30d', label: 'Останні 30 днів', hint: 'Останні 30 календарних днів' },
]

export function ReportFilters({ state, report, canAccounting, canFilterSupplier, isFetching = false, onChange }: ReportFiltersProps) {
  const dayInputRef = useRef<HTMLInputElement>(null)
  const today = kyivDay(new Date())
  const showDayStepper = state.preset === 'today' || state.preset === 'yesterday' || state.preset === 'day'
  const singleDay = isSingleDayState(state)
  const activeDay = resolveActiveDay(state, today)
  const canStepNext = activeDay < today
  const showAccountingChannels = report ? report.includesAccounting : canAccounting

  const compareOptions: { value: ReportCompare; label: string }[] = [
    { value: 'previous_period', label: singleDay ? 'Попередній день' : comparisonLabel('previous_period') },
    { value: 'previous_week', label: comparisonLabel('previous_week') },
    { value: 'previous_year', label: comparisonLabel('previous_year') },
    { value: 'none', label: comparisonLabel('none') },
  ]

  const channelOptions: { value: ReportChannel; label: string }[] = showAccountingChannels
    ? [
        { value: 'all', label: channelLabel('all') },
        { value: 'online', label: channelLabel('online') },
        { value: 'pos', label: channelLabel('pos') },
        { value: 'wholesale', label: channelLabel('wholesale') },
      ]
    : [
        { value: 'all', label: channelLabel('all') },
        { value: 'online', label: channelLabel('online') },
      ]

  const isExtraPreset = state.preset === 'last_week' || state.preset === 'last_30d'
  const segmentedValue = isExtraPreset ? '' : state.preset

  function selectPreset(value: string) {
    const preset = value as ReportPreset
    if (preset === 'day') {
      const targetDay = singleDay ? activeDay : shiftDay(today, -2)
      onChange({ ...state, preset: 'day', date: targetDay, from: undefined, to: undefined })
      window.requestAnimationFrame(() => {
        dayInputRef.current?.focus()
        dayInputRef.current?.click()
      })
      return
    }
    if (preset === 'custom') {
      const { from, to } = resolveCustomRangeDefault(
        state,
        report ? { from: report.from, to: report.to } : null,
        today,
      )
      onChange({ ...state, preset: 'custom', date: undefined, from, to })
      return
    }
    onChange({ ...state, preset, date: undefined, from: undefined, to: undefined })
  }

  function stepDay(delta: number) {
    const next = stepReportDay(activeDay, delta, today)
    onChange({ ...state, ...next, from: undefined, to: undefined })
  }

  function pickDay(value: string) {
    if (!value) return
    const next = pickSingleDay(value, today)
    onChange({ ...state, ...next, from: undefined, to: undefined })
  }

  const optimistic = resolveOptimisticPeriod(state, today)
  const useOptimistic = isFetching || !report
  const shownFrom = useOptimistic ? optimistic.from : report.from
  const shownTo = useOptimistic ? optimistic.to : report.to
  const shownCompare = useOptimistic ? state.compare : report.compare
  const shownCompareFrom = useOptimistic ? optimistic.compareFrom : report.compareFrom
  const shownCompareTo = useOptimistic ? optimistic.compareTo : report.compareTo

  const currentRangeLabel = formatPeriodCaption(shownFrom, shownTo)
  const compareRangeLabel =
    shownCompare !== 'none' && shownCompareFrom && shownCompareTo
      ? formatPeriodCaption(shownCompareFrom, shownCompareTo)
      : null

  return (
    <section className="rep-filters-card" aria-label="Параметри звіту">
      <div className="rep-filters-row">
        <div className="rep-presets-group">
          <SegmentedControl
            size="xs"
            aria-label="Період звіту"
            data={PRIMARY_PRESETS}
            value={segmentedValue}
            onChange={selectPreset}
          />
          <Menu position="bottom-start" withinPortal>
            <Menu.Target>
              <Button
                size="xs"
                radius="xl"
                variant={isExtraPreset ? 'filled' : 'default'}
                color={isExtraPreset ? 'brand' : 'dark'}
                rightSection={<IconChevronDown size={14} aria-hidden="true" />}
              >
                {isExtraPreset ? presetLabel(state.preset) : 'Ще періоди'}
              </Button>
            </Menu.Target>
            <Menu.Dropdown>
              <Menu.Label>Швидкі періоди</Menu.Label>
              {EXTRA_PRESETS.map((item) => (
                <Menu.Item
                  key={item.value}
                  rightSection={state.preset === item.value ? <IconCheck size={14} /> : null}
                  onClick={() => selectPreset(item.value)}
                >
                  <div className="rep-menu-option">
                    <span>{item.label}</span>
                    <small>{item.hint}</small>
                  </div>
                </Menu.Item>
              ))}
            </Menu.Dropdown>
          </Menu>
        </div>

        <div className="rep-controls-group">
          {showDayStepper ? (
            <div className="rep-day-stepper" role="group" aria-label="Вибір дня">
              <Tooltip label="Попередній день">
                <ActionIcon
                  variant="default"
                  size={34}
                  radius="xl"
                  aria-label="Попередній день"
                  onClick={() => stepDay(-1)}
                >
                  <IconChevronLeft size={16} stroke={1.8} />
                </ActionIcon>
              </Tooltip>
              <AppDateInput
                ref={dayInputRef}
                aria-label="Дата звіту"
                size="xs"
                clearable={false}
                value={activeDay}
                max={today}
                className="rep-day-input"
                onChange={pickDay}
              />
              <Tooltip label={canStepNext ? 'Наступний день' : 'Це сьогоднішній день'}>
                <ActionIcon
                  variant="default"
                  size={34}
                  radius="xl"
                  aria-label="Наступний день"
                  disabled={!canStepNext}
                  onClick={() => stepDay(1)}
                >
                  <IconChevronRight size={16} stroke={1.8} />
                </ActionIcon>
              </Tooltip>
            </div>
          ) : null}

          {state.preset === 'custom' ? (
            <DateRangeFilter
              label="Період"
              className="rep-range-picker"
              min="2020-01-01"
              max={today}
              from={state.from ?? ''}
              to={state.to ?? ''}
              onChange={({ from, to }) => {
                if (!from && !to) {
                  onChange({ ...state, preset: 'today', date: undefined, from: undefined, to: undefined })
                  return
                }
                const a = from || to
                const b = to || from
                let [nextFrom, nextTo] = a <= b ? [a, b] : [b, a]
                if (nextTo > today) nextTo = today
                if (nextFrom > nextTo) nextFrom = nextTo
                const minFrom = shiftDay(nextTo, -365)
                if (nextFrom < minFrom) {
                  if (from !== (state.from ?? '') && to === (state.to ?? '')) {
                    nextTo = shiftDay(nextFrom, 365)
                    if (nextTo > today) {
                      nextTo = today
                      nextFrom = shiftDay(nextTo, -365)
                    }
                  } else {
                    nextFrom = minFrom
                  }
                }
                onChange({ ...state, preset: 'custom', date: undefined, from: nextFrom, to: nextTo })
              }}
            />
          ) : null}

          <Select
            size="xs"
            aria-label="Порівняння"
            data={compareOptions}
            value={state.compare}
            allowDeselect={false}
            className="rep-select-compare"
            onChange={(value) => {
              if (!value) return
              onChange({ ...state, compare: value as ReportCompare })
            }}
          />

          {canFilterSupplier && (
            <SupplierFilter compact through={shownTo} onChange={supplier => onChange({ ...state, supplier: supplier || undefined })} />
          )}
          <Select
            size="xs"
            aria-label="Канал продажу"
            data={channelOptions}
            value={showAccountingChannels ? state.channel : state.channel === 'online' ? 'online' : 'all'}
            allowDeselect={false}
            className="rep-select-channel"
            onChange={(value) => {
              if (!value) return
              onChange({ ...state, channel: value as ReportChannel })
            }}
          />
        </div>
      </div>

      {currentRangeLabel ? (
        <div className="rep-period-meta">
          <span className="rep-period-pill" data-loading={isFetching || undefined}>
            {isFetching ? (
              <Loader size={13} color="var(--brand-accent)" aria-label="Оновлення періоду" />
            ) : (
              <IconCalendarEvent size={15} stroke={1.7} aria-hidden="true" />
            )}
            <strong>{currentRangeLabel}</strong>
            {compareRangeLabel ? (
              <>
                <span className="rep-period-vs">проти</span>
                <span>{compareRangeLabel}</span>
              </>
            ) : (
              <span className="rep-period-vs">без порівняння</span>
            )}
          </span>

          {report && !report.includesAccounting ? (
            <span className="rep-meta-note">
              <IconInfoCircle size={14} stroke={1.7} aria-hidden="true" />
              Показано лише інтернет-магазин — дані каси та накладних недоступні для вашої ролі.
            </span>
          ) : null}

          {report && report.posLinkedPickupOrders > 0 ? (
            <span className="rep-meta-note">
              <IconInfoCircle size={14} stroke={1.7} aria-hidden="true" />
              {report.channel === 'online'
                ? `${report.posLinkedPickupOrders} ${plural(report.posLinkedPickupOrders, 'самовивіз', 'самовивози', 'самовивозів')} (${formatPrice(moneyAmount(report.posLinkedPickupRevenue))}) оплачено на касі — не входять у цей фільтр і враховані в каналі «Каса магазину».`
                : `${report.posLinkedPickupOrders} ${plural(report.posLinkedPickupOrders, 'самовивіз', 'самовивози', 'самовивозів')} із сайту (${formatPrice(moneyAmount(report.posLinkedPickupRevenue))}) оплачено на касі та враховано один раз — у каналі «Каса магазину».`}
            </span>
          ) : null}
        </div>
      ) : null}
    </section>
  )
}
