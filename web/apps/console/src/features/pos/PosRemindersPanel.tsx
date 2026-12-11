import {
  ActionIcon,
  Alert,
  Button,
  CloseButton,
  Group,
  Modal,
  NumberInput,
  SegmentedControl,
  Stack,
  Text,
  Textarea,
  TextInput,
  Tooltip,
} from '@mantine/core'
import {
  IconBell,
  IconBellRinging,
  IconCalendarEvent,
  IconCheck,
  IconClockPause,
  IconPencil,
  IconPhone,
  IconPlus,
  IconRefresh,
  IconRepeat,
  IconSearch,
  IconTrash,
} from '@tabler/icons-react'
import { useCallback, useEffect, useState } from 'react'
import { withCsrf } from '@/shared/api/csrf'
import { problemMessage } from '@/shared/api/problem'
import { AppDateInput } from '@/shared/ui/AppDateInput'
import { TableChip } from '@/shared/ui/TableChip'
import { notifyError, notifySuccess } from '@/shared/ui/notify'
import {
  cancelPosReminder,
  completePosReminder,
  createPosReminder,
  listPosReminders,
  lookupPosClients,
  snoozePosReminder,
  updatePosReminder,
  type PosClient,
  type PosClientReminder,
  type PosRemindersSummary,
} from './posApi'
import { formatPosDateTime } from './posPrint'

const TREATMENT_PRESETS = [
  'Повторне внесення добрив для газону',
  'Повторна обробка ЗЗР (фунгіцид / інсектицид)',
  'Гербіцидна обробка (повторна)',
  'Підживлення хвойних / декоративних рослин',
  'Обробка саду від шкідників та хвороб',
]

function kyivTodayIso(): string {
  return new Intl.DateTimeFormat('sv-SE', { timeZone: 'Europe/Kyiv' }).format(new Date())
}

function addDaysIso(baseIso: string, days: number): string {
  const [y, m, d] = baseIso.split('-').map(Number)
  const dt = new Date(Date.UTC(y, m - 1, d + days))
  return dt.toISOString().slice(0, 10)
}

export type ReminderDraftSeed = {
  partnerId?: string | null
  clientName?: string
  phone?: string | null
  title?: string
  note?: string
  saleDocumentId?: string | null
  saleNumber?: string | null
}

type PosReminderEditorModalProps = {
  opened: boolean
  editing?: PosClientReminder | null
  seed?: ReminderDraftSeed | null
  onClose: () => void
  onSaved: () => void
}

export function PosReminderEditorModal({
  opened,
  editing,
  seed,
  onClose,
  onSaved,
}: PosReminderEditorModalProps) {
  const [partnerId, setPartnerId] = useState<string | null>(null)
  const [clientName, setClientName] = useState('')
  const [phone, setPhone] = useState('')
  const [title, setTitle] = useState('')
  const [intervalDays, setIntervalDays] = useState<number | ''>(14)
  const [remindOn, setRemindOn] = useState(() => addDaysIso(kyivTodayIso(), 14))
  const [note, setNote] = useState('')
  const [saleDocumentId, setSaleDocumentId] = useState<string | null>(null)
  const [saleNumber, setSaleNumber] = useState<string | null>(null)
  const [clientSuggestions, setClientSuggestions] = useState<PosClient[]>([])
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')

  const [prevModalKey, setPrevModalKey] = useState<string>('closed')
  const modalKey = opened
    ? `open:${editing?.id ?? 'new'}:${seed?.partnerId ?? ''}:${seed?.saleDocumentId ?? ''}:${seed?.title ?? ''}`
    : 'closed'
  if (modalKey !== prevModalKey) {
    setPrevModalKey(modalKey)
    if (opened) {
      setError('')
      setClientSuggestions([])
      if (editing) {
        setPartnerId(editing.partnerId)
        setClientName(editing.clientName)
        setPhone(editing.phone ?? '')
        setTitle(editing.title)
        setIntervalDays(editing.intervalDays ?? '')
        setRemindOn(editing.remindOn)
        setNote(editing.note ?? '')
        setSaleDocumentId(editing.saleDocumentId)
        setSaleNumber(editing.saleNumber)
      } else {
        const today = kyivTodayIso()
        setPartnerId(seed?.partnerId ?? null)
        setClientName(seed?.clientName ?? '')
        setPhone(seed?.phone ?? '')
        setTitle(seed?.title ?? '')
        setIntervalDays(14)
        setRemindOn(addDaysIso(today, 14))
        setNote(seed?.note ?? '')
        setSaleDocumentId(seed?.saleDocumentId ?? null)
        setSaleNumber(seed?.saleNumber ?? null)
      }
    }
  }

  const handleLookupClientByPhoneOrName = async (value: string) => {
    const trimmed = value.trim()
    if (trimmed.length < 3 || editing) {
      setClientSuggestions([])
      return
    }
    try {
      const res = await lookupPosClients(trimmed)
      if (res.data) setClientSuggestions(res.data.slice(0, 5))
    } catch {
      // Ignore lookup failures.
    }
  }

  const applyInterval = (days: number) => {
    setIntervalDays(days)
    setRemindOn(addDaysIso(kyivTodayIso(), days))
  }

  const handleSubmit = async () => {
    if (busy) return
    if (!clientName.trim()) {
      setError('Вкажіть ім’я клієнта.')
      return
    }
    if (!title.trim()) {
      setError('Напишіть, про що нагадати клієнту.')
      return
    }
    if (!remindOn) {
      setError('Оберіть дату нагадування.')
      return
    }

    setBusy(true)
    setError('')
    try {
      const parsedInterval = typeof intervalDays === 'number' && Number.isFinite(intervalDays) && intervalDays >= 1
        ? Math.round(intervalDays)
        : null

      if (editing) {
        const res = await withCsrf((headers) =>
          updatePosReminder(headers, editing.id, {
            clientName: clientName.trim(),
            phone: phone.trim() || null,
            title: title.trim(),
            remindOn,
            intervalDays: parsedInterval,
            note: note.trim() || null,
          }),
        )
        if (!res.data) {
          setError(problemMessage(res.error, 'Не вдалося оновити нагадування.'))
          return
        }
        notifySuccess('Нагадування оновлено.')
      } else {
        const res = await withCsrf((headers) =>
          createPosReminder(headers, {
            id: crypto.randomUUID(),
            partnerId,
            clientName: clientName.trim(),
            phone: phone.trim() || null,
            title: title.trim(),
            remindOn,
            intervalDays: parsedInterval,
            note: note.trim() || null,
            saleDocumentId,
            saleNumber,
          }),
        )
        if (!res.data) {
          setError(problemMessage(res.error, 'Не вдалося створити нагадування.'))
          return
        }
        notifySuccess(`Нагадування для «${res.data.clientName}» заплановано на ${formatPosDateTime(res.data.remindOn, null)}.`)
      }
      onSaved()
      onClose()
    } catch {
      setError('Немає зв’язку із сервером.')
    } finally {
      setBusy(false)
    }
  }

  return (
    <Modal
      opened={opened}
      onClose={() => !busy && onClose()}
      title={
        <Group gap="xs">
          <IconBellRinging size={17} />
          <Text fw={700} size="sm">{editing ? 'Редагувати нагадування' : 'Нове нагадування клієнту'}</Text>
        </Group>
      }
      size="min(500px, 94vw)"
      radius="lg"
      centered
    >
      <Stack gap="sm">
        <Group grow align="flex-start" gap="xs">
          <TextInput
            size="xs"
            required
            label="Клієнт"
            placeholder="Ім’я клієнта"
            value={clientName}
            onChange={(e) => {
              const v = e.currentTarget.value
              setClientName(v)
              setPartnerId(null)
              void handleLookupClientByPhoneOrName(v)
            }}
          />
          <TextInput
            size="xs"
            label="Телефон"
            placeholder="+380 …"
            leftSection={<IconPhone size={14} />}
            value={phone}
            onChange={(e) => {
              const v = e.currentTarget.value
              setPhone(v)
              void handleLookupClientByPhoneOrName(v)
            }}
          />
        </Group>

        {clientSuggestions.length > 0 && !partnerId ? (
          <div className="pos-reminder-suggestions">
            {clientSuggestions.map((c) => (
              <button
                key={c.id}
                type="button"
                className="pos-reminder-suggestion-btn"
                onClick={() => {
                  setPartnerId(c.id)
                  setClientName(c.title)
                  if (c.phone) setPhone(c.phone)
                  setClientSuggestions([])
                }}
              >
                <strong>{c.title}</strong>
                {c.phone ? <span>{c.phone}</span> : null}
              </button>
            ))}
          </div>
        ) : null}

        <TextInput
          size="xs"
          required
          label="Про що нагадати (внесення / обробка)"
          placeholder="Напр.: Повторне внесення Агреколь для газону"
          maxLength={300}
          value={title}
          onChange={(e) => setTitle(e.currentTarget.value)}
        />

        <Group gap={5} wrap="wrap">
          {TREATMENT_PRESETS.map((preset) => (
            <Button
              key={preset}
              size="compact-xs"
              variant="default"
              onClick={() => setTitle(preset)}
            >
              {preset}
            </Button>
          ))}
        </Group>

        <Group grow align="flex-start" gap="xs">
          <AppDateInput
            size="xs"
            required
            clearable={false}
            label="Дата нагадування"
            value={remindOn}
            onChange={setRemindOn}
          />
          <NumberInput
            size="xs"
            hideControls
            label="Повторювати через (днів)"
            placeholder="Напр. 14 або 30"
            min={1}
            max={3650}
            value={intervalDays}
            onChange={(v) => setIntervalDays(typeof v === 'number' && Number.isFinite(v) ? v : '')}
          />
        </Group>

        <Group gap={5} wrap="wrap">
          <Text size="xs" c="dimmed">Через:</Text>
          {[7, 10, 14, 21, 30, 45, 60].map((d) => (
            <Button
              key={d}
              size="compact-xs"
              variant={intervalDays === d ? 'filled' : 'default'}
              color="dark"
              onClick={() => applyInterval(d)}
            >
              {d} дн.
            </Button>
          ))}
        </Group>

        <Textarea
          size="xs"
          label="Примітка (препарат, дозування, культура)"
          placeholder="Напр.: газон 4 сотки, норма 25 г/м², перевірити стан після першої обробки…"
          minRows={2}
          maxLength={1000}
          value={note}
          onChange={(e) => setNote(e.currentTarget.value)}
        />

        {saleNumber ? (
          <Text size="xs" c="dimmed">Прив’язано до чека: <strong>{saleNumber}</strong></Text>
        ) : null}

        {error ? (
          <Alert color="red" variant="light" p="xs">
            <Text size="xs">{error}</Text>
          </Alert>
        ) : null}

        <Group justify="flex-end" gap="xs" mt="xs">
          <Button variant="default" disabled={busy} onClick={onClose}>Скасувати</Button>
          <Button loading={busy} leftSection={<IconBell size={15} />} onClick={() => void handleSubmit()}>
            {editing ? 'Зберегти зміни' : 'Зберегти нагадування'}
          </Button>
        </Group>
      </Stack>
    </Modal>
  )
}

type PosRemindersPanelProps = {
  canEdit: boolean
  initialFilterQuery?: string
  onCountChanged?: (dueCount: number) => void
  onRequestCreateWithSeed?: (seed: ReminderDraftSeed | null) => void
  refreshNonce: number
}

export function PosRemindersPanel({
  canEdit,
  initialFilterQuery = '',
  onCountChanged,
  onRequestCreateWithSeed,
  refreshNonce,
}: PosRemindersPanelProps) {
  const [scope, setScope] = useState<'due' | 'pending' | 'upcoming' | 'done'>('pending')
  const [search, setSearch] = useState(initialFilterQuery)
  const [data, setData] = useState<PosRemindersSummary | null>(null)
  const [loading, setLoading] = useState(false)
  const [busyId, setBusyId] = useState<string | null>(null)
  const [editing, setEditing] = useState<PosClientReminder | null>(null)

  const [prevInitialFilter, setPrevInitialFilter] = useState(initialFilterQuery)
  if (initialFilterQuery !== prevInitialFilter) {
    setPrevInitialFilter(initialFilterQuery)
    if (initialFilterQuery) {
      setSearch(initialFilterQuery)
      setScope('pending')
    }
  }

  const load = useCallback(async () => {
    setLoading(true)
    try {
      const res = await listPosReminders({ scope, q: search })
      if (res.data) {
        setData(res.data)
        onCountChanged?.(res.data.overdueCount + res.data.todayCount)
      }
    } finally {
      setLoading(false)
    }
  }, [scope, search, onCountChanged])

  useEffect(() => {
    const timer = window.setTimeout(() => void load(), search.trim() ? 180 : 0)
    return () => window.clearTimeout(timer)
  }, [load, search, refreshNonce])

  const handleComplete = async (item: PosClientReminder, createNext: boolean) => {
    if (busyId) return
    setBusyId(item.id)
    try {
      const res = await withCsrf((headers) =>
        completePosReminder(headers, item.id, {
          createNext,
          nextIntervalDays: item.intervalDays ?? 14,
        }),
      )
      if (!res.data) {
        notifyError(problemMessage(res.error, 'Не вдалося оновити нагадування.'))
        return
      }
      notifySuccess(
        res.data.nextReminder
          ? `Нагадано клієнту! Наступне заплановано на ${formatPosDateTime(res.data.nextReminder.remindOn, null)}.`
          : `Позначено як виконане: ${item.clientName}.`,
      )
      await load()
    } finally {
      setBusyId(null)
    }
  }

  const handleSnooze = async (item: PosClientReminder, addDays: number) => {
    if (busyId) return
    setBusyId(item.id)
    try {
      const res = await withCsrf((headers) => snoozePosReminder(headers, item.id, { addDays }))
      if (!res.data) {
        notifyError(problemMessage(res.error, 'Не вдалося перенести нагадування.'))
        return
      }
      notifySuccess(`Перенесено на ${formatPosDateTime(res.data.remindOn, null)}.`)
      await load()
    } finally {
      setBusyId(null)
    }
  }

  const handleCancel = async (item: PosClientReminder) => {
    if (busyId) return
    setBusyId(item.id)
    try {
      const res = await withCsrf((headers) => cancelPosReminder(headers, item.id))
      if (!res.data) {
        notifyError(problemMessage(res.error, 'Не вдалося скасувати нагадування.'))
        return
      }
      notifySuccess('Нагадування скасовано.')
      await load()
    } finally {
      setBusyId(null)
    }
  }

  const dueCount = (data?.overdueCount ?? 0) + (data?.todayCount ?? 0)

  return (
    <section className="pos-card pos-recent-card">
      <div className="pos-card-head">
        <Group gap={8} wrap="wrap">
          <h2 className="pos-card-title">
            <IconBellRinging size={18} />
            Нагадування клієнтам про внесення та обробки
          </h2>
          {dueCount > 0 ? (
            <TableChip tone="danger" value={`Сьогодні / прострочено: ${dueCount}`} />
          ) : null}
        </Group>
        <Group gap={6}>
          {canEdit ? (
            <Button
              size="compact-xs"
              leftSection={<IconPlus size={13} />}
              onClick={() => onRequestCreateWithSeed?.(null)}
            >
              Додати нагадування
            </Button>
          ) : null}
          <Tooltip label="Оновити">
            <ActionIcon size="sm" variant="subtle" color="gray" loading={loading} onClick={() => void load()}>
              <IconRefresh size={14} />
            </ActionIcon>
          </Tooltip>
        </Group>
      </div>

      <Group gap="xs" mb="xs" wrap="wrap">
        <TextInput
          size="xs"
          style={{ flex: '1 1 200px' }}
          placeholder="Пошук за клієнтом, телефоном або обробкою…"
          leftSection={<IconSearch size={14} />}
          rightSection={search ? <CloseButton size="xs" onClick={() => setSearch('')} /> : null}
          value={search}
          onChange={(e) => setSearch(e.currentTarget.value)}
        />
        <SegmentedControl
          size="xs"
          value={scope}
          onChange={(v) => setScope(v as 'due' | 'pending' | 'upcoming' | 'done')}
          data={[
            { value: 'due', label: `На сьогодні (${dueCount})` },
            { value: 'pending', label: `Усі відкриті (${data?.totalPendingCount ?? 0})` },
            { value: 'upcoming', label: `На майбутнє (${data?.upcomingCount ?? 0})` },
            { value: 'done', label: 'Архів' },
          ]}
        />
      </Group>

      {!data || data.items.length === 0 ? (
        <div className="pos-cart-empty pos-cart-empty-compact">
          <IconCalendarEvent size={24} stroke={1.5} />
          <Text size="xs" c="dimmed" mt={4}>
            {scope === 'due'
              ? 'На сьогодні немає прострочених чи термінових нагадувань.'
              : 'Нагадувань у цій категорії поки немає.'}
          </Text>
        </div>
      ) : (
        <div className="pos-recent-list">
          {data.items.map((item) => {
            const isOverdue = item.status === 'pending' && item.daysUntil < 0
            const isToday = item.status === 'pending' && item.daysUntil === 0
            const dateChipTone = isOverdue ? 'danger' : isToday ? 'warning' : item.status === 'done' ? 'success' : 'neutral'
            const dateChipText =
              item.status === 'done'
                ? `Виконано · ${formatPosDateTime(item.remindOn, null)}`
                : item.status === 'cancelled'
                  ? 'Скасовано'
                  : isOverdue
                    ? `Прострочено на ${Math.abs(item.daysUntil)} дн. (${formatPosDateTime(item.remindOn, null)})`
                    : isToday
                      ? `Сьогодні (${formatPosDateTime(item.remindOn, null)})`
                      : `Через ${item.daysUntil} дн. (${formatPosDateTime(item.remindOn, null)})`

            return (
              <div
                key={item.id}
                className="pos-reminder-row"
                data-urgent={isOverdue ? 'overdue' : isToday ? 'today' : undefined}
              >
                <div className="pos-reminder-head">
                  <div style={{ minWidth: 0 }}>
                    <Group gap={6} wrap="wrap">
                      <Text size="sm" fw={700}>{item.clientName}</Text>
                      {item.phone ? (
                        <a href={`tel:${item.phone}`} className="pos-reminder-phone">
                          <IconPhone size={12} /> {item.phone}
                        </a>
                      ) : null}
                      <TableChip tone={dateChipTone} value={dateChipText} />
                      {item.intervalDays ? (
                        <TableChip tone="neutral" value={`кожні ${item.intervalDays} дн.`} />
                      ) : null}
                      {item.saleNumber ? (
                        <TableChip tone="document" value={`Чек ${item.saleNumber}`} />
                      ) : null}
                    </Group>
                    <Text size="xs" fw={600} mt={4}>{item.title}</Text>
                    {item.note ? (
                      <Text size="xs" c="dimmed" mt={2}>{item.note}</Text>
                    ) : null}
                  </div>
                </div>

                {item.status === 'pending' && canEdit ? (
                  <Group gap={6} mt={8} wrap="wrap">
                    <Button
                      size="compact-xs"
                      variant="default"
                      leftSection={<IconCheck size={13} />}
                      loading={busyId === item.id}
                      onClick={() => void handleComplete(item, false)}
                    >
                      Готово
                    </Button>
                    <Button
                      size="compact-xs"
                      variant="filled"
                      leftSection={<IconRepeat size={13} />}
                      loading={busyId === item.id}
                      onClick={() => void handleComplete(item, true)}
                    >
                      Готово і повторити ({item.intervalDays ?? 14} дн.)
                    </Button>
                    <Tooltip label="Відкласти на 3 дні">
                      <Button
                        size="compact-xs"
                        variant="default"
                        leftSection={<IconClockPause size={13} />}
                        disabled={busyId === item.id}
                        onClick={() => void handleSnooze(item, 3)}
                      >
                        +3 дн.
                      </Button>
                    </Tooltip>
                    <Tooltip label="Відкласти на 7 днів">
                      <Button
                        size="compact-xs"
                        variant="default"
                        disabled={busyId === item.id}
                        onClick={() => void handleSnooze(item, 7)}
                      >
                        +7 дн.
                      </Button>
                    </Tooltip>
                    <ActionIcon
                      size="sm"
                      variant="subtle"
                      color="gray"
                      aria-label="Редагувати нагадування"
                      onClick={() => setEditing(item)}
                    >
                      <IconPencil size={13} />
                    </ActionIcon>
                    <ActionIcon
                      size="sm"
                      variant="subtle"
                      color="red"
                      aria-label="Скасувати нагадування"
                      onClick={() => void handleCancel(item)}
                    >
                      <IconTrash size={13} />
                    </ActionIcon>
                  </Group>
                ) : null}
              </div>
            )
          })}
        </div>
      )}

      <PosReminderEditorModal
        opened={editing !== null}
        editing={editing}
        onClose={() => setEditing(null)}
        onSaved={() => void load()}
      />
    </section>
  )
}
