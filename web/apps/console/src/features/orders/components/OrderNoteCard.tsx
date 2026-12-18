import { Alert, Button, Group, Text, Textarea } from '@mantine/core'
import { IconAlertTriangle, IconFileInvoice, IconPencil } from '@tabler/icons-react'
import { useState } from 'react'
import { usePermissions } from '@/features/auth'
import { withCsrf } from '@/shared/api/csrf'
import { NETWORK_ERROR, problemMessage } from '@/shared/api/problem'
import { PermissionKeys } from '@/shared/auth/permissionKeys'
import { notifySuccess } from '@/shared/ui/notify'
import { updateInvoiceTask, saveOrderNote, type ConsoleOrder } from '../api/orderDetailApi'
import { OrderCard, OrderCardBody } from './OrderCard'

const NOTE_LIMIT = 1000

type OrderNoteCardProps = {
  order: ConsoleOrder
  onSaved: (order: ConsoleOrder) => void
}

export function OrderNoteCard({ order, onSaved }: OrderNoteCardProps) {
  const { can } = usePermissions()
  const canEdit = can(PermissionKeys.Orders.ChangeStatus)
  const note = order.internalNote ?? ''
  const [draft, setDraft] = useState<string | null>(null)
  const [original, setOriginal] = useState('')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const editing = draft !== null

  const [updating, setUpdating] = useState(false)
  const [confirming, setConfirming] = useState(false)
  const showInvoice = order.status !== 'cancelled' && (order.invoiceRequested || canEdit)
  if (!canEdit && !note && !showInvoice) return null

  async function updateInvoice() {
    const sent = Boolean(order.invoiceRequested)
    setUpdating(true)
    setError(null)
    try {
      const result = await withCsrf(headers => updateInvoiceTask(headers, order.number, sent))
      if (!result.data) return setError(problemMessage(result.error, 'Не вдалося оновити завдання.'))
      onSaved(result.data)
      setConfirming(false)
      notifySuccess(sent ? 'Рахунок позначено як надісланий.' : 'Завдання додано.')
    } catch {
      setError(NETWORK_ERROR)
    } finally {
      setUpdating(false)
    }
  }

  async function save() {
    if (draft === null) return
    const value = draft.trim()
    setBusy(true)
    setError(null)
    try {
      const result = await withCsrf((headers) => saveOrderNote(headers, order.number, value, original))
      if (result.response.ok) {
        onSaved(result.data ?? { ...order, internalNote: value || null })
        setDraft(null)
        notifySuccess(value ? 'Нотатку збережено.' : 'Нотатку видалено.')
      } else {
        setError(problemMessage(result.error, 'Нотатку не збережено.'))
      }
    } catch {
      setError(NETWORK_ERROR)
    } finally {
      setBusy(false)
    }
  }

  return (
    <OrderCard
      icon={IconPencil}
      className="order-area-note order-no-print"
      title="Нотатка для працівників"
      aside={
        canEdit && !editing ? (
          <Button variant="subtle" size="compact-sm" leftSection={<IconPencil size={14} stroke={1.8} />} onClick={() => { setOriginal(note); setDraft(note) }}>
            {note ? 'Змінити' : 'Додати'}
          </Button>
        ) : null
      }
    >
      <OrderCardBody>
        {showInvoice && (order.invoiceSentAt ? (
          <Text size="sm" c="green" mb="sm">Рахунок надіслано · {new Date(order.invoiceSentAt).toLocaleString('uk-UA', { timeZone: 'Europe/Kyiv' })}</Text>
        ) : order.invoiceRequested ? (
          <Alert color="orange" title="Надіслати рахунок на оплату" mb="sm">
            {order.email && <Text size="sm" style={{ overflowWrap: 'anywhere' }}>{order.email}</Text>}
            {canEdit && (confirming ? (
              <>
                <Text size="sm">Ви вже надіслали рахунок покупцю? Ця дія лише закриє завдання.</Text>
                <Group mt="xs" gap="xs">
                  <Button size="xs" loading={updating} onClick={updateInvoice}>Так, надіслано</Button>
                  <Button size="xs" variant="default" disabled={updating} onClick={() => setConfirming(false)}>Назад</Button>
                </Group>
              </>
            ) : (
              <Button mt="xs" size="xs" onClick={() => setConfirming(true)}>Позначити як надісланий</Button>
            ))}
          </Alert>
        ) : (
          <Button
            size="compact-sm"
            mb="sm"
            leftSection={<IconFileInvoice size={14} stroke={1.8} />}
            loading={updating}
            onClick={updateInvoice}
          >
            Додати запит на рахунок
          </Button>
        ))}
        {editing ? (
          <form
            onSubmit={(event) => {
              event.preventDefault()
              void save()
            }}
          >
            <Textarea
              label="Нотатка"
              description="Покупець цю нотатку не бачить."
              autosize
              minRows={3}
              maxRows={10}
              maxLength={NOTE_LIMIT}
              value={draft}
              disabled={busy}
              autoFocus
              onChange={(event) => setDraft(event.currentTarget.value)}
            />
            <Group justify="space-between" mt="xs" gap={8}>
              <Text size="xs" c="dimmed" className="order-note-counter">
                {draft.length} / {NOTE_LIMIT}
              </Text>
              <Group gap={8}>
                <Button
                  variant="default"
                  size="xs"
                  disabled={busy}
                  onClick={() => {
                    setDraft(null)
                    setError(null)
                  }}
                >
                  Скасувати
                </Button>
                <Button type="submit" size="xs" loading={busy} disabled={draft.trim() === note.trim()}>
                  Зберегти нотатку
                </Button>
              </Group>
            </Group>
          </form>
        ) : note ? (
          <p className="order-note-text">{note}</p>
        ) : (
          <Text size="sm" c="dimmed">
            Нотатки ще немає. Тут можна записати домовленості з покупцем, він їх не побачить.
          </Text>
        )}
        {error ? (
          <Alert mt="sm" color="red" variant="light" icon={<IconAlertTriangle size={16} />} role="alert">
            {error}
          </Alert>
        ) : null}
      </OrderCardBody>
    </OrderCard>
  )
}
