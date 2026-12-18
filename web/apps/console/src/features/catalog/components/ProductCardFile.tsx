import { Alert, Button, FileInput, Group, Select, Stack, Text } from '@mantine/core'
import { IconDownload, IconFileImport, IconRestore } from '@tabler/icons-react'
import { useEffect, useState } from 'react'
import { apiFetch } from '@/shared/api/client'
import { withCsrf } from '@/shared/api/csrf'
import { useApiQuery } from '@/shared/api/useApiQuery'
import { getCategories } from '../api/catalogApi'
import { consoleCategoryOptions } from '../lib/categoryTree'

const endpoint = '/api/v1/console/catalog/products/cards'
type Preview = { changes: number; confirmation?: string; errors: { row: number; code: string; message: string }[] }
type Last = { id: string; at: string; count: number }

async function request<T>(path: string, payload?: unknown): Promise<T> {
  const response = payload === undefined
    ? await apiFetch(endpoint + path, { cache: 'no-store' })
    : (await withCsrf(async headers => {
      const response = await apiFetch(endpoint + path, {
        method: 'POST', headers: { ...headers, 'Content-Type': 'application/json' }, body: JSON.stringify(payload),
      })
      return { response, error: response.ok ? undefined : await response.clone().json().catch(() => null) }
    })).response
  const data = await response.json().catch(() => null)
  if (!response.ok || !data) throw new Error(data?.detail || 'Перевірте формат файлу та повторіть спробу.')
  return data
}

export function ProductCardFile() {
  const categories = useApiQuery('catalog-categories', () => getCategories())
  const [category, setCategory] = useState<string | null>(null)
  const [file, setFile] = useState<File | null>(null)
  const [preview, setPreview] = useState<Preview | null>(null)
  const [last, setLast] = useState<Last | null>(null)
  const [message, setMessage] = useState('')
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)
  const [version, setVersion] = useState(0)
  useEffect(() => {
    let active = true
    request<Last>('/latest').then(data => { if (active) setLast(data) })
      .catch(() => { if (active) setError('Не вдалося перевірити останній імпорт карток.') })
    return () => { active = false }
  }, [version])

  async function run(action: () => Promise<void>) {
    setBusy(true)
    setError('')
    setMessage('')
    try {
      await action()
    } catch (e) {
      setError(e instanceof Error ? e.message : 'Не вдалося завершити операцію.')
      setPreview(null)
    } finally {
      setBusy(false)
    }
  }

  async function download() {
    const rows = await request<unknown[]>(category ? '?categoryId=' + category : '')
    if (!rows.length) throw new Error('У вибраній категорії немає товарів із кодом.')
    const a = document.createElement('a')
    a.href = URL.createObjectURL(new Blob([JSON.stringify(rows, null, 2)], { type: 'application/json' }))
    a.download = 'poli-valko-cards.json'
    a.click()
    window.setTimeout(() => URL.revokeObjectURL(a.href), 1000)
    setMessage('Експортовано карток · ' + rows.length)
  }

  async function upload(confirmation?: string) {
    if (!file) return
    let rows: unknown
    try { rows = JSON.parse(await file.text()) } catch { throw new Error('Файл має містити коректний JSON.') }
    if (!Array.isArray(rows) || !rows.length) throw new Error('Оберіть непорожній файл карток.')
    const result = await request<Preview>('', { rows, confirmation })
    if (!confirmation) return setPreview(result)
    setMessage('Оновлено карток · ' + result.changes)
    setPreview(null)
    setFile(null)
    setVersion(v => v + 1)
  }

  return (
    <Stack gap="sm" className="catalog-card" p="sm">
      <Text fw={600} size="sm">Картки вітрини · JSON</Text>
      <Text size="xs" c="dimmed">Оновлюються лише товари за кодом. Порожні поля, ціни й залишки залишаються без змін. Фото додаються за HTTPS-посиланнями з медіасховища магазину.</Text>
      <Group gap="xs" align="end">
        <Select data={consoleCategoryOptions(categories.data ?? [])} value={category} onChange={setCategory}
          label="Категорія експорту" placeholder="Усі категорії" clearable searchable size="xs" disabled={busy} flex={1} miw={180} />
        <Button size="xs" variant="default" leftSection={<IconDownload size={15} />} disabled={busy} onClick={() => run(download)}>Експорт JSON</Button>
      </Group>
      <Group gap="xs" align="end">
        <FileInput size="xs" accept=".json,application/json" label="Файл карток" placeholder="Оберіть JSON" clearable flex={1} miw={180}
          value={file} onChange={f => { setFile(f); setPreview(null); setError(''); setMessage('') }} disabled={busy} />
        <Button size="xs" disabled={!file || busy} onClick={() => run(() => upload())} leftSection={<IconFileImport size={15} />}>Перевірити</Button>
      </Group>
      {preview && <>
        <Text size="sm" fw={600}>Зміниться карток · {preview.changes}　Помилок · {preview.errors.length}</Text>
        {preview.errors.length > 0 && <div style={{ maxHeight: 280, overflow: 'auto' }}>
          {preview.errors.map((e, i) => <Text key={i} size="xs" c="red">Рядок {e.row} · {e.code} · {e.message}</Text>)}
        </div>}
        {preview.confirmation && <Button size="xs" disabled={busy} onClick={() => run(() => upload(preview.confirmation))}>Оновити картки ({preview.changes})</Button>}
      </>}
      {message && <Text size="sm" role="status">{message}</Text>}
      {error && <Alert color="red">{error}</Alert>}
      {last && last.count > 0 && <Group gap="xs" justify="space-between">
        <Text size="xs">Останній імпорт карток · {new Date(last.at).toLocaleString('uk-UA')} · {last.count} шт.</Text>
        <Button size="xs" disabled={busy} variant="default" leftSection={<IconRestore size={14} />} onClick={() => {
          if (window.confirm('Повернути картки до стану перед останнім імпортом?')) void run(async () => {
            await request('/' + last.id + '/undo', {})
            setPreview(null)
            setLast(null)
            setMessage('Відновлено карток · ' + last.count)
          })
        }}>Скасувати останній імпорт карток</Button>
      </Group>}
    </Stack>
  )
}
