import { Alert, Button, Group, NumberInput, Stack, Text, TextInput } from '@mantine/core'
import { useState } from 'react'
import { api } from '@/shared/api/client'
import { withCsrf } from '@/shared/api/csrf'
import { useApiQuery } from '@/shared/api/useApiQuery'
import { problemMessage } from '@/shared/api/problem'
import { AppModal, AppModalFooter } from '@/shared/ui/AppModal'
import { notifySuccess } from '@/shared/ui/notify'

const route = '/api/v1/console/catalog/products/{id}/bundle'
type Line = { code: string; units: number }

export function BundleEditor({ id }: { id: string }) {
  const query = useApiQuery('bundle-' + id, () => api.GET(route, { params: { path: { id } }, cache: 'no-store' }))
  const [draft, setDraft] = useState<Line[] | null>(null)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const config = query.data
  const isBundle = Boolean(config?.parts.length)
  const close = () => { if (!busy) setDraft(null) }
  function patch(index: number, data: Partial<Line>) {
    setDraft(rows => rows?.map((row, i) => i === index ? { ...row, ...data } : row) ?? null)
  }
  async function save() {
    if (!draft || busy) return
    setBusy(true)
    setError('')
    try {
      const result = await withCsrf(headers => api.PUT(route, { headers, params: { path: { id } }, body: draft }))
      if (!result.response.ok) {
        setError(problemMessage(result.error, 'Перевірте коди та кількість складових.'))
        return
      }
      query.reload()
      setDraft(null)
      notifySuccess(draft.length ? 'Склад набору збережено' : 'Картку повернуто до звичайного товару')
    } catch {
      setError('Не вдалося підтвердити зміни. Оновіть картку.')
    } finally {
      setBusy(false)
    }
  }
  return <>
    <Button variant="default" size="xs" disabled={!config} onClick={() => {
      setError('')
      setDraft(config?.parts.length ? config.parts : [{ code: '', units: 1 }, { code: '', units: 1 }])
    }}>{isBundle ? 'Набір · доступно ' + config?.available : 'Зробити набором'}</Button>
    {draft && <AppModal opened title="Склад набору" onClose={close} withCloseButton={!busy}>
      <Stack gap="sm">
        <Text size="sm">{config?.frozen ? 'Склад зафіксовано після замовлення. Для іншого складу створіть окрему картку.' :
          'Ціна набору задається в картці. Залишок залежить від складових. Після першого замовлення склад фіксується.'}</Text>
        {draft.map((line, i) => <Group key={i} align="end" wrap="nowrap" gap="xs">
          <TextInput label="Код товару" value={line.code} flex={1} disabled={busy || config?.frozen}
            onChange={e => patch(i, { code: e.currentTarget.value })} />
          <NumberInput label="Кількість" min={1} max={999} w={92} allowDecimal={false} value={line.units}
            disabled={busy || config?.frozen} onChange={value => patch(i, { units: Number(value) })} />
          {!config?.frozen && <Button disabled={busy} variant="default" aria-label={'Прибрати складову ' + (i + 1)}
            onClick={() => setDraft(draft.filter((_, j) => j !== i))}>×</Button>}
        </Group>)}
        {!config?.frozen && <Button disabled={busy || draft.length >= 20} variant="default"
          onClick={() => setDraft([...draft, { code: '', units: 1 }])}>Додати складову</Button>}
        {error && <Alert color="red">{error}</Alert>}
        <AppModalFooter>
          <Button disabled={busy} variant="default" onClick={close}>Закрити</Button>
          {!config?.frozen && <Button loading={busy} onClick={save}
            disabled={draft.length === 1 || (!isBundle && !draft.length) || draft.some(x => !x.code.trim() || !x.units)}>
            {draft.length ? 'Зберегти набір' : 'Зробити звичайним товаром'}</Button>}
        </AppModalFooter>
      </Stack>
    </AppModal>}
  </>
}
