import { Button, Group, MultiSelect, Text } from '@mantine/core'
import { useState } from 'react'
import { api } from '@/shared/api/client'
import { withCsrf } from '@/shared/api/csrf'
import { useApiQuery } from '@/shared/api/useApiQuery'
import { notifySuccess } from '@/shared/ui/notify'
import type { ConsoleCategory } from '../api/catalogApi'
import { consoleCategoryOptions } from '../lib/categoryTree'

const route = '/api/v1/console/catalog/categories/{id}/complements'

export function CategoryComplements({ id, all }: { id: string; all: ConsoleCategory[] }) {
  const query = useApiQuery('complements-' + id, () => api.GET(route, { params: { path: { id } }, cache: 'no-store' }))
  const [selection, setSelection] = useState<string[] | null>(null)
  const [saving, setSaving] = useState(false)
  const [failed, setFailed] = useState(false)
  async function save() {
    if (!selection) return
    setSaving(true)
    setFailed(false)
    try {
      const result = await withCsrf(headers => api.PUT(route, { params: { path: { id } }, body: selection, headers }))
      if (!result.response.ok) throw new Error()
      notifySuccess('Супутні категорії збережено')
      query.reload()
      setSelection(null)
    } catch {
      setFailed(true)
    } finally {
      setSaving(false)
    }
  }
  return <section className="app-split-card">
    <Group justify="space-between" mb="xs">
      <strong>Додайте до посилки</strong>
      <Button size="xs" disabled={!selection} loading={saving} onClick={save}>Зберегти</Button>
    </Group>
    <MultiSelect searchable clearable maxValues={5} label="Супутні категорії в кошику"
      placeholder="До 5 категорій" data={consoleCategoryOptions(all).filter(o => o.value !== id)}
      disabled={saving || !query.data} value={selection ?? query.data ?? []} onChange={setSelection} />
    {(failed || query.status === 'error') && <Text c="red" size="sm">Не вдалося оновити категорії. Спробуйте ще раз.</Text>}
  </section>
}
