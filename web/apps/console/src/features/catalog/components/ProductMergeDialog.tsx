import { Alert, Button, Checkbox, Radio, Stack, Text } from '@mantine/core'
import { useState } from 'react'
import { withCsrf } from '@/shared/api/csrf'
import { fieldErrors, NETWORK_ERROR, problemMessage } from '@/shared/api/problem'
import { useApiQuery } from '@/shared/api/useApiQuery'
import { AppModal, AppModalFooter } from '@/shared/ui/AppModal'
import { notifySuccess } from '@/shared/ui/notify'
import { ProductMeta } from '@/shared/ui/ProductCode'
import { getProduct, mergeProducts } from '../api/catalogApi'

type Props = { ids: [string, string]; onClose: () => void; onDone: () => void }

export default function ProductMergeDialog({ ids, onClose, onDone }: Props) {
  const first = useApiQuery('merge-product:' + ids[0], () => getProduct(ids[0], 'no-store'))
  const second = useApiQuery('merge-product:' + ids[1], () => getProduct(ids[1], 'no-store'))
  const [primaryId, setPrimary] = useState('')
  const [confirmed, setConfirmed] = useState(false)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const products = first.data && second.data ? [first.data, second.data] : []
  const duplicate = primaryId ? products.find(p => p.id !== primaryId) : undefined
  const blocked = duplicate && (duplicate.navkolo.stock !== 0 || duplicate.reservedQuantity !== 0)
  const invalid = products.some(p => p.isArchived)
  const allowed = duplicate && confirmed && !invalid && !blocked && !busy

  async function submit() {
    if (!allowed || !duplicate) return
    setBusy(true)
    setError('')
    try {
      const result = await withCsrf(headers => mergeProducts(headers, primaryId, duplicate.id))
      if (!result.response.ok) {
        setError(Object.values(fieldErrors(result.error)).join(' ') || problemMessage(result.error, 'Не вдалося об’єднати товари.'))
        return
      }
      notifySuccess('Товари об’єднано. Дублікат перенесено в архів.')
      onDone()
    } catch {
      setError(NETWORK_ERROR)
    } finally {
      setBusy(false)
    }
  }

  return (
    <AppModal opened title="Об’єднання дублікатів" onClose={() => { if (!busy) onClose() }} withCloseButton={!busy}>
      <Stack gap="sm" style={{ overflowWrap: 'anywhere' }}>
        {first.problem || second.problem || invalid ? (
          <Alert color="red">Потрібні дві доступні активні картки. Оновіть список товарів.</Alert>
        ) : products.length === 0 ? <Text>Завантажуємо картки…</Text> : (
          <>
            <Text fw={600}>Яку картку залишити основною?</Text>
            {products.map(p => (
              <Radio key={p.id} name="primaryProduct" disabled={busy} checked={primaryId === p.id}
                onChange={() => { setPrimary(p.id); setConfirmed(false); setError('') }}
                label={<Stack gap={3}>
                  <ProductMeta id={p.id} sku={p.navkolo.sku} />
                  <Text size="sm" fw={600}>{p.displayName || p.navkolo.name}</Text>
                  <Text size="sm">Залишок {p.navkolo.stock} · Резерв {p.reservedQuantity} · {p.navkolo.price.value} ₴</Text>
                </Stack>} />
            ))}
            <Alert color={blocked ? 'red' : 'blue'}>
              {blocked ? 'На дублікаті є залишок або резерв. Перевірте вибір основної картки.'
                : 'Дублікат залишиться в архіві без можливості звичайного відновлення. Його історія руху буде доступна в основній картці. Залишки, ціни й документи не зміняться. Повторний імпорт дубліката буде заблоковано.'}
            </Alert>
            {duplicate && !blocked && (
              <Checkbox checked={confirmed} disabled={busy} onChange={e => setConfirmed(e.currentTarget.checked)}
                label={`Це один товар. Перенести в архів «${duplicate.displayName || duplicate.navkolo.name}» (арт. ${duplicate.navkolo.sku}).`} />
            )}
          </>
        )}
        {error && <Alert role="alert" color="red">{error}</Alert>}
      </Stack>
      <AppModalFooter>
        <Button variant="default" disabled={busy} onClick={onClose}>Скасувати</Button>
        <Button disabled={!allowed} loading={busy} onClick={() => void submit()}>Об’єднати</Button>
      </AppModalFooter>
    </AppModal>
  )
}
