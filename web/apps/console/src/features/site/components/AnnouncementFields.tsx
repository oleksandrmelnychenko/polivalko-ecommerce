import { ActionIcon, Button, Group, SimpleGrid, Stack, Switch, Text, TextInput } from '@mantine/core'
import { IconArrowRight, IconPlus, IconTrash, IconX } from '@tabler/icons-react'
import { useEffect, useState } from 'react'
import { AppDateInput } from '@/shared/ui/AppDateInput'
import { TableChip } from '@/shared/ui/TableChip'
import { fieldError, type FieldErrors } from '@/shared/lib/useSaveForm'
import {
  ANNOUNCEMENT_THEMES,
  LIMITS,
  moveItem,
  newAnnouncementRow,
  type AnnouncementRow,
  type AnnouncementTheme,
} from '../lib/homeSettings'
import { periodEnd, periodLabel, periodStart, periodState } from '../lib/period'
import { MoveButtons } from './MoveButtons'

type AnnouncementFieldsProps = {
  items: AnnouncementRow[]
  errors: FieldErrors
  onChange: (items: AnnouncementRow[]) => void
  onClearField: (...path: (string | number)[]) => void
}

const ROW_STATUS = {
  off: { tone: 'neutral', label: 'Вимкнено' },
  scheduled: { tone: 'warning', label: 'Заплановано' },
  ended: { tone: 'neutral', label: 'Період минув' },
  live: { tone: 'success', label: 'Показується' },
} as const

export function AnnouncementFields({
  items,
  errors,
  onChange,
  onClearField,
}: AnnouncementFieldsProps) {
  const [selectedId, setSelectedId] = useState<string>(() => items[0]?.id ?? '')

  useEffect(() => {
    if (!items.some((item) => item.id === selectedId) && items[0]) {
      setSelectedId(items[0].id)
    }
  }, [items, selectedId])

  const selectedIndex = Math.max(0, items.findIndex((item) => item.id === selectedId))
  const value = items[selectedIndex] ?? items[0]

  if (!value) return null

  function set(patch: Partial<AnnouncementRow>, field: string) {
    onChange(
      items.map((item, idx) => {
        if (idx === selectedIndex) return { ...item, ...patch }
        if (patch.isActive === true && item.isActive) return { ...item, isActive: false }
        return item
      }),
    )
    onClearField('announcements', selectedIndex, field)
    onClearField('announcement', field)
  }

  function addRow() {
    if (items.length >= LIMITS.announcements) return
    const next = newAnnouncementRow({ isActive: false, theme: 'promo', dismissible: value.dismissible })
    onChange([...items, next])
    setSelectedId(next.id)
  }

  function removeRow(index: number) {
    if (items.length <= 1) {
      const blank = newAnnouncementRow({ isActive: false })
      onChange([blank])
      setSelectedId(blank.id)
      return
    }
    const next = items.filter((_, idx) => idx !== index)
    onChange(next)
    if (items[index]?.id === selectedId) {
      setSelectedId(next[Math.max(0, index - 1)]?.id ?? next[0]?.id ?? '')
    }
  }

  function reorderRow(index: number, delta: number) {
    onChange(moveItem(items, index, delta))
  }

  function toggleRowActive(index: number, nextChecked: boolean) {
    onChange(
      items.map((item, idx) => {
        if (idx === index) return { ...item, isActive: nextChecked }
        if (nextChecked && item.isActive) return { ...item, isActive: false }
        return item
      }),
    )
    onClearField('announcements', index, 'text')
  }

  function rowError(field: string) {
    return fieldError(errors, 'announcements', selectedIndex, field) || (selectedIndex === 0 ? fieldError(errors, 'announcement', field) : undefined)
  }

  const previewText = value.text.trim()
  const previewBadge = value.badge.trim()
  const previewLink = value.link.trim()
  const previewButton = value.buttonLabel.trim() || 'Переглянути'

  return (
    <>
      <section className="app-split-card" aria-label="Текст і період">
        <header className="app-split-card-head">
          <Group gap={8}>
            <h3>Текст і період</h3>
            {items.length > 1 ? <TableChip value={`Оголошення ${selectedIndex + 1} з ${items.length}`} /> : null}
          </Group>
        </header>

        <Stack gap="sm">
          <div className="site-inline" style={{ justifyContent: 'space-between', flexWrap: 'wrap', gap: 12 }}>
            <Switch
              label="Увімкнути оголошення"
              checked={value.isActive}
              onChange={(event) => {
                const nextChecked = event.currentTarget.checked
                set({ isActive: nextChecked }, 'isActive')
              }}
            />
            <Switch
              label="Дозволити закривати (×)"
              checked={value.dismissible}
              onChange={(event) => {
                const nextChecked = event.currentTarget.checked
                set({ dismissible: nextChecked }, 'dismissible')
              }}
            />
          </div>

          <div>
            <Text size="xs" fw={600} mb={6}>Стиль смуги</Text>
            <div className="site-theme-swatches" role="radiogroup" aria-label="Стиль смуги">
              {ANNOUNCEMENT_THEMES.map((t) => {
                const active = value.theme === t.value
                return (
                  <button
                    key={t.value}
                    type="button"
                    role="radio"
                    aria-checked={active}
                    className="site-theme-swatch"
                    data-theme={t.value}
                    data-active={active || undefined}
                    onClick={() => set({ theme: t.value as AnnouncementTheme }, 'theme')}
                  >
                    <span className="site-theme-dot" aria-hidden="true" />
                    <span>{t.label}</span>
                  </button>
                )
              })}
            </div>
          </div>

          <SimpleGrid cols={{ base: 1, xs: 2 }} spacing="md" verticalSpacing="sm">
            <TextInput
              label="Короткий бейдж"
              placeholder="АКЦІЯ -25%"
              description={`Необов’язково, до ${LIMITS.announcementBadge} символів`}
              value={value.badge}
              maxLength={LIMITS.announcementBadge}
              error={rowError('badge')}
              onChange={(event) => set({ badge: event.currentTarget.value }, 'badge')}
            />
            <TextInput
              label="Текст кнопки переходу"
              placeholder="Переглянути"
              description={`Показується, якщо є посилання (до ${LIMITS.announcementButton} символів)`}
              value={value.buttonLabel}
              maxLength={LIMITS.announcementButton}
              error={rowError('buttonLabel')}
              onChange={(event) => set({ buttonLabel: event.currentTarget.value }, 'buttonLabel')}
            />
          </SimpleGrid>

          <TextInput
            label="Текст"
            placeholder="Сезон поливу відкрито: знижки до -25% на автополив та шланги"
            description={`До ${LIMITS.announcementText} символів`}
            value={value.text}
            maxLength={LIMITS.announcementText}
            error={rowError('text')}
            onChange={(event) => set({ text: event.currentTarget.value }, 'text')}
          />
          <TextInput
            label="Посилання"
            placeholder="/sale"
            description="Шлях на сайті (напр. /sale або /catalog/poliv) або повна адреса. Необов’язково."
            value={value.link}
            maxLength={LIMITS.link}
            spellCheck={false}
            autoComplete="off"
            error={rowError('link')}
            onChange={(event) => set({ link: event.currentTarget.value }, 'link')}
          />
          <SimpleGrid cols={{ base: 1, xs: 2 }} spacing="md" verticalSpacing="sm">
            <AppDateInput
              label="Показувати з"
              description="Без дати — одразу після збереження."
              value={value.from}
              max={value.to || undefined}
              error={rowError('startsAt')}
              onChange={(from) => set({ from }, 'startsAt')}
            />
            <AppDateInput
              label="Показувати до"
              description="Включно. Без дати — безстроково."
              value={value.to}
              min={value.from || undefined}
              error={rowError('endsAt')}
              onChange={(to) => set({ to }, 'endsAt')}
            />
          </SimpleGrid>
          <div className="site-announcement-preview" data-theme={value.theme} aria-label="Як виглядатиме смуга">
            {previewBadge ? (
              <span className="site-announcement-badge">{previewBadge}</span>
            ) : (
              <span className="site-announcement-dot" aria-hidden="true" />
            )}
            <span className="site-announcement-text" style={previewText ? undefined : { opacity: 0.72 }}>
              {previewText || 'Приклад тексту оголошення на сайті'}
            </span>
            {previewLink ? (
              <span className="site-announcement-cta">
                {previewButton}
                <IconArrowRight size={13} stroke={2.2} aria-hidden="true" />
              </span>
            ) : null}
            {value.dismissible ? <IconX className="site-announcement-close" size={14} stroke={2} aria-hidden="true" /> : null}
          </div>
        </Stack>
      </section>

      <section className="app-split-card" aria-label="Список оголошень">
        <header className="app-split-card-head site-announce-list-head">
          <Group gap={8}>
            <h3>Список оголошень</h3>
            <TableChip value={`${items.length} / ${LIMITS.announcements}`} />
          </Group>
          <Group gap="sm" wrap="wrap">
            <Button
              type="button"
              size="xs"
              variant="default"
              leftSection={<IconPlus size={14} stroke={2} />}
              disabled={items.length >= LIMITS.announcements}
              onClick={addRow}
            >
              Додати оголошення
            </Button>
          </Group>
        </header>

        <p className="site-home-note">
          Можна зберігати кілька заготовок оголошень, але активним на сайті є лише одне — увімкнення нового автоматично вимикає попереднє. Клікніть рядок, щоб редагувати його вище.
        </p>

        <ol className="site-announce-list">
          {items.map((item, index) => {
            const isSelected = index === selectedIndex
            const state = periodState(item.isActive && Boolean(item.text.trim()), periodStart(item.from), periodEnd(item.to))
            const status = ROW_STATUS[state]
            const hasRowError = Boolean(
              fieldError(errors, 'announcements', index, 'text') ||
              fieldError(errors, 'announcements', index, 'link') ||
              fieldError(errors, 'announcements', index, 'endsAt'),
            )
            const periodText = item.from || item.to ? periodLabel(periodStart(item.from), periodEnd(item.to)) : 'безстроково'

            return (
              <li
                key={item.id}
                className="site-announce-row"
                data-selected={isSelected || undefined}
                data-invalid={hasRowError || undefined}
                data-off={state === 'off' || undefined}
              >
                <button
                  type="button"
                  className="site-announce-row-main"
                  onClick={() => setSelectedId(item.id)}
                >
                  <span className="site-announce-row-index">{index + 1}</span>
                  <span className="site-theme-dot" data-theme={item.theme} aria-hidden="true" />
                  <span className="site-announce-row-content">
                    <span className="site-announce-row-title">
                      {item.badge.trim() ? <span className="site-announce-row-badge">{item.badge.trim()}</span> : null}
                      <span className="site-announce-row-text">
                        {item.text.trim() || <span className="site-announce-row-empty">Нове оголошення (без тексту)</span>}
                      </span>
                    </span>
                    <span className="site-announce-row-meta">
                      <TableChip dot tone={hasRowError ? 'danger' : status.tone} value={hasRowError ? 'Помилка' : status.label} />
                      <span>{periodText}</span>
                    </span>
                  </span>
                </button>
                <div className="site-announce-row-actions">
                  <Switch
                    size="xs"
                    aria-label={`Увімкнути оголошення ${index + 1}`}
                    checked={item.isActive}
                    onChange={(event) => {
                      const nextChecked = event.currentTarget.checked
                      toggleRowActive(index, nextChecked)
                    }}
                  />
                  {items.length > 1 ? (
                    <MoveButtons index={index} count={items.length} label={`Оголошення ${index + 1}`} onMove={(delta) => reorderRow(index, delta)} />
                  ) : null}
                  <ActionIcon
                    type="button"
                    size="sm"
                    variant="subtle"
                    color="red"
                    aria-label={`Видалити оголошення ${index + 1}`}
                    onClick={() => removeRow(index)}
                  >
                    <IconTrash size={14} stroke={1.8} />
                  </ActionIcon>
                </div>
              </li>
            )
          })}
        </ol>
      </section>
    </>
  )
}
