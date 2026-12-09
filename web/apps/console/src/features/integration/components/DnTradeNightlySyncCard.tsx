import { Alert, Button, Checkbox, Group, NumberInput, Select, Stack, Switch, Text, TextInput } from '@mantine/core'
import { IconDeviceFloppy, IconShieldCheck } from '@tabler/icons-react'
import { useState, type FormEvent } from 'react'
import { withCsrf } from '@/shared/api/csrf'
import { fieldErrors, problemMessage } from '@/shared/api/problem'
import { useApiQuery } from '@/shared/api/useApiQuery'
import { TableChip } from '@/shared/ui/TableChip'
import { notifySuccess } from '@/shared/ui/notify'
import {
  getDnTradeNightlyStockSettings,
  saveDnTradeNightlyStockSettings,
  type DnTradeNightlyStockSettings,
} from '../api/integrationApi'

const HOUR_OPTIONS = Array.from({ length: 24 }, (_, h) => ({
  value: String(h),
  label: `${String(h).padStart(2, '0')}:00 за Києвом`,
}))

export function DnTradeNightlySyncCard({ canEdit }: { canEdit: boolean }) {
  const query = useApiQuery('dntrade-nightly-stock-settings', () => getDnTradeNightlyStockSettings())

  if (query.isLoading) {
    return (
      <section className="app-split-card">
        <Text size="sm" c="dimmed">Завантаження налаштувань нічної синхронізації…</Text>
      </section>
    )
  }

  if (query.status === 'error' || query.status === 'forbidden' || !query.data) {
    return (
      <section className="app-split-card">
        <Alert color="red" variant="light">
          {problemMessage(query.problem, 'Не вдалося завантажити налаштування нічної синхронізації DNTrade.')}
        </Alert>
      </section>
    )
  }

  return (
    <DnTradeNightlySyncForm
      key={query.data.revision ?? 'initial'}
      initial={query.data}
      canEdit={canEdit}
      onSaved={(saved) => query.setData(saved)}
    />
  )
}

function DnTradeNightlySyncForm({
  initial,
  canEdit,
  onSaved,
}: {
  initial: DnTradeNightlyStockSettings
  canEdit: boolean
  onSaved: (next: DnTradeNightlyStockSettings) => void
}) {
  const [enabled, setEnabled] = useState(initial.enabled)
  const [runHourKyiv, setRunHourKyiv] = useState(String(initial.runHourKyiv))
  const [importNewProducts, setImportNewProducts] = useState(initial.importNewProducts)
  const [syncOperations, setSyncOperations] = useState(initial.syncOperations)
  const [storeId, setStoreId] = useState(initial.storeId)
  const [minProductsGuard, setMinProductsGuard] = useState<number>(initial.minProductsGuard)
  const [apiKey, setApiKey] = useState('')
  const [clearApiKey, setClearApiKey] = useState(false)
  const [saving, setSaving] = useState(false)
  const [message, setMessage] = useState<{ error: boolean; text: string } | null>(null)

  const hasKey = (initial.hasApiKey && !clearApiKey) || apiKey.trim().length > 0

  async function handleSubmit(e: FormEvent) {
    e.preventDefault()
    if (!canEdit || saving) return
    setSaving(true)
    setMessage(null)
    try {
      const result = await withCsrf((headers) =>
        saveDnTradeNightlyStockSettings(headers, {
          revision: initial.revision,
          enabled,
          runHourKyiv: Number(runHourKyiv),
          apiKey: apiKey.trim() || null,
          clearApiKey,
          storeId: storeId.trim(),
          importNewProducts,
          syncOperations,
          minProductsGuard,
        }),
      )
      if (!result.data) {
        setMessage({
          error: true,
          text: Object.values(fieldErrors(result.error)).join(' ') || problemMessage(result.error, 'Не вдалося зберегти налаштування.'),
        })
        return
      }
      onSaved(result.data)
      setApiKey('')
      setClearApiKey(false)
      const statusText = result.data.enabled
        ? `Нічну синхронізацію увімкнено (щоночі о ${String(result.data.runHourKyiv).padStart(2, '0')}:00 за Києвом).`
        : 'Нічну синхронізацію DNTrade вимкнено.'
      setMessage({ error: false, text: statusText })
      notifySuccess(statusText)
    } catch {
      setMessage({ error: true, text: 'Немає зв’язку із сервером.' })
    } finally {
      setSaving(false)
    }
  }

  return (
    <section className="app-split-card" aria-label="Налаштування нічної синхронізації DNTrade">
      <form onSubmit={handleSubmit}>
        <Stack gap="sm">
          <Group justify="space-between" align="center" wrap="wrap" gap="xs">
            <Group gap="xs">
              <Text fw={600} size="sm">
                Тимчасове нічне оновлення з DNTrade
              </Text>
              <TableChip
                dot
                tone={initial.enabled ? 'success' : 'neutral'}
                value={initial.enabled ? `Активно · ${String(initial.runHourKyiv).padStart(2, '0')}:00` : 'Вимкнено'}
              />
            </Group>
            {canEdit ? (
              <Button
                type="submit"
                size="xs"
                leftSection={<IconDeviceFloppy size={14} />}
                loading={saving}
                disabled={enabled && !hasKey}
              >
                Зберегти
              </Button>
            ) : null}
          </Group>

          <Alert color="teal" variant="light" icon={<IconShieldCheck size={16} />}>
            <Text size="xs">
              <b>Без перезатирання правок:</b> для існуючих товарів оновлюється <b>виключно залишок</b> (`product_stock`, `warehouse_stock`, `stock_openings`) — назви, описи, фото, категорії, ціни та статус «Відредаговано» не чіпаються. Операції (чеки, накладні, повернення, касові ордери, банківські платежі, контрагенти та залишки кас) дотягуються за останні 14 днів без перезапису вичищених назв контрагентів. Коли перейдете з DNTrade — просто вимкніть тумблер нижче.
            </Text>
          </Alert>

          {message ? (
            <Alert color={message.error ? 'red' : 'teal'} variant="light">
              {message.text}
            </Alert>
          ) : null}

          <Switch
            label="Увімкнути автоматичне нічне оновлення з DNTrade"
            description="Виконується раз на добу у вибрану годину за київським часом."
            checked={enabled}
            disabled={!canEdit || saving}
            onChange={(e) => setEnabled(e.currentTarget.checked)}
          />

          <Switch
            label="Додавати нові товари з DNTrade (як приховані)"
            description="Нові товари створюються з is_visible = false, ціною й залишком із DNTrade, щоб ви могли оформити їх перед публікацією."
            checked={importNewProducts}
            disabled={!canEdit || saving}
            onChange={(e) => setImportNewProducts(e.currentTarget.checked)}
          />

          <Switch
            label="Підтягувати операції, каси та контрагентів (останні 14 днів)"
            description="Синхронізує чеки, повернення, прибуткові/видаткові накладні, касові ордери, банківські платежі, собівартість закупівель та залишки кас/рахунків ФОП."
            checked={syncOperations}
            disabled={!canEdit || saving}
            onChange={(e) => setSyncOperations(e.currentTarget.checked)}
          />

          <Group grow align="flex-start">
            <Select
              label="Час запуску (Київ)"
              size="xs"
              allowDeselect={false}
              disabled={!canEdit || saving}
              data={HOUR_OPTIONS}
              value={runHourKyiv}
              onChange={(val) => val && setRunHourKyiv(val)}
            />
            <NumberInput
              label="Поріг безпеки (мін. товарів)"
              description="Якщо DNTrade поверне менше — запуск зупиниться."
              size="xs"
              min={100}
              max={100000}
              allowDecimal={false}
              disabled={!canEdit || saving}
              value={minProductsGuard}
              onChange={(val) => typeof val === 'number' && setMinProductsGuard(val)}
            />
          </Group>

          <Group grow align="flex-start">
            <TextInput
              label="API-ключ DNTrade"
              type="password"
              size="xs"
              autoComplete="new-password"
              disabled={!canEdit || saving || clearApiKey}
              value={apiKey}
              placeholder={initial.hasApiKey && !clearApiKey ? 'Ключ збережено (залиште порожнім, щоб не змінювати)' : 'Вставте API-ключ DNTrade'}
              onChange={(e) => setApiKey(e.currentTarget.value)}
            />
            <TextInput
              label="UUID складу DNTrade (Буча)"
              size="xs"
              disabled={!canEdit || saving}
              value={storeId}
              onChange={(e) => setStoreId(e.currentTarget.value)}
            />
          </Group>

          {canEdit && initial.hasApiKey ? (
            <Checkbox
              size="xs"
              label="Видалити збережений API-ключ"
              checked={clearApiKey}
              disabled={saving}
              onChange={(e) => {
                const checked = e.currentTarget.checked
                setClearApiKey(checked)
                if (checked) {
                  setEnabled(false)
                  setApiKey('')
                }
              }}
            />
          ) : null}
        </Stack>
      </form>
    </section>
  )
}
