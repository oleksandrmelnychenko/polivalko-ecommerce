import { ActionIcon, Button, Group, Select, Stack, Text, TextInput } from '@mantine/core'
import { IconChevronDown, IconChevronLeft, IconChevronRight, IconPrinter, IconRefresh, IconSearch } from '@tabler/icons-react'
import { useEffect, useState } from 'react'
import { problemMessage } from '@/shared/api/problem'
import { kyivDay } from '@/shared/lib/kyivTime'
import { smartOptionsFilter } from '@/shared/lib/smartSelect'
import { DateRangeFilter } from '@/shared/ui/DateRangeFilter'
import { getPosShiftHistory, type PosShiftHistoryPage, type PosStoreShift } from './posApi'
import { formatPosDateTime, formatPosMoney, printXReportReceipt } from './posPrint'
import { PosReportSheet } from './PosReportSheet'

const initial = { orgId: '', from: '', to: '', cashier: '', differencesOnly: false, page: 1 }
const money = (value: number | null) => value == null ? '—' : `${formatPosMoney(value)} ₴`

type HistoryProps = {
  storeId: string
  organizations: { value: string; label: string }[]
  onDayReport: (org: string, day: string) => void
}

export function PosShiftHistory({ storeId, organizations, onDayReport }: HistoryProps) {
  const [filter, setFilter] = useState(initial)
  const [result, setResult] = useState<PosShiftHistoryPage | null>(null)
  const [error, setError] = useState('')
  const filtered = Boolean(filter.orgId || filter.from || filter.to || filter.cashier.trim() || filter.differencesOnly)
  const pages = result ? Math.ceil(result.total / result.pageSize) : 0

  function update(patch: Partial<typeof initial>) {
    setError('')
    setResult(null)
    setFilter((prev) => ({ ...prev, page: 1, ...patch }))
  }

  useEffect(() => {
    const controller = new AbortController()
    const timer = window.setTimeout(async () => {
      const fallback = 'Не вдалося завантажити закриті зміни.'
      try {
        const res = await getPosShiftHistory({ ...filter, storeId }, controller.signal)
        if (controller.signal.aborted) return
        if (res.data) setResult(res.data)
        else setError(problemMessage(res.error, fallback))
      } catch {
        if (!controller.signal.aborted) setError(fallback)
      }
    }, 180)
    return () => {
      window.clearTimeout(timer)
      controller.abort()
    }
  }, [filter, storeId])

  return (
    <Stack gap="xs" className="pos-history">
      <div className="pos-history-filters">
        <DateRangeFilter label="Дата закриття" from={filter.from} to={filter.to} onChange={update} />
        <Select size="xs" searchable clearable filter={smartOptionsFilter} label="Організація"
          placeholder="Усі ФОПи" data={organizations} value={filter.orgId || null}
          onChange={(orgId) => update({ orgId: orgId ?? '' })} />
        <TextInput size="xs" label="Касир" placeholder="Ім’я або прізвище"
          leftSection={<IconSearch size={14} />} value={filter.cashier}
          onChange={(e) => update({ cashier: e.currentTarget.value })} />
      </div>
      <Group justify="space-between" gap={6}>
        <Group gap={6}>
          <Button size="compact-xs" variant={filter.differencesOnly ? 'filled' : 'default'}
            aria-pressed={filter.differencesOnly} onClick={() => update({ differencesOnly: !filter.differencesOnly })}>
            Лише з розбіжністю
          </Button>
          {filtered && <Button size="compact-xs" variant="subtle" onClick={() => update(initial)}>Скинути</Button>}
        </Group>
        <Group gap={6}>
          <Text size="xs" c="dimmed" aria-live="polite">
            {result ? `Закритих змін · ${result.total}` : error ? '' : 'Завантаження…'}
          </Text>
          <ActionIcon variant="default" size="sm" aria-label="Оновити історію" onClick={() => update({ page: filter.page })}>
            <IconRefresh size={14} />
          </ActionIcon>
        </Group>
      </Group>
      {error && <Text size="sm" c="red" role="alert">{error}</Text>}
      {result?.items.length === 0 && (
        <Stack align="center" gap={6} className="pos-history-empty">
          <Text fw={600} size="sm">{filtered ? 'За цими фільтрами змін немає' : 'На цьому складі ще немає закритих змін'}</Text>
          <Text size="xs" c="dimmed">Імпортовані операції без запису про закриття можна переглянути за день.</Text>
          <Button size="xs" variant="default"
            onClick={() => onDayReport(filter.orgId, filter.to || filter.from || kyivDay(new Date()))}>
            Звіт за день
          </Button>
        </Stack>
      )}
      {result && result.items.length > 0 && (
        <div className="pos-history-list">
          {result.items.map((shift) => <ClosedShift key={shift.id} shift={shift} />)}
        </div>
      )}
      {pages > 1 && (
        <Group justify="center" gap={10}>
          <ActionIcon variant="default" aria-label="Попередня сторінка" disabled={filter.page <= 1}
            onClick={() => update({ page: filter.page - 1 })}><IconChevronLeft size={15} /></ActionIcon>
          <Text size="xs">{filter.page} / {pages}</Text>
          <ActionIcon variant="default" aria-label="Наступна сторінка" disabled={filter.page >= pages}
            onClick={() => update({ page: filter.page + 1 })}><IconChevronRight size={15} /></ActionIcon>
        </Group>
      )}
    </Stack>
  )
}

function ClosedShift({ shift }: { shift: PosStoreShift }) {
  const report = shift.closingReport
  const diff = shift.cashDifference
  const closed = shift.closedAt ? formatPosDateTime(null, shift.closedAt) : 'Час закриття невідомий'
  return (
    <details className="pos-history-item">
      <summary>
        <span className="pos-history-title">
          <strong>{closed}</strong>
          <span>{shift.organization}</span>
          <small>{shift.closedBy || 'Касира не вказано'}</small>
        </span>
        <span><small>Очікувано</small><strong>{money(shift.expectedClosingCash)}</strong></span>
        <span><small>Фактично</small><strong>{money(shift.closingCash)}</strong></span>
        <span>
          <small>{diff == null || diff === 0 ? 'Різниця' : diff < 0 ? 'Нестача' : 'Надлишок'}</small>
          <strong className={diff ? (diff < 0 ? 'is-short' : 'is-over') : ''}>{diff && diff > 0 ? '+' : ''}{money(diff)}</strong>
        </span>
        <IconChevronDown size={15} />
      </summary>
      <Stack gap="xs" className="pos-history-body">
        <Group justify="space-between" gap={6}>
          <Text size="xs" fw={600}>{[shift.store, shift.registerLabel].filter(Boolean).join(' · ')}</Text>
          {report && (
            <Group gap={5}>
              {(['58mm', '80mm'] as const).map((width) => (
                <Button key={width} size="compact-xs" variant="default" leftSection={<IconPrinter size={13} />}
                  onClick={() => printXReportReceipt(report, width, shift)}>{width === '58mm' ? '58 мм' : '80 мм'}</Button>
              ))}
            </Group>
          )}
        </Group>
        <div className="pos-history-notes">
          <div>Відкрито · {formatPosDateTime(null, shift.openedAt)} · {shift.openedBy} · {money(shift.openingCash)}</div>
          {shift.openingNote && <div>При відкритті · {shift.openingNote}</div>}
          <div>Закрито · {closed} · {shift.closedBy || '—'}</div>
          {shift.closingNote && <div>При закритті · {shift.closingNote}</div>}
        </div>
        {report
          ? <PosReportSheet report={report} period="closed" />
          : <Text size="xs" c="dimmed">Детальний підсумок цієї зміни не збережено.</Text>}
      </Stack>
    </details>
  )
}
