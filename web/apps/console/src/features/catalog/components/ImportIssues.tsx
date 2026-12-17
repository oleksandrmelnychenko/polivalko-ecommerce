import { Alert, Button, Checkbox, Group, Text, Textarea, TextInput } from '@mantine/core'
import { IconAlertTriangle, IconChevronLeft, IconChevronRight, IconRefresh } from '@tabler/icons-react'
import { useState } from 'react'
import type { CatalogFilePreview } from '../api/catalogApi'
import { restoreImportRow, type Corrections, type OriginalRows } from '../lib/importCorrections'
import { CatalogEditorModal } from './CatalogEditorModal'

type Props = {
  preview: CatalogFilePreview
  corrections: Corrections
  originals: OriginalRows
  busy: boolean
  onClose: () => void
  onReview: (next: Corrections) => void
}

const labels: Record<string, string> = {
  code: 'Код товару', navkolo_id: 'ID Navkolo', sku: 'Артикул', barcode: 'Штрихкод',
  name: 'Облікова назва', group: 'Група', price: 'Ціна, грн', old_price: 'Стара ціна, грн',
  stock: 'Залишок', brand: 'Бренд', variant_group: 'Група варіантів', variant_label: 'Варіант', description: 'Опис',
}
const basics = ['code', 'navkolo_id', 'sku', 'barcode', 'price', 'stock', 'name', 'group']
const pageSize = 8

export function ImportIssues({ preview, corrections, originals, busy, onClose, onReview }: Props) {
  const [draft, setDraft] = useState(corrections)
  const [current, setCurrent] = useState(0)
  const [rows, setRows] = useState(() => [
    ...preview.rows.filter(r => r.action === 'error'),
    ...preview.rows.filter(r => r.action !== 'error' && corrections[r.line]),
  ])
  const row = rows[current]
  if (!row) return null
  const edit = draft[row.line] ?? { skip: false, values: {} }
  const restored = row === originals[row.line]
  const checkedValues = restored ? undefined : corrections[row.line]?.values
  const from = Math.floor(current / pageSize) * pageSize
  const problems = row.problems ?? {}
  const primary = [...new Set([...Object.keys(problems).filter(k => k in labels), ...basics])]
  const extra = Object.keys(labels).filter(k => !primary.includes(k))
  const changed = draft !== corrections && rows.some(r => draft[r.line] !== corrections[r.line])

  function restore() {
    const next = restoreImportRow(rows, current, originals, draft)
    setDraft(next.draft)
    setRows(next.rows)
  }

  function update(key: string, value: string) {
    setDraft({ ...draft, [row.line]: { ...edit, values: { ...edit.values, [key]: value } } })
  }

  function field(key: string) {
    const props = {
      label: labels[key], size: 'sm', disabled: busy || edit.skip,
      error: edit.values[key] !== checkedValues?.[key] ? undefined : problems[key],
      value: edit.values[key] ?? row.values?.[key] ?? '',
    }
    return (
      <div key={key} className="issue-field">
        {key === 'description'
          ? <Textarea {...props} autosize minRows={2} maxRows={5} onChange={e => update(key, e.currentTarget.value)} />
          : <TextInput {...props} onChange={e => update(key, e.currentTarget.value)} />}
        {problems[key] && !edit.skip && (
          <Button variant="subtle" size="compact-xs" color="gray" disabled={busy || edit.values[key] === ''}
            onClick={() => update(key, '')}>
            {edit.values[key] === '' ? 'Поле пропущено' : 'Залишити порожнім'}
          </Button>
        )}
      </div>
    )
  }

  return (
    <CatalogEditorModal opened size="standard" title="Проблеми імпорту" icon={IconAlertTriangle}
      className="import-issues" dirty={changed && !busy} onClose={() => { if (!busy) onClose() }}
      footer={
        <Group gap="xs" justify="space-between">
          <Text size="xs" c="dimmed">Перевірка не змінює файл і каталог.</Text>
          <Button color="dark" size="sm" leftSection={<IconRefresh size={15} />} loading={busy}
            disabled={!changed} onClick={() => onReview(draft)}>Перевірити знову</Button>
        </Group>
      }>
      <div className="issue-layout">
        <div className="issue-list">
          <Group justify="space-between" gap={4}>
            <Text size="sm" fw={600}>Запис {current + 1} з {rows.length}</Text>
            <Group gap={4}>
              <Button variant="default" size="compact-sm" aria-label="Попередній рядок" disabled={current === 0}
                onClick={() => setCurrent(current - 1)}><IconChevronLeft size={15} /></Button>
              <Button variant="default" size="compact-sm" aria-label="Наступний рядок" disabled={current === rows.length - 1}
                onClick={() => setCurrent(current + 1)}><IconChevronRight size={15} /></Button>
            </Group>
          </Group>
          <div className="issue-rows">
            {rows.slice(from, from + pageSize).map((r, i) => (
              <button type="button" key={r.line} aria-pressed={row.line === r.line} onClick={() => setCurrent(from + i)}>
                <strong>#{r.line} · {r.code || r.name || 'Без коду'}</strong>
                <span>{draft[r.line]?.skip ? 'Пропущено' : draft[r.line] !== corrections[r.line]
                  ? 'До перевірки' : r.action === 'error' ? r.details[0] : 'Перевірено'}</span>
              </button>
            ))}
          </div>
        </div>
        <div className="issue-editor" key={row.line}>
          <Text size="sm" fw={600}>Рядок #{row.line} · {row.name || row.code || 'Без назви'}</Text>
          {restored && !draft[row.line] && (
            <Text size="sm">Відновлено значення з файлу. Перевірте рядок знову.</Text>
          )}
          {row.action === 'error' && <Alert color="orange" role="alert">{row.details.join(' ')}</Alert>}
          <Checkbox label="Пропустити цей рядок" checked={edit.skip} disabled={busy}
            onChange={e => setDraft({ ...draft, [row.line]: { ...edit, skip: e.currentTarget.checked } })} />
          {edit.skip ? <Text size="sm">Цей рядок не потрапить до імпорту. Прив’язку постачальника для нього також буде пропущено.</Text> : (
            <>
              <div className="issue-fields">{primary.map(field)}</div>
              <details>
                <summary>Інші поля</summary>
                <div className="issue-fields">{extra.map(field)}</div>
              </details>
              <Text size="xs" c="dimmed">Для наявних товарів оновляться тільки вибрані поля. Порожні значення не стирають дані картки.</Text>
            </>
          )}
          {draft[row.line] && <Button variant="subtle" color="gray" size="compact-xs" disabled={busy}
            onClick={restore}>
            Повернути рядок із файлу
          </Button>}
        </div>
      </div>
    </CatalogEditorModal>
  )
}
