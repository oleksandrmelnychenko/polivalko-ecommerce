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
  TextInput,
  Tooltip,
} from '@mantine/core'
import {
  IconBellRinging,
  IconDiscount,
  IconPencil,
  IconPhone,
  IconPlus,
  IconSearch,
  IconUser,
  IconUserPlus,
  IconWallet,
  IconX,
} from '@tabler/icons-react'
import { memo, useEffect, useRef, useState } from 'react'
import { withCsrf } from '@/shared/api/csrf'
import { problemMessage } from '@/shared/api/problem'
import { TableChip } from '@/shared/ui/TableChip'
import { notifyError, notifySuccess } from '@/shared/ui/notify'
import {
  createPosClient,
  lookupPosClients,
  updatePosClient,
  type PosClient,
} from './posApi'
import { formatPosMoney } from './posPrint'
import { toPosDiscount } from './posNumberInput'

type PosClientPhoneCardProps = {
  selectedClient: PosClient | null
  canEditClients: boolean
  onSelectClient: (client: PosClient | null) => void
  onOpenDebtRepayment: (partnerId: string) => void
  onOpenClientReminders: (client: PosClient) => void
  forceOpenNonce?: number
}

export const PosClientPhoneCard = memo(function PosClientPhoneCard({
  selectedClient,
  canEditClients,
  onSelectClient,
  onOpenDebtRepayment,
  onOpenClientReminders,
  forceOpenNonce,
}: PosClientPhoneCardProps) {
  const [phoneInputOpen, setPhoneInputOpen] = useState(false)
  const [searchQuery, setSearchQuery] = useState('')
  const [results, setResults] = useState<PosClient[]>([])
  const [loading, setLoading] = useState(false)
  const [dropdownOpen, setDropdownOpen] = useState(false)

  // Quick create / edit client modal
  const [editorMode, setEditorMode] = useState<'create' | 'edit' | null>(null)
  const [formTitle, setFormTitle] = useState('')
  const [formPhone, setFormPhone] = useState('')
  const [formDiscount, setFormDiscount] = useState<number | string>(0)
  const [formKind, setFormKind] = useState<'individual' | 'juridical'>('individual')
  const [formNote, setFormNote] = useState('')
  const [formBusy, setFormBusy] = useState(false)
  const [formError, setFormError] = useState('')

  const inputRef = useRef<HTMLInputElement>(null)
  const wrapRef = useRef<HTMLDivElement>(null)

  const [prevForceOpenNonce, setPrevForceOpenNonce] = useState(forceOpenNonce)
  if (forceOpenNonce && forceOpenNonce !== prevForceOpenNonce) {
    setPrevForceOpenNonce(forceOpenNonce)
    setPhoneInputOpen(true)
    setDropdownOpen(true)
  }

  useEffect(() => {
    if (forceOpenNonce && forceOpenNonce > 0) {
      const timer = window.setTimeout(() => inputRef.current?.focus(), 40)
      return () => window.clearTimeout(timer)
    }
  }, [forceOpenNonce])

  useEffect(() => {
    const onPointerDown = (e: MouseEvent) => {
      if (wrapRef.current && !wrapRef.current.contains(e.target as Node)) {
        setDropdownOpen(false)
      }
    }
    document.addEventListener('mousedown', onPointerDown)
    return () => document.removeEventListener('mousedown', onPointerDown)
  }, [])

  useEffect(() => {
    if (!phoneInputOpen) return
    const controller = new AbortController()
    const trimmed = searchQuery.trim()
    const timer = window.setTimeout(async () => {
      setLoading(true)
      try {
        const res = await lookupPosClients(trimmed, controller.signal)
        if (!controller.signal.aborted && res.data) {
          setResults(res.data)
        }
      } catch {
        // Ignore aborted lookup.
      } finally {
        if (!controller.signal.aborted) setLoading(false)
      }
    }, trimmed ? 150 : 0)

    return () => {
      window.clearTimeout(timer)
      controller.abort()
    }
  }, [phoneInputOpen, searchQuery])

  const openCreateModal = (prefillRaw?: string) => {
    const prefill = (prefillRaw ?? searchQuery).trim()
    const looksLikePhone = /^[\d+\s()-]{5,}$/.test(prefill)
    setFormTitle(looksLikePhone ? '' : prefill)
    setFormPhone(looksLikePhone ? prefill : '')
    setFormDiscount(0)
    setFormKind('individual')
    setFormNote('')
    setFormError('')
    setEditorMode('create')
    setDropdownOpen(false)
  }

  const openEditModal = (client: PosClient) => {
    setFormTitle(client.title)
    setFormPhone(client.phone ?? '')
    setFormDiscount(client.discountPercent ?? 0)
    setFormKind(client.kind === 'juridical' ? 'juridical' : 'individual')
    setFormNote(client.note ?? '')
    setFormError('')
    setEditorMode('edit')
  }

  const pickClient = (client: PosClient) => {
    onSelectClient(client)
    setPhoneInputOpen(false)
    setDropdownOpen(false)
    setSearchQuery('')
  }

  const handleEnterPick = () => {
    if (results.length === 1) {
      pickClient(results[0])
      return
    }
    const digits = searchQuery.replace(/\D/g, '')
    if (digits.length >= 9) {
      const exact = results.find((c) => {
        const cDigits = (c.phone ?? '').replace(/\D/g, '')
        return cDigits.endsWith(digits.slice(-9))
      })
      if (exact) {
        pickClient(exact)
      }
    }
  }

  const handleSaveClient = async () => {
    if (formBusy) return
    setFormBusy(true)
    setFormError('')
    try {
      const normalizedDiscount = toPosDiscount(formDiscount)

      if (editorMode === 'create') {
        if (!formTitle.trim()) {
          setFormError('Вкажіть ім’я або назву клієнта.')
          return
        }
        const res = await withCsrf((headers) =>
          createPosClient(headers, {
            id: crypto.randomUUID(),
            title: formTitle.trim(),
            phone: formPhone.trim() || null,
            discountPercent: normalizedDiscount,
            kind: formKind,
            note: formNote.trim() || null,
          }),
        )
        if (!res.data) {
          setFormError(problemMessage(res.error, 'Не вдалося додати клієнта.'))
          return
        }
        notifySuccess(
          `Клієнта «${res.data.title}» додано${res.data.discountPercent > 0 ? ` · знижка ${res.data.discountPercent}%` : ''}.`,
        )
        onSelectClient(res.data)
        setPhoneInputOpen(false)
        setSearchQuery('')
        setEditorMode(null)
      } else if (editorMode === 'edit' && selectedClient) {
        const res = await withCsrf((headers) =>
          updatePosClient(headers, selectedClient.id, {
            phone: formPhone.trim() || null,
            discountPercent: normalizedDiscount,
            note: formNote.trim() || null,
          }),
        )
        if (!res.data) {
          setFormError(problemMessage(res.error, 'Не вдалося оновити дані клієнта.'))
          return
        }
        notifySuccess(`Дані клієнта «${res.data.title}» оновлено.`)
        onSelectClient(res.data)
        setEditorMode(null)
      }
    } catch {
      const msg = 'Немає зв’язку із сервером.'
      setFormError(msg)
      notifyError(msg)
    } finally {
      setFormBusy(false)
    }
  }

  return (
    <div className="pos-client-box" ref={wrapRef}>
      {selectedClient ? (
        <div className="pos-client-selected">
          <div className="pos-client-selected-head">
            <div className="pos-client-selected-info">
              <div className="pos-client-selected-name">
                <IconUser size={14} />
                <span>{selectedClient.title}</span>
              </div>
              <div className="pos-client-selected-meta">
                {selectedClient.phone ? (
                  <span className="pos-client-phone-text">
                    <IconPhone size={12} /> {selectedClient.phone}
                  </span>
                ) : (
                  <span className="pos-client-phone-text">Без телефону</span>
                )}
                {selectedClient.discountPercent > 0 ? (
                  <TableChip tone="success" value={`Знижка ${selectedClient.discountPercent}%`} />
                ) : null}
              </div>
            </div>

            <Group gap={4} wrap="nowrap">
              {canEditClients ? (
                <Tooltip label="Змінити телефон / знижку">
                  <ActionIcon
                    size="xs"
                    variant="subtle"
                    color="gray"
                    aria-label="Змінити телефон і знижку клієнта"
                    onClick={() => openEditModal(selectedClient)}
                  >
                    <IconPencil size={13} />
                  </ActionIcon>
                </Tooltip>
              ) : null}
              <Tooltip label="Інший клієнт (ввести телефон)">
                <ActionIcon
                  size="xs"
                  variant="subtle"
                  color="gray"
                  aria-label="Змінити клієнта"
                  onClick={() => {
                    setPhoneInputOpen(true)
                    setDropdownOpen(true)
                    window.setTimeout(() => inputRef.current?.focus(), 30)
                  }}
                >
                  <IconSearch size={13} />
                </ActionIcon>
              </Tooltip>
              <Tooltip label="Прибрати клієнта (продаж без клієнта)">
                <ActionIcon
                  size="xs"
                  variant="subtle"
                  color="red"
                  aria-label="Зняти клієнта"
                  onClick={() => onSelectClient(null)}
                >
                  <IconX size={13} />
                </ActionIcon>
              </Tooltip>
            </Group>
          </div>

          {selectedClient.totalDebt > 0 || selectedClient.dueRemindersCount > 0 ? (
            <div className="pos-client-alerts">
              {selectedClient.totalDebt > 0 ? (
                <button
                  type="button"
                  className="pos-client-alert-pill is-debt"
                  onClick={() => onOpenDebtRepayment(selectedClient.id)}
                >
                  <IconWallet size={13} />
                  <span>Борг: {formatPosMoney(selectedClient.totalDebt)} ₴ · Оплатити</span>
                </button>
              ) : null}
              {selectedClient.dueRemindersCount > 0 ? (
                <button
                  type="button"
                  className="pos-client-alert-pill is-reminder"
                  onClick={() => onOpenClientReminders(selectedClient)}
                >
                  <IconBellRinging size={13} />
                  <span>Нагадати клієнту ({selectedClient.dueRemindersCount})</span>
                </button>
              ) : null}
            </div>
          ) : null}
        </div>
      ) : null}

      {!selectedClient && !phoneInputOpen ? (
        <div className="pos-client-trigger-row">
          <button
            type="button"
            className="pos-client-trigger-btn"
            onClick={() => {
              setPhoneInputOpen(true)
              setDropdownOpen(true)
              window.setTimeout(() => inputRef.current?.focus(), 30)
            }}
          >
            <IconPhone size={14} className="pos-row-icon" aria-hidden="true" />
            <span className="pos-client-trigger-label">Телефон клієнта</span>
            <span className="pos-client-trigger-hint">знижка / борг</span>
          </button>
          {canEditClients ? (
            <Tooltip label="Додати нового клієнта">
              <ActionIcon
                size={32}
                radius="md"
                variant="default"
                className="pos-client-add-btn"
                aria-label="Новий клієнт"
                onClick={() => openCreateModal('')}
              >
                <IconUserPlus size={15} />
              </ActionIcon>
            </Tooltip>
          ) : null}
        </div>
      ) : null}

      {phoneInputOpen ? (
        <div className="pos-client-search-wrap">
          <Group gap={6} wrap="nowrap">
            <TextInput
              ref={inputRef}
              size="xs"
              style={{ flex: 1 }}
              placeholder="Телефон або ім’я клієнта…"
              leftSection={<IconPhone size={14} />}
              rightSection={
                searchQuery ? (
                  <CloseButton
                    size="xs"
                    aria-label="Очистити"
                    onClick={() => {
                      setSearchQuery('')
                      inputRef.current?.focus()
                    }}
                  />
                ) : null
              }
              value={searchQuery}
              onFocus={() => setDropdownOpen(true)}
              onChange={(e) => {
                setSearchQuery(e.currentTarget.value)
                setDropdownOpen(true)
              }}
              onKeyDown={(e) => {
                if (e.key === 'Enter') {
                  e.preventDefault()
                  handleEnterPick()
                } else if (e.key === 'Escape') {
                  setDropdownOpen(false)
                  setPhoneInputOpen(false)
                }
              }}
            />
            {canEditClients ? (
              <Tooltip label="Створити нового клієнта">
                <ActionIcon
                  size="sm"
                  variant="default"
                  aria-label="Створити клієнта"
                  onClick={() => openCreateModal(searchQuery)}
                >
                  <IconPlus size={15} />
                </ActionIcon>
              </Tooltip>
            ) : null}
            <ActionIcon
              size="sm"
              variant="subtle"
              color="gray"
              aria-label="Закрити пошук клієнта"
              onClick={() => {
                setPhoneInputOpen(false)
                setDropdownOpen(false)
              }}
            >
              <IconX size={14} />
            </ActionIcon>
          </Group>

          {dropdownOpen ? (
            <div className="pos-client-dropdown" role="listbox" aria-label="Клієнти">
              {loading && results.length === 0 ? (
                <Text size="xs" c="dimmed" p="xs">Пошук клієнтів…</Text>
              ) : results.length === 0 ? (
                <div className="pos-client-dropdown-empty">
                  <Text size="xs" c="dimmed">Клієнта не знайдено</Text>
                  {canEditClients ? (
                    <Button
                      size="compact-xs"
                      variant="default"
                      leftSection={<IconUserPlus size={13} />}
                      onClick={() => openCreateModal(searchQuery)}
                    >
                      Додати клієнта{searchQuery.trim() ? ` «${searchQuery.trim()}»` : ''}
                    </Button>
                  ) : null}
                </div>
              ) : (
                results.map((client) => (
                  <button
                    key={client.id}
                    type="button"
                    role="option"
                    aria-selected={selectedClient?.id === client.id}
                    className="pos-client-option"
                    onClick={() => pickClient(client)}
                  >
                    <div className="pos-client-option-main">
                      <strong>{client.title}</strong>
                      <small>
                        {client.phone || 'Без телефону'}
                        {client.totalDebt > 0 ? ` · Борг ${formatPosMoney(client.totalDebt)} ₴` : ''}
                      </small>
                    </div>
                    <Group gap={4} wrap="nowrap">
                      {client.discountPercent > 0 ? (
                        <TableChip tone="success" value={`−${client.discountPercent}%`} />
                      ) : null}
                      {client.dueRemindersCount > 0 ? (
                        <TableChip tone="warning" value={`🔔 ${client.dueRemindersCount}`} />
                      ) : null}
                    </Group>
                  </button>
                ))
              )}
            </div>
          ) : null}
        </div>
      ) : null}

      <Modal
        className="pos-modal"
        opened={editorMode !== null}
        onClose={() => !formBusy && setEditorMode(null)}
        title={
          <Group gap="xs">
            <IconUserPlus size={18} />
            <Text fw={700}>
              {editorMode === 'create' ? 'Новий клієнт' : `Телефон і знижка · ${selectedClient?.title ?? ''}`}
            </Text>
          </Group>
        }
        size="sm"
        radius="lg"
        centered
      >
        <Stack gap="sm">
          {editorMode === 'create' ? (
            <>
              <TextInput
                label="Ім’я клієнта або назва компанії"
                placeholder="Наприклад: Іван Петренко або ФОП Коваленко"
                required
                maxLength={300}
                value={formTitle}
                onChange={(e) => setFormTitle(e.currentTarget.value)}
              />
              <SegmentedControl
                size="xs"
                fullWidth
                value={formKind}
                onChange={(v) => setFormKind(v as 'individual' | 'juridical')}
                data={[
                  { value: 'individual', label: 'Приватна особа' },
                  { value: 'juridical', label: 'Компанія або ФОП' },
                ]}
              />
            </>
          ) : null}

          <TextInput
            label="Номер телефону"
            placeholder="+380 67 123 45 67"
            description="За цим номером у касі автоматично підтягуватиметься знижка"
            leftSection={<IconPhone size={15} />}
            maxLength={32}
            value={formPhone}
            onChange={(e) => setFormPhone(e.currentTarget.value)}
          />

          <Stack gap={6}>
            <NumberInput
              size="xs"
              hideControls
              label="Постійна знижка, %"
              min={0}
              max={50}
              allowNegative={false}
              decimalScale={2}
              suffix="%"
              leftSection={<IconDiscount size={15} />}
              value={formDiscount}
              onChange={setFormDiscount}
            />
            <Group gap={6}>
              {[0, 3, 5, 7, 10, 15].map((pct) => (
                <Button
                  key={pct}
                  size="compact-xs"
                  variant={toPosDiscount(formDiscount) === pct ? 'filled' : 'default'}
                  color="dark"
                  onClick={() => setFormDiscount(pct)}
                >
                  {pct}%
                </Button>
              ))}
            </Group>
          </Stack>

          <TextInput
            label="Примітка (необов’язково)"
            placeholder="Напр.: постійний клієнт, ділянка в Бучі…"
            maxLength={500}
            value={formNote}
            onChange={(e) => setFormNote(e.currentTarget.value)}
          />

          {formError ? (
            <Alert color="red" variant="light" p="xs">
              <Text size="xs">{formError}</Text>
            </Alert>
          ) : null}

          <Group justify="flex-end" gap="xs" mt="xs">
            <Button variant="default" disabled={formBusy} onClick={() => setEditorMode(null)}>
              Скасувати
            </Button>
            <Button loading={formBusy} onClick={() => void handleSaveClient()}>
              {editorMode === 'create' ? 'Зберегти і вибрати' : 'Зберегти'}
            </Button>
          </Group>
        </Stack>
      </Modal>
    </div>
  )
})
