import { Alert, Badge, Button, Group, Select, Stack, Switch, Text, TextInput } from '@mantine/core'
import { useState } from 'react'
import { withCsrf } from '@/shared/api/csrf'
import { problemMessage } from '@/shared/api/problem'
import {
  getSupplierAvailabilitySettings,
  saveSupplierAvailabilitySettings,
  type CheckoutShortagePolicy,
  type SupplierAvailabilitySettings,
} from '@/shared/api/supplierAvailability'
import { useApiQuery } from '@/shared/api/useApiQuery'
import { notifySuccess } from './notify'
import { PageState } from './PageState'

const SHORTAGE_POLICY_OPTIONS: { value: CheckoutShortagePolicy; label: string }[] = [
  {
    value: 'awaiting_confirmation',
    label: 'Очікує підтвердження менеджера (закрити онлайн-оплату до підтвердження)',
  },
  {
    value: 'allow_immediate_payment',
    label: 'Дозволяти оплату одразу в межах залишку постачальників',
  },
]

export function SupplierAvailabilitySettingsPanel({
  canSave,
  onSaved,
}: {
  canSave: boolean
  onSaved?: (next: SupplierAvailabilitySettings) => void
}) {
  const query = useApiQuery('supplier-availability-settings', () => getSupplierAvailabilitySettings())

  if (query.status !== 'ready' || !query.data) {
    return <PageState kind={query.status === 'ready' ? 'loading' : query.status} onRetry={query.reload} />
  }

  return (
    <SupplierAvailabilityFormBody
      key={JSON.stringify(query.data)}
      initial={query.data}
      canSave={canSave}
      onSaved={(next) => {
        query.setData(next)
        onSaved?.(next)
      }}
    />
  )
}

function SupplierAvailabilityFormBody({
  initial,
  canSave,
  onSaved,
}: {
  initial: SupplierAvailabilitySettings
  canSave: boolean
  onSaved: (next: SupplierAvailabilitySettings) => void
}) {
  const [enabled, setEnabled] = useState(initial.enabled)
  const [showDeliveryNoteOnShop, setShowDeliveryNoteOnShop] = useState(initial.showDeliveryNoteOnShop)
  const [defaultDeliveryNote, setDefaultDeliveryNote] = useState(initial.defaultDeliveryNote)
  const [checkoutPolicyWhenShort, setCheckoutPolicyWhenShort] = useState<CheckoutShortagePolicy>(initial.checkoutPolicyWhenShort)
  const [disallowUnprofitableOffers, setDisallowUnprofitableOffers] = useState(initial.disallowUnprofitableOffers)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')

  const dirty =
    enabled !== initial.enabled
    || showDeliveryNoteOnShop !== initial.showDeliveryNoteOnShop
    || defaultDeliveryNote.trim() !== initial.defaultDeliveryNote
    || checkoutPolicyWhenShort !== initial.checkoutPolicyWhenShort
    || disallowUnprofitableOffers !== initial.disallowUnprofitableOffers

  async function submit() {
    if (!canSave || busy) return
    const trimmedNote = defaultDeliveryNote.trim()
    if (!trimmedNote || trimmedNote.length > 120) {
      setError('Вкажіть текст примітки від 1 до 120 символів.')
      return
    }
    setBusy(true)
    setError('')
    try {
      const payload: SupplierAvailabilitySettings = {
        enabled,
        showDeliveryNoteOnShop,
        defaultDeliveryNote: trimmedNote,
        checkoutPolicyWhenShort,
        disallowUnprofitableOffers,
      }
      const res = await withCsrf((headers) => saveSupplierAvailabilitySettings(headers, payload))
      if (!res.response.ok || !res.data) {
        setError(problemMessage(res.error, 'Не вдалося зберегти налаштування наявності постачальників.'))
        return
      }
      notifySuccess('Глобальні налаштування наявності постачальників збережено.')
      onSaved(res.data)
    } catch {
      setError('Немає зв’язку із сервером. Повторіть дію.')
    } finally {
      setBusy(false)
    }
  }

  return (
    <Stack gap="sm">
      <Group justify="space-between" align="center" wrap="wrap">
        <Text size="sm" c="dimmed">
          Керує гібридною моделлю «Власний склад + Дозакупівля у постачальника» для вітрини інтернет-магазину.
        </Text>
        <Badge variant="light" color={enabled ? 'teal' : 'gray'}>
          {enabled ? 'Увімкнено' : 'Вимкнено'}
        </Badge>
      </Group>

      <section className="ledger-form-block">
        <Stack gap="sm">
          <Switch
            label="Підтягувати наявність активних постачальників на сайт"
            description="Показує товар «У наявності», коли нашого складу бракує, але є актуальна пропозиція постачальника з увімкненою позначкою «Враховувати на сайті»."
            checked={enabled}
            disabled={!canSave || busy}
            onChange={(e) => setEnabled(e.currentTarget.checked)}
          />
          <Switch
            label="Показувати примітку про термін відправлення на сайті"
            description="Виводиться поруч зі статусом «У наявності» лише тоді, коли вільний власний склад = 0."
            checked={showDeliveryNoteOnShop}
            disabled={!canSave || busy}
            onChange={(e) => setShowDeliveryNoteOnShop(e.currentTarget.checked)}
          />
          <TextInput
            label="Примітка про термін відправлення за замовчуванням"
            placeholder="відправлення 1–3 дні"
            maxLength={120}
            value={defaultDeliveryNote}
            disabled={!canSave || busy}
            onChange={(e) => setDefaultDeliveryNote(e.currentTarget.value)}
          />
          <Select
            label="Правило оформлення замовлення за нестачі на власному складі (дозакупівля)"
            allowDeselect={false}
            data={SHORTAGE_POLICY_OPTIONS}
            value={checkoutPolicyWhenShort}
            disabled={!canSave || busy}
            onChange={(v) => {
              if (v === 'awaiting_confirmation' || v === 'allow_immediate_payment') {
                setCheckoutPolicyWhenShort(v)
              }
            }}
          />
          <Switch
            label="Автозахист маржі (блокувати збиткові пропозиції)"
            description="Не враховувати пропозицію постачальника, якщо закупівельна ціна ≤ 0 або ≥ роздрібної ціни на сайті."
            checked={disallowUnprofitableOffers}
            disabled={!canSave || busy}
            onChange={(e) => setDisallowUnprofitableOffers(e.currentTarget.checked)}
          />
        </Stack>
      </section>

      {!canSave && (
        <Alert color="gray" variant="light">
          Лише перегляд: для зміни цих правил потрібні права керування магазином або редагування товарів.
        </Alert>
      )}
      {error && <Alert color="red" role="alert">{error}</Alert>}
      {canSave && (
        <Group justify="flex-end">
          <Button type="button" onClick={() => void submit()} loading={busy} disabled={!dirty}>
            Зберегти правила вітрини
          </Button>
        </Group>
      )}
    </Stack>
  )
}
