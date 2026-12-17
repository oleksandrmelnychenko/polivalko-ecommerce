import { Alert, Button, Checkbox, Group, Pagination, Select, Text, TextInput } from '@mantine/core'
import { IconFileImport, IconHelpCircle, IconSearch } from '@tabler/icons-react'
import { useState } from 'react'
import { NETWORK_ERROR, problemMessage } from '@/shared/api/problem'
import { invalidateApiCache, useApiQuery } from '@/shared/api/useApiQuery'
import { kyivDay } from '@/shared/lib/kyivTime'
import { AppDateInput } from '@/shared/ui/AppDateInput'
import { confirmCatalog, getImportSuppliers, previewCatalog, type CatalogFilePreview, type ImportRun } from '../api/catalogApi'
import { rememberOriginals, type Corrections, type OriginalRows } from '../lib/importCorrections'
import { ImportFilePicker } from './ImportFilePicker'
import { ImportIssues } from './ImportIssues'
import { CatalogEditorModal } from './CatalogEditorModal'

const fields = [
  ['name', 'Облікова назва'], ['sku', 'Артикул'], ['barcode', 'Штрихкод'], ['brand', 'Бренд'],
  ['group', 'Категорія'], ['description', 'Опис'], ['variantGroup', 'Група варіантів'], ['variantLabel', 'Варіант'],
  ['price', 'Ціна'], ['oldPrice', 'Стара ціна'], ['stock', 'Залишок'], ['media', 'Відсутні фото й характеристики (JSON)'],
] as const
const actions: Record<string, string> = { create: 'Новий', update: 'Оновлення', unchanged: 'Без змін', skipped: 'Пропущено', error: 'Помилка' }
const pageSize = 25
const tooLarge = 'Розмір файлу має бути до 20 МБ.'

function Review({ preview, busy, confirm, resolve }: {
  preview: CatalogFilePreview; busy: boolean; confirm: () => void; resolve?: () => void
}) {
  const skipped = preview.rows.filter(row => row.action === 'skipped').length
  const [page, setPage] = useState(1)
  const [filter, setFilter] = useState<string | null>(preview.errors ? 'error' : null)
  const [query, setQuery] = useState('')
  const key = query.trim().toLowerCase()
  const rows = preview.rows.filter(r => (!filter || r.action === filter)
    && (!key || [r.name, r.code, ...r.details].some(v => v?.toLowerCase().includes(key))))
  const count = preview.created + preview.updated

  return (
    <section className="catalog-card file-review" aria-label="Попередній перегляд">
      <h2 className="import-heading">Попередній перегляд</h2>
      <div className="import-run-counts" role="status">
        <span>Усього рядків<b>{preview.rows.length}</b></span>
        <span>Нові<b>{preview.created}</b></span>
        <span>Оновлення<b>{preview.updated}</b></span>
        <span>Без змін<b>{preview.unchanged}</b></span>
        <span>Прив’язки постачальника<b>{preview.linked}</b></span>
        {skipped > 0 && <span>Пропущено<b>{skipped}</b></span>}
        <span>Помилки<b>{preview.errors}</b></span>
      </div>
      {preview.errors > 0 ? (
        <Alert color="orange" role="alert">Імпорт призупинено. Виправте або пропустіть проблемні рядки й повторіть перевірку.</Alert>
      ) : count === 0 ? <Text size="sm">За вибраними полями змін немає.</Text> : null}
      <Group gap="xs">
        {resolve && <Button size="sm" color="dark" variant="default" disabled={busy} onClick={resolve}>
          {preview.errors ? 'Виправити помилки' : 'Переглянути виправлення'}
        </Button>}
        <TextInput size="sm" aria-label="Пошук у файлі" placeholder="Код, назва або текст зміни" leftSection={<IconSearch size={15} />}
          value={query} onChange={e => { setQuery(e.currentTarget.value); setPage(1) }} />
        <Select size="sm" aria-label="Дія" placeholder="Усі рядки" clearable value={filter}
          data={Object.entries(actions).map(([value, label]) => ({ value, label }))}
          onChange={v => { setFilter(v); setPage(1) }} />
      </Group>
      <div className="file-review-rows">
        <div className="file-review-row file-review-head"><span>Рядок</span><span>Товар</span><span>Дія</span><span>Деталі</span></div>
        {rows.slice((page - 1) * pageSize, page * pageSize).map(row => (
          <div className="file-review-row" key={row.line} data-action={row.action}>
            <span>#{row.line}</span>
            <span><strong>{row.name || '—'}</strong><small>{row.code}</small></span>
            <span>{actions[row.action]}</span>
            <span>{row.details.join(' · ') || '—'}</span>
          </div>
        ))}
        {!rows.length && <Text size="sm" py="md">Немає збігів за цим фільтром.</Text>}
      </div>
      {rows.length > pageSize && <Pagination size="xs" siblings={0} total={Math.ceil(rows.length / pageSize)} value={page} onChange={setPage} />}
      {preview.token && !preview.errors && count > 0 ? (
        <Group justify="space-between">
          <Text size="sm">Підтвердження застосує всі зміни у файлі, включно з іншими сторінками.</Text>
          <Button color="dark" loading={busy} onClick={confirm}>Підтвердити імпорт ({count})</Button>
        </Group>
      ) : null}
    </section>
  )
}

export function CatalogImportForm({ canLink, onResult }: { canLink: boolean; onResult: (run: ImportRun | null) => void }) {
  const [file, setFile] = useState<File | null>(null)
  const [selected, setSelected] = useState<string[]>([])
  const [allowCreate, setAllowCreate] = useState(false)
  const [link, setLink] = useState(false)
  const [partnerId, setPartner] = useState<string | null>(null)
  const [day, setDay] = useState('')
  const [document, setDocument] = useState('')
  const [preview, setPreview] = useState<CatalogFilePreview | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState<'preview' | 'confirm' | null>(null)
  const [help, setHelp] = useState(false)
  const [corrections, setCorrections] = useState<Corrections>({})
  const [originals, setOriginals] = useState<OriginalRows>({})
  const [issuesOpen, setIssuesOpen] = useState(false)
  const [revision, setRevision] = useState(0)
  const suppliers = useApiQuery('catalog-import-suppliers', getImportSuppliers, { enabled: canLink && link })
  const ready = file && (allowCreate || selected.length || link)
    && (!link || (canLink && partnerId && day && document.trim() && suppliers.data?.some(p => p.id === partnerId)))

  function resetReview() {
    setIssuesOpen(false)
    setPreview(null)
    setError(null)
    onResult(null)
  }

  function clearCorrections() {
    setCorrections({})
    setOriginals({})
  }

  function chooseFile(next: File | null) {
    resetReview()
    clearCorrections()
    setSelected([])
    setAllowCreate(false)
    setLink(false)
    setPartner(null)
    setDay('')
    setDocument('')
    const problem = next && (!next.size ? 'Файл порожній.' : next.size > 20 * 1024 * 1024 ? tooLarge
      : !/\.(xlsx|csv|json)$/i.test(next.name) ? 'Оберіть файл XLSX, CSV або JSON.' : null)
    setError(problem)
    setFile(problem ? null : next)
  }

  async function submit(token?: string, edits = corrections) {
    if (!file || !ready || busy) return
    const data = new FormData()
    data.set('file', file)
    data.set('options', JSON.stringify({
      fields: selected, allowCreate, corrections: edits, supplier: link ? { partnerId, day, document: document.trim() } : null,
    }))
    setError(null)
    setBusy(token ? 'confirm' : 'preview')
    setCorrections(edits)
    try {
      if (token) data.set('token', token)
      const response = token ? await confirmCatalog(data) : await previewCatalog(data)
      if (!response.data) {
        setPreview(null)
        setError(response.response.status === 413 ? tooLarge : response.problem?.errors?.file?.[0]
          ?? problemMessage(response.problem, 'Не вдалося обробити файл. Повторіть перевірку.'))
      } else if ('rows' in response.data) {
        setPreview(response.data)
        setRevision(n => n + 1)
        setIssuesOpen(response.data.errors > 0)
      } else {
        chooseFile(null)
        invalidateApiCache()
        onResult(response.data)
      }
    } catch {
      setPreview(null)
      setError(token ? 'Зв’язок перервано. Перед повторною спробою перевірте історію імпортів.' : NETWORK_ERROR)
    } finally {
      setBusy(null)
    }
  }

  return (
    <>
      <section className="catalog-card file-import" aria-labelledby="import-title">
        <Group justify="space-between" gap="xs">
          <h2 id="import-title" className="import-heading"><IconFileImport aria-hidden="true" />Файл товарів</h2>
          <Button variant="subtle" color="gray" size="xs" leftSection={<IconHelpCircle size={16} />}
            onClick={() => setHelp(true)}>Формат файлу</Button>
        </Group>
        <ImportFilePicker label="Файл каталогу" hint="Excel (.xlsx), CSV або JSON · до 20 МБ та 20 000 товарів"
          accept=".xlsx,.csv,.json" file={file} disabled={!!busy} onChange={chooseFile} />
        {file && (
          <>
            <Checkbox.Group label="Які поля оновити в наявних товарах" value={selected}
              description="Порожні клітинки зберігають поточні значення. Для складських товарів ціни та залишки змінюються через склад."
              onChange={value => { resetReview(); setSelected(value) }}>
              <div className="file-fields">
                {fields.map(([value, label]) => <Checkbox key={value} size="sm" value={value} disabled={!!busy} label={label} />)}
              </div>
            </Checkbox.Group>
            <Checkbox label="Дозволити створення нових товарів" checked={allowCreate} disabled={!!busy}
              description="Для нових карток буде використано всі заповнені поля. Товари можуть одразу з’явитися на сайті."
              onChange={e => { resetReview(); setAllowCreate(e.currentTarget.checked) }} />
            {canLink && <Checkbox label="Прив’язати постачальника до всіх товарів у файлі" checked={link} disabled={!!busy}
              onChange={e => { resetReview(); setLink(e.currentTarget.checked) }} />}
            {canLink && link && (
              <>
                <div className="file-supplier">
                  <Select label="Постачальник" required searchable clearable disabled={!!busy} value={partnerId}
                    placeholder={suppliers.isFetching ? 'Завантаження…' : 'Виберіть постачальника'}
                    data={(suppliers.data ?? []).map(p => ({ value: p.id, label: p.title }))}
                    onChange={v => { resetReview(); setPartner(v) }} nothingFoundMessage="Постачальника не знайдено" />
                  <AppDateInput required label="Дата документа" value={day} min="1900-01-01" max={kyivDay(new Date())}
                    disabled={!!busy} onChange={v => { resetReview(); setDay(v) }} />
                  <TextInput label="Документ" placeholder="Номер накладної" maxLength={200} required disabled={!!busy}
                    value={document} onChange={e => { resetReview(); setDocument(e.currentTarget.value) }} />
                </div>
                {suppliers.problem && <Alert color="red">Не вдалося отримати постачальників.
                  <Button variant="subtle" color="dark" size="xs" onClick={suppliers.reload}>Повторити</Button></Alert>}
                <Text size="xs" c="dimmed">Прив’язка діє з дати документа. Складського надходження вона не створює.</Text>
              </>
            )}
            {!preview && Object.keys(corrections).length > 0 && (
              <Group gap="xs">
                <Text size="sm">Рядків із правками або пропусками у чернетці · {Object.keys(corrections).length}</Text>
                <Button variant="default" size="xs" disabled={!!busy} onClick={clearCorrections}>Скинути правки</Button>
              </Group>
            )}
            {!preview && <Group justify="space-between">
              <Text size="sm" c="dimmed">Перевірка файлу не змінює каталог.</Text>
              <Button color="dark" disabled={!ready || !!busy} loading={busy === 'preview'} onClick={() => submit()}>Перевірити файл</Button>
            </Group>}
          </>
        )}
        {error && <Alert color="red" role="alert">{error}</Alert>}
      </section>
      {preview && <Review key={revision} preview={preview} busy={!!busy} confirm={() => submit(preview.token ?? undefined)}
        resolve={preview.errors || Object.keys(corrections).length ? () => setIssuesOpen(true) : undefined} />}
      {preview && issuesOpen && <ImportIssues key={'review-' + revision} preview={preview} corrections={corrections}
        originals={originals} busy={!!busy} onClose={() => setIssuesOpen(false)} onReview={next => {
          setOriginals(previous => rememberOriginals(preview.rows, next, previous))
          void submit(undefined, next)
        }} />}
      <CatalogEditorModal icon={IconFileImport} title="Формат файлу каталогу" opened={help} onClose={() => setHelp(false)}>
        <div className="import-guide">
          <h3>Excel та CSV</h3>
          <p>В Excel читається перший аркуш. Збережіть коди й штрихкоди як текст, а формули замініть значеннями. Для CSV виберіть UTF-8 і роздільник «,» або «;».</p>
          <code>navkolo_id;code;sku;name;group;price;old_price;stock;barcode;brand;variant_group;variant_label;description</code>
          <a className="catalog-link" download="catalog.csv" href={'data:text/csv;charset=utf-8,' + encodeURIComponent('\uFEFFnavkolo_id;code;sku;name;group;price;old_price;stock;barcode;brand;variant_group;variant_label;description\r\n')}>Завантажити шаблон CSV</a>
          <p>Для артикулів і кодів підтримується числова маска з нулів, наприклад 00000000. Дати в полях цін і залишків потрібно виправити. У вікні проблем можна змінити значення чи пропустити рядок без редагування файлу.</p>
          <h3>JSON</h3>
          <p>Масив об’єктів. Для полів із кількох слів використовуйте navkoloId, sourceCode, groupRef, oldPrice, variantGroup, variantLabel, imageUrls. Штрихкод передавайте рядком у barcode.</p>
          <h3>Як знайти товар</h3>
          <p>Для оновлення достатньо code або navkolo_id та потрібних колонок. Для прив’язки постачальника вистачить одного ідентифікатора.</p>
          <p>Для створення потрібні navkolo_id, sku або code, name, group і price. Група має відповідати категорії сайту. Без stock початковий залишок дорівнює нулю.</p>
        </div>
      </CatalogEditorModal>
    </>
  )
}
