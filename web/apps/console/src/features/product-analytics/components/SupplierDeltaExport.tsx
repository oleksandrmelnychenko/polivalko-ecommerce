import { Button, Group, Text } from '@mantine/core'
import { IconFileSpreadsheet } from '@tabler/icons-react'
import { useState, type ReactNode } from 'react'
import { readBusiness } from '@/shared/api/readBusiness'
import { AppDateInput } from '@/shared/ui/AppDateInput'

function priorDay(day: string, closing: boolean) {
  const [year, month, date] = day.split('-').map(Number)
  const last = new Date(Date.UTC(year - 1, month, 0)).getUTCDate()
  const monthEnd = new Date(Date.UTC(year, month, 0)).getUTCDate()
  const adjusted = closing && date === monthEnd ? last : Math.min(last, date)
  return new Date(Date.UTC(year - 1, month - 1, adjusted)).toLocaleDateString('uk-UA', { timeZone: 'UTC' })
}

export function SupplierDeltaExport({ sectionSelect, today }: { sectionSelect: ReactNode; today: string }) {
  const lastDay = new Date(Date.parse(today) - 86400000).toISOString().slice(0, 10)
  const [from, setFrom] = useState(lastDay.slice(0, 4) + '-01-01')
  const [to, setTo] = useState(lastDay)
  const [loading, setLoading] = useState(false)
  const [error, setError] = useState('')
  const valid = from && to && from >= '1900-01-01' && from <= to && to <= lastDay

  async function download() {
    if (!valid || loading) return
    setLoading(true)
    setError('')
    try {
      const params = new URLSearchParams({ analysis: 'supplier-delta', from, to })
      const result = await readBusiness<{ xlsx: string }>('documents', params.toString())
      if (!result.data?.xlsx) {
        setError(result.error?.title || 'Не вдалося сформувати файл. Спробуйте ще раз.')
        return
      }
      const bytes = Uint8Array.from(atob(result.data.xlsx), (ch) => ch.charCodeAt(0))
      const file = new Blob([bytes], { type: 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet' })
      const link = document.createElement('a')
      link.href = URL.createObjectURL(file)
      link.download = 'postachalnyky_' + from + '_' + to + '.xlsx'
      document.body.append(link)
      link.click()
      link.remove()
      window.setTimeout(() => URL.revokeObjectURL(link.href), 30000)
    } catch {
      setError('Не вдалося завантажити Excel. Перевірте з’єднання та спробуйте ще раз.')
    } finally {
      setLoading(false)
    }
  }

  return (
    <div>
      <div className="ba-toolbar">
        {sectionSelect}
        <Group gap="xs" align="end">
          <AppDateInput size="xs" label="Від" min="1900-01-01" max={lastDay} value={from} disabled={loading}
            onChange={(value) => { setFrom(value); setError('') }} />
          <AppDateInput size="xs" label="До" min={from || '1900-01-01'} max={lastDay} value={to} disabled={loading}
            onChange={(value) => { setTo(value); setError('') }} />
          <Button size="xs" color="dark" leftSection={<IconFileSpreadsheet size={15} />} loading={loading}
            disabled={!valid} onClick={download}>Завантажити Excel</Button>
        </Group>
      </div>
      <Text size="sm" mt="xs" c="dimmed">
        {valid ? 'Порівняння з періодом ' + priorDay(from, false) + ' – ' + priorDay(to, true) + '. ' : 'Перевірте дати періоду. '}
        В Excel натисніть «+» біля постачальника, щоб побачити товари за кодами й артикулами.
      </Text>
      {error && <Text size="sm" mt="xs" c="red" role="alert">{error}</Text>}
    </div>
  )
}
