import { Alert, Button, Stack, Text, TextInput } from '@mantine/core'
import { useState } from 'react'
import { withCsrf } from '@/shared/api/csrf'
import { NETWORK_ERROR, problemMessage } from '@/shared/api/problem'
import { AppModal, AppModalFooter } from '@/shared/ui/AppModal'
import { ProductMeta } from '@/shared/ui/ProductCode'
import { notifySuccess } from '@/shared/ui/notify'
import { removeProducts, type RemovalAction, type RemovalResult } from '../api/catalogApi'

type Props = {
  action: RemovalAction
  items: { id: string; label: string }[]
  onClose: () => void
  onDone: (updated: number) => void
}

export default function ProductRemovalDialog({ action, items, onClose, onDone }: Props) {
  const permanent = action === 'delete'
  const [confirmation, setConfirmation] = useState('')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [summary, setSummary] = useState<RemovalResult | null>(null)
  const allowed = items.length > 0 && (!permanent || confirmation.trim() === 'ВИДАЛИТИ')
  const done = permanent ? 'Видалено' : 'В архіві'

  async function submit() {
    if (!allowed || busy || summary) return
    setBusy(true)
    setError(null)
    try {
      const result = await withCsrf(headers => removeProducts(headers, action, items.map(item => item.id)))
      if (!result.data) {
        setError(problemMessage(result.error, 'Не вдалося виконати дію.'))
        return
      }
      onDone(result.data.updated)
      if (result.data.skipped.length) {
        setSummary(result.data)
      } else {
        notifySuccess(`${done}: ${result.data.updated}.`)
        onClose()
      }
    } catch {
      setError(NETWORK_ERROR)
    } finally {
      setBusy(false)
    }
  }

  return (
    <AppModal opened onClose={() => { if (!busy) onClose() }} withCloseButton={!busy}
      title={summary ? 'Результат обробки' : permanent ? 'Видалити товари назавжди?' : 'Перенести товари в архів?'}>
      {summary ? (
        <>
          <Text mb="sm">{done}: {summary.updated}. Пропущено: {summary.skipped.length}.</Text>
          <Stack gap="xs" mah="40vh" style={{ overflowY: 'auto' }}>
            {summary.skipped.map(item => (
              <div key={item.id} style={{ overflowWrap: 'anywhere' }}>
                <ProductMeta id={item.id} sku={item.sku} />
                <Text size="sm" style={{ whiteSpace: 'pre-line' }}>{item.reason}</Text>
              </div>
            ))}
          </Stack>
          <AppModalFooter><Button onClick={onClose}>Закрити</Button></AppModalFooter>
        </>
      ) : (
        <>
          <Stack gap="sm">
            <Text fw={600}>Вибрано товарів: {items.length}</Text>
            <Stack gap={4} mah="22vh" style={{ overflowY: 'auto' }}>
              {items.map(item => <Text size="sm" key={item.id}>{item.label}</Text>)}
            </Stack>
            <Alert color={permanent ? 'red' : 'blue'}>
              {permanent
                ? 'Відновити товари буде неможливо. Повторний імпорт із Навколо та DNTrade буде заблоковано. Товари із залишками, резервами або обліковими зв’язками пропустимо.'
                : 'Товари зникнуть із робочого каталогу та вітрини. Синхронізація з Навколо призупиниться до відновлення з архіву. Позиції зі складськими залишками або активними резервами пропустимо.'}
            </Alert>
            {permanent ? (
              <TextInput label="Для підтвердження введіть ВИДАЛИТИ" value={confirmation} disabled={busy}
                autoComplete="off" onChange={event => setConfirmation(event.currentTarget.value)} />
            ) : null}
            {error ? <Alert color="red" role="alert">{error}</Alert> : null}
          </Stack>
          <AppModalFooter>
            <Button variant="default" disabled={busy} onClick={onClose}>Скасувати</Button>
            <Button color={permanent ? 'red' : undefined} disabled={!allowed} loading={busy} onClick={() => void submit()}>
              {permanent ? 'Видалити назавжди' : 'В архів'}
            </Button>
          </AppModalFooter>
        </>
      )}
    </AppModal>
  )
}
