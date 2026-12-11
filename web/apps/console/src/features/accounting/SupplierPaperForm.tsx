import { Alert, Button, Modal, Stack, Text, TextInput } from '@mantine/core'
import { useState, type FormEvent } from 'react'
import { problemMessage } from '@/shared/api/problem'
import { AppDateInput } from '@/shared/ui/AppDateInput'
import { save, type Card } from './api'

export function SupplierPaperForm({ id, revision, lines, close, saved }: {
  id: string; revision: string; lines: Card['lines']; close: () => void; saved: () => void
}) {
  const [number, setNumber] = useState('')
  const [day, setDay] = useState(() => new Intl.DateTimeFormat('sv-SE', {timeZone:'Europe/Kyiv'}).format(new Date()))
  const [prices, setPrices] = useState(() => lines.map(line => line.price ?? ''))
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  async function submit(e: FormEvent) {
    e.preventDefault()
    if (busy) return
    setBusy(true)
    setError('')
    try {
      const result = await save('documents/' + id + '/supplier-invoice', { number, day, revision,
        lines:lines.map((line,i) => ({ productId:line.productRef, quantity:Number(line.quantity), price:Number(prices[i]) })) })
      if (!result.response.ok) { setError(problemMessage(result.error, 'Не вдалося зареєструвати накладну.')); return }
      saved()
    } catch { setError('Перевірте зв’язок і повторіть дію.') } finally { setBusy(false) }
  }
  return <Modal opened title="Накладна постачальника до приймання" onClose={() => { if (!busy) close() }}>
    <form onSubmit={submit}><Stack>
      <TextInput label="Номер накладної постачальника" value={number} onChange={e=>setNumber(e.currentTarget.value)} required maxLength={80} />
      <AppDateInput label="Дата накладної" value={day} onChange={setDay} required clearable={false} />
      {lines.map((line,i) => <TextInput key={line.position} type="number" min={0} max={100000000} step="0.01" required
        label={`Ціна за одиницю · ${line.product ?? line.sku} (${line.quantity} од.)`} value={prices[i]}
        onChange={e=>{const value=e.currentTarget.value;setPrices(current=>current.map((p,k)=>k===i?value:p))}} />)}
      <Text size="sm">Система обліку оновить вартість прийнятої партії та борг. Кількість уже зафіксовано під час приймання.</Text>
      {error && <Alert color="red">{error}</Alert>}
      <Button type="submit" loading={busy}>Підтвердити накладну</Button>
    </Stack></form>
  </Modal>
}
