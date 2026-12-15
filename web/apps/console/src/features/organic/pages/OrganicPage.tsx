import { ProductCode } from '@/shared/ui/ProductCode'
import { Badge, Button, CloseButton, Drawer, Group as Flex, Pagination, Select, TextInput } from '@mantine/core'
import { IconArrowUpRight, IconRefresh, IconSearch, IconUpload } from '@tabler/icons-react'
import { useDeferredValue, useMemo, useState } from 'react'
import { Link } from 'react-router-dom'
import { usePermissions } from '@/features/auth'
import { api } from '@/shared/api/client'
import { readBusiness } from '@/shared/api/readBusiness'
import { useApiQuery } from '@/shared/api/useApiQuery'
import { PermissionKeys } from '@/shared/auth/permissionKeys'
import { FilterBar } from '@/shared/ui/FilterBar'
import { PageHeader } from '@/shared/ui/PageHeader'
import { PageState } from '@/shared/ui/PageState'
import { TableChip } from '@/shared/ui/TableChip'
import { buildRows, importSearch, matches, site, type Catalog, type Report, type Row, type Search } from './organic'
import './organic.css'

const title = 'SEO'
const number = new Intl.NumberFormat('uk-UA', { maximumFractionDigits: 2 })
const fmt = (value?: number) => value == null ? '—' : number.format(value)
const date = (iso: string) => iso.split('-').reverse().join('.')
const range = (p: { start: string; end: string }) => date(p.start) + ' – ' + date(p.end)
const timestamp = new Intl.DateTimeFormat('uk-UA', { dateStyle: 'short', timeStyle: 'short', timeZone: 'Europe/Kyiv' })
const pageSize = 25

const filters = {
  'Усі сторінки': () => true,
  'З показами': (r: Row) => !!r.search?.[1],
  'Можливості': (r: Row) => !!r.opportunities.length,
  'Нові запити': (r: Row) => r.queries.some(item => item[4]),
  'Індексація': (r: Row) => !!r.index,
  'Проблеми': (r: Row) => !!r.issues.length,
  'Проєкти': (r: Row) => r.draft,
}
type Filter = keyof typeof filters

function Details({ row, catalog }: { row: Row; catalog: Catalog }) {
  const { can } = usePermissions()
  const { product, search, ga, index } = row
  const category = catalog.categories.find(c => '/catalog/' + c.slug === row.path)
  return (
    <div className="organic-detail">
      <section>
        <small>{row.kind}{product ? ' · Артикул ' + product.sku : ''}</small>
        <h2>{row.label}</h2>
        <p>{row.path}</p>
        <Flex gap="xs">
          {!row.draft && !row.absent && <Button size="xs" variant="default" component="a"
            href={site + row.path.slice(1)} target="_blank" rel="noreferrer" rightSection={<IconArrowUpRight size={14} />}>На сайті</Button>}
          {product && <Button size="xs" component={Link} to={'/catalog/products/' + product.id}>Картка товару</Button>}
          {category && can(PermissionKeys.Catalog.ManageCategories) &&
            <Button size="xs" component={Link} to={'/catalog/categories?id=' + category.id}>Картка категорії</Button>}
          {can(PermissionKeys.Site.ManageSeo) &&
            <Button size="xs" component={Link} to="/site/seo?tab=templates" variant="light">Меташаблони</Button>}
        </Flex>
        {row.title && <p>Поточний SEO-заголовок · {row.title}</p>}
        {!row.groups.length && <p>Запит для перевірки · <b>{row.target}</b></p>}
      </section>
      {(row.issues.length + row.opportunities.length > 0 || index) && <section>
        <h3>Що перевірити</h3>
        {index && <p>Google · {date(index.day)} · {index.coverage || index.verdict}</p>}
        {[...row.issues, ...row.opportunities].map(action => <p key={action}>{action}</p>)}
      </section>}
      {search && <section>
        <h3>Google Search Console</h3>
        <p>{fmt(search[1])} показів · {fmt(search[0])} кліків · CTR {fmt(search[0] * 100 / search[1])}% · позиція {fmt(search[2])}</p>
        {row.queries.length > 0 && <table>
          <thead><tr><th>Запит</th><th>Покази</th><th>Кліки</th><th>Позиція</th></tr></thead>
          <tbody>{row.queries.map(([q, c, i, p, fresh]) => <tr key={q}>
            <td>{q} {fresh && <Badge size="xs">Новий</Badge>}</td><td>{fmt(i)}</td><td>{fmt(c)}</td><td>{fmt(p)}</td>
          </tr>)}</tbody>
        </table>}
        <small>Видимі запити можуть пояснювати лише частину показів. Нові запити не траплялись у попередньому 28-денному звіті.</small>
      </section>}
      {ga && <section>
        <h3>GA4 · вхід із пошуку Google</h3>
        <p>Сеанси · {fmt(ga[0])}　Додавання в кошик · {fmt(ga[1])}　Початки оформлення · {fmt(ga[2])}</p>
        <p>Покупки · {fmt(ga[3])}　Дохід · {fmt(ga[4])} ₴</p>
        <small>Подія покупки може передувати оплаті. Для підтвердження звірте замовлення з обліком.</small>
      </section>}
      {row.groups.map(g => <section key={g.id}>
        <small>{g.prio} · {g.kind} · {g.when}</small>
        <h3>{g.label}</h3>
        <p>{g.note}</p>
        {g.idea && <p>Ідея окремої сторінки · {g.idea}</p>}
        {g.brief && <div className="organic-brief">
          <strong>Пропозиція для редактора</strong>
          <p>H1 · {g.brief.h1}</p><p>Title · {g.brief.title}</p><p>{g.brief.body}</p>
          {g.brief.cta && <p>Дія · {g.brief.cta}</p>}
          {g.brief.links?.length ? <p>Внутрішні посилання · {g.brief.links.map(id => catalog.plan.groups.find(other => other.id === id)?.label).filter(Boolean).join(', ')}</p> : null}
        </div>}
        <table><thead><tr><th>Цільовий запит</th><th>Намір</th><th>Джерело</th></tr></thead>
          <tbody>{g.queries.map(q => <tr key={q.text}>
            <td>{q.text}</td><td>{q.intent}</td><td>{q.suggest ? 'Підказка Google' : 'Гіпотеза'}</td>
          </tr>)}</tbody>
        </table>
      </section>)}
    </div>
  )
}

function Workspace({ catalog, report, status }: { catalog: Catalog; report?: Report; status: string }) {
  const [snapshot, setSnapshot] = useState<Search>()
  const [error, setError] = useState(false)
  const [query, setQuery] = useState('')
  const [kind, setKind] = useState('Усі типи')
  const [filter, setFilter] = useState<Filter>('Усі сторінки')
  const [page, setPage] = useState(1)
  const [selected, setSelected] = useState('')
  const deferred = useDeferredValue(query)
  // An imported snapshot is isolated, never combined with live GA or inspections.
  const source = useMemo(() => snapshot ? { configured: false, search: snapshot } : report, [snapshot, report])
  const rows = useMemo(() => buildRows(catalog, source), [catalog, source])
  const { search, ga, inspection } = source ?? {}
  const groups = catalog.plan.groups
  const types = ['Усі типи', ...Array.from(new Set(rows.map(r => r.kind))).sort()]
  const result = useMemo(() => rows.filter(row => filters[filter](row)
    && (kind === 'Усі типи' || kind === row.kind) && matches(row, deferred)), [rows, filter, kind, deferred])
  const pages = Math.ceil(result.length / pageSize)
  const current = Math.min(page, pages || 1)
  const detail = rows.find(row => row.path === selected)
  const totals = result.reduce((t, r) => {
    if (r.search) { t.impressions += r.search[1]; t.clicks += r.search[0]; t.gsc++ }
    if (r.ga) { t.sessions += r.ga[0]; t.revenue += r.ga[4]; t.ga++ }
    return t
  }, { impressions: 0, clicks: 0, gsc: 0, ga: 0, revenue: 0, sessions: 0 })

  function reset() {
    setPage(1)
    setFilter('Усі сторінки')
    setKind('Усі типи')
    setQuery('')
    setError(false)
  }

  async function load(file: File) {
    try {
      if (file.size > 8_000_000) throw Error()
      setSnapshot(importSearch(await file.text()))
      reset()
    } catch { setError(true) }
  }

  return (
    <div className="organic">
      <div className="organic-panel">
        <div className="organic-heading">
          <div>
            <h2>Семантичне ядро</h2>
            <small>{groups.length} груп · {fmt(groups.reduce((n, g) => n + g.queries.length, 0))} запитів · план від {date(catalog.plan.date)}</small>
          </div>
          {snapshot
            ? <Button variant="default" size="xs" onClick={() => { setSnapshot(undefined); reset() }}>Закрити знімок</Button>
            : <label className="organic-import"><IconUpload size={15} />Відкрити знімок GSC
                <input aria-label="Відкрити знімок GSC" type="file" accept=".json,application/json"
                  onChange={e => { const file = e.target.files?.[0]; e.target.value = ''; if (file) void load(file) }} /></label>}
        </div>
        {error && <p role="alert">Потрібен файл знімка Poli-Valko-GSC-import.json обсягом до 8 МБ.</p>}
        <div className="organic-sources">
          {snapshot ? <b>Локальний знімок · лише в цій вкладці</b> : !report?.configured &&
            <span>{status === 'forbidden' ? 'Для звітів Google потрібен перегляд облікових реєстрів.'
              : status === 'loading' ? 'Завантажуємо звіти Google…' : status === 'error' ? 'Сервіс звітів Google недоступний.'
              : 'Автоматичне оновлення Google не підключено.'}</span>}
          {search ? <span>GSC · {range(search)} · {fmt(Object.keys(search.pages).length)} адрес{search.partial && ' · вибірка'}</span>
            : report?.configured && <span>GSC · очікуємо звіт</span>}
          {!snapshot && report?.configured && <span>GA4 · {ga ? range(ga) + (ga.partial ? ' · вибірка' : '') : report.gaEnabled ? 'очікуємо звіт' : 'не підключено'}</span>}
          {!snapshot && report?.configured && report.attempt && <span>Остання спроба · {timestamp.format(new Date(report.attempt))} за Києвом</span>}
          {inspection && <span>Індексація · {fmt(Object.keys(inspection.pages).length)} з {fmt(inspection.total)} адрес · {date(inspection.checked)}</span>}
        </div>
        {!snapshot && report?.failed?.length ? <p role="alert">Не оновлено {report.failed.map(key =>
          ({ ga: 'GA4', search: 'GSC', inspection: 'індексацію', publisher: 'звіти Google' })[key]).join(', ')}. Збережено попередні дані, якщо вони були. Повторна спроба відбудеться автоматично.</p> : null}
        <div className="organic-stats">
          <div><small>Сторінки у вибірці</small><strong>{fmt(result.length)}</strong></div>
          <div><small>Покази GSC</small><strong>{totals.gsc ? fmt(totals.impressions) : '—'}</strong></div>
          <div><small>Кліки GSC</small><strong>{totals.gsc ? fmt(totals.clicks) : '—'}</strong></div>
          <div><small>Сеанси GA4</small><strong>{totals.ga ? fmt(totals.sessions) : '—'}</strong></div>
          <div><small>Дохід GA4</small><strong>{totals.ga ? fmt(totals.revenue) + ' ₴' : '—'}</strong></div>
        </div>
        <small>Суми за вибраними адресами. Прочерк означає відсутність даних. {ga && 'GA4 відображає події для google / organic. Оплату слід звіряти з обліком.'}</small>
      </div>
      <div className="organic-panel organic-table-panel">
        <FilterBar
          label="Фільтри сторінок SEO"
          search={
            <>
              <Select
                className="app-status-select"
                aria-label="Вибірка сторінок"
                allowDeselect={false}
                data={Object.keys(filters)}
                value={filter}
                onChange={v => { setFilter((v as Filter) ?? 'Усі сторінки'); setPage(1) }}
              />
              <TextInput
                className="app-filter-wide"
                leftSection={<IconSearch size={16} />}
                rightSection={query ? <CloseButton size="sm" aria-label="Очистити пошук" onClick={() => { setQuery(''); setPage(1) }} /> : undefined}
                value={query}
                aria-label="Пошук"
                placeholder="Запит, сторінка, артикул або бренд"
                onChange={e => { setQuery(e.target.value); setPage(1) }}
              />
              <Select
                className="organic-type-select"
                aria-label="Тип сторінки"
                data={types}
                value={kind}
                allowDeselect={false}
                onChange={v => { setKind(v ?? 'Усі типи'); setPage(1) }}
              />
            </>
          }
          actions={pages > 1 ? <Pagination size="sm" total={pages} value={current} onChange={setPage} siblings={1} /> : null}
        />
        {result.length ? <>
          <div className="organic-scroll">
            <table className="organic-table">
              <thead><tr>
                <th>Сторінка</th>
                <th>Тип</th>
                {ga && <th className="organic-num">Дохід, ₴</th>}
                <th>Цільовий запит</th>
                <th>Що зробити</th>
                <th className="organic-num">Покази</th>
                <th className="organic-num">Кліки</th>
                <th className="organic-num">CTR</th>
                <th className="organic-num">Позиція</th>
                {ga && <>
                  <th className="organic-num">Сеанси</th>
                  <th className="organic-num">Кошик</th>
                  <th className="organic-num">Покупки</th>
                </>}
              </tr></thead>
              <tbody>{result.slice((current - 1) * pageSize, current * pageSize).map(row => {
                const isP1 = row.groups.some(g => g.prio === 'P1')
                const hasFresh = row.queries.some(q => q[4])
                const ctr = row.search?.[1] ? fmt(row.search[0] * 100 / row.search[1]) + '%' : '—'
                return (
                  <tr
                    key={row.path}
                    className="organic-row app-row-clickable"
                    onClick={(event) => {
                      if (event.target instanceof HTMLElement && event.target.closest('a, button, input')) return
                      setSelected(row.path)
                    }}
                  >
                    <td className="organic-cell-page" data-label="Сторінка">
                      <button
                        type="button"
                        className="organic-link"
                        onClick={e => { e.stopPropagation(); setSelected(row.path) }}
                      >
                        {row.label}
                      </button>
                      <ProductCode id={row.product?.id} />{row.product?.sku && <span className="organic-sku">Арт. {row.product.sku}</span>}
                    </td>
                    <td className="organic-cell-kind" data-label="Тип">
                      <div className="organic-kind-wrap">
                        <TableChip tone="neutral" value={row.kind} />
                        {isP1 && <TableChip tone="warning" value="P1" />}
                      </div>
                    </td>
                    {ga && (
                      <td className="organic-num app-money" data-empty={row.ga?.[4] == null || undefined} data-label="Дохід, ₴">{fmt(row.ga?.[4])}</td>
                    )}
                    <td className="organic-cell-query" data-label="Цільовий запит">
                      {row.target || '—'}
                    </td>
                    <td className="organic-cell-action" data-label="Що зробити">
                      {(row.index || hasFresh) && (
                        <div className="organic-badges">
                          {row.index && <TableChip tone={row.index.verdict === 'PASS' ? 'success' : 'warning'} value={row.index.coverage || row.index.verdict} />}
                          {hasFresh && <TableChip tone="document" value="Новий запит" />}
                        </div>
                      )}
                      <div className="organic-action">{row.issues[0] ?? row.opportunities[0] ?? row.groups[0]?.note ?? 'Звірте цільовий запит із попитом у Google.'}</div>
                    </td>
                    <td className="organic-num app-number" data-empty={row.search?.[1] == null || undefined} data-label="Покази">{fmt(row.search?.[1])}</td>
                    <td className="organic-num app-number" data-empty={row.search?.[0] == null || undefined} data-label="Кліки">{fmt(row.search?.[0])}</td>
                    <td className="organic-num app-number" data-empty={!row.search?.[1] || undefined} data-label="CTR">{ctr}</td>
                    <td className="organic-num app-number" data-empty={row.search?.[2] == null || undefined} data-label="Позиція">{fmt(row.search?.[2])}</td>
                    {ga && <>
                      <td className="organic-num app-number" data-empty={row.ga?.[0] == null || undefined} data-label="Сеанси">{fmt(row.ga?.[0])}</td>
                      <td className="organic-num app-number" data-empty={row.ga?.[1] == null || undefined} data-label="Кошик">{fmt(row.ga?.[1])}</td>
                      <td className="organic-num app-number" data-empty={row.ga?.[3] == null || undefined} data-label="Покупки">{fmt(row.ga?.[3])}</td>
                    </>}
                  </tr>
                )
              })}</tbody>
            </table>
          </div>
          {pages > 1 && (
            <div className="organic-footer app-table-bottom-pager">
              <span className="organic-footer-summary">
                Показано {(current - 1) * pageSize + 1}–{Math.min(current * pageSize, result.length)} з {fmt(result.length)}
              </span>
              <Pagination size="sm" total={pages} value={current} onChange={setPage} siblings={1} />
            </div>
          )}
        </> : <PageState kind="empty" title="Немає сторінок за цими умовами"
          action={<Button variant="default" onClick={reset}>Скинути фільтри</Button>} />}
      </div>
      <Drawer title="План для сторінки" size="lg" opened={!!detail} onClose={() => setSelected('')} position="right">
        {detail && <Details row={detail} catalog={catalog} />}
      </Drawer>
    </div>
  )
}

export function OrganicPage() {
  const { can } = usePermissions()
  const allowed = can(PermissionKeys.Accounting.View)
  const catalog = useApiQuery('organic-catalog', signal => api.GET('/api/v1/console/catalog/products/organic', { signal, cache: 'no-store' }))
  const google = useApiQuery('organic-google', signal => readBusiness<Report>('organic', '', signal), { enabled: allowed })
  return <>
    <PageHeader title={title} actions={<Button size="xs" variant="default" leftSection={<IconRefresh size={15} />}
      loading={catalog.isFetching || google.isFetching}
      onClick={() => { catalog.reload(); if (allowed) google.reload() }}>Перечитати звіт</Button>} />
    {catalog.data ? <Workspace catalog={catalog.data as Catalog} report={allowed ? google.data : undefined} status={allowed ? google.status : 'forbidden'} />
      : <PageState kind={catalog.status === 'forbidden' ? 'forbidden' : catalog.isLoading ? 'loading' : 'error'} onRetry={catalog.reload} />}
  </>
}
