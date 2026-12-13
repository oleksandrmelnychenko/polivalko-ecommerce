import type { components } from '@polivalko/shared/api/schema'

type Query = { text: string; suggest: boolean; intent: string }
export type Group = {
  id: string
  label: string
  kind: string
  prio: string
  lead: string
  path: string
  note: string
  when?: string
  idea?: string
  draft: boolean
  queries: Query[]
  brief?: { h1: string; title: string; body: string; links?: string[]; cta?: string }
}
type Plan = { date: string; groups: Group[]; overlaps: { a: string; b: string; action: string }[] }
export type Catalog = Omit<components['schemas']['OrganicCatalogDto'], 'plan'> & { plan: Plan }
type Product = Catalog['products'][number]
type Period = { start: string; end: string; partial: boolean }
type Metrics = [clicks: number, impressions: number, position: number]
type Pair = [text: string, clicks: number, impressions: number, position: number, fresh: boolean]
type Sales = [sessions: number, carts: number, checkouts: number, purchases: number, revenue: number]
export type Search = Period & { pages: Record<string, Metrics>; queries: Record<string, Pair[]> }
type IndexEntry = { day: string; verdict: string; canonical?: string | null; coverage: string }
export type Report = {
  configured: boolean
  gaEnabled?: boolean
  attempt?: string | null
  failed?: string[] | null
  search?: Search
  ga?: Period & { pages: Record<string, Sales> }
  inspection?: { pages: Record<string, IndexEntry>; total: number; checked: string }
}
export type Row = {
  path: string
  kind: string
  label: string
  title?: string | null
  product?: Product
  groups: Group[]
  target: string
  issues: string[]
  opportunities: string[]
  draft: boolean
  absent: boolean
  search?: Metrics
  ga?: Sales
  queries: Pair[]
  index?: IndexEntry
}
export const site = 'https://www.poli-valko.com/'
const safePath = /^\/(?:[a-z0-9-]+(?:\/[a-z0-9-]+){0,2})?(?:\?page=[1-9]\d{0,4})?$/

function metrics(values: unknown[]): boolean {
  return values.length === 3 && values.every(v => typeof v === 'number' && Number.isFinite(v) && v >= 0)
    && Number.isInteger(values[0]) && Number.isInteger(values[1]) && Number(values[2]) > 0
}

export function importSearch(text: string): Search {
  const data = JSON.parse(text)
  const validDate = (v: string) => /^\d{4}-\d{2}-\d{2}$/.test(v) && new Date(v).toISOString().startsWith(v)
  if (data?.site !== site || data.version !== 1 || !validDate(data.start) || !validDate(data.end) || data.start > data.end
    || !data.pages || !data.queries || typeof data.pages !== 'object' || typeof data.queries !== 'object'
    || Array.isArray(data.pages) || Array.isArray(data.queries) || !Object.keys(data.pages).length) throw Error()
  for (const [path, values] of Object.entries(data.pages)) {
    if (!safePath.test(path) || !Array.isArray(values) || !metrics(values)) throw Error()
  }
  for (const [path, values] of Object.entries(data.queries)) {
    if (!Object.hasOwn(data.pages, path) || !Array.isArray(values)) throw Error()
    for (const pair of values) {
      if (!Array.isArray(pair) || pair.length !== 5 || typeof pair[0] !== 'string' || !metrics(pair.slice(1, 4))
        || typeof pair[4] !== 'boolean') throw Error()
    }
  }
  return { start: data.start, end: data.end, partial: true, pages: data.pages, queries: data.queries }
}

export function normalize(s: string) {
  return s.toLowerCase().replace(/['’ʼ]/g, '').replace(/[^\p{L}\p{N}]+/gu, ' ').trim()
}

function targetFor(p: Product) {
  return (p.brand && !normalize(p.name).includes(normalize(p.brand)) ? p.name + ' ' + p.brand : p.name).toLowerCase()
}

export function buildRows(catalog: Catalog, report?: Report): Row[] {
  const rows = new Map<string, Row>()
  const titles = new Map<string, Row[]>()
  const groups = new Map(catalog.plan.groups.map(g => [g.id, g]))
  const add = (path: string, label: string, kind: string, title?: string | null, product?: Product) => {
    const row: Row = {
      path, label, kind, title, product, target: product ? targetFor(product) : label.toLowerCase(),
      groups: [], issues: [], opportunities: [], draft: false, absent: false,
      search: report?.search?.pages[path], queries: report?.search?.queries[path] ?? [],
      ga: report?.ga?.pages[path], index: report?.inspection?.pages[path],
    }
    rows.set(path, row)
    if (title && normalize(title)) {
      const key = normalize(title)
      const matches = titles.get(key) ?? []
      matches.push(row)
      titles.set(key, matches)
    }
    return row
  }
  for (const c of catalog.categories) add('/catalog/' + c.slug, c.name, 'Категорія', c.seoTitle)
  for (const p of catalog.products) {
    const row = add('/product/' + p.slug, p.name, 'Товар', p.seoTitle, p)
    if (!p.photo) row.issues.push('Додайте фото, щоб товар міг потрапити до карти сайту.')
    if (!p.attributes) row.issues.push('Заповніть характеристики за специфікацією товару.')
    if (!p.description) row.issues.push('Додайте короткий опис застосування та сумісності.')
  }
  for (const g of groups.values()) {
    const existing = rows.get(g.path)
    const row = existing ?? add(g.path, g.label, g.kind)
    row.groups.push(g)
    if (row.groups.length === 1 || g.kind !== 'Вибірка') row.target = g.lead
    if (!existing) {
      row.draft = g.draft
      row.absent = g.kind === 'Категорія' || g.kind === 'Товар' || g.kind === 'Вибірка'
      if (row.absent) row.issues.push('Адреси немає серед видимих сторінок каталогу. Перевірте видимість або нову адресу.')
    }
  }
  for (const source of [report?.search, report?.ga, report?.inspection]) {
    for (const path of Object.keys(source?.pages ?? {})) {
      if (!rows.has(path) && safePath.test(path)) add(path, path, 'Інша сторінка')
    }
  }
  for (const matches of titles.values()) {
    if (matches.length > 1) {
      for (const row of matches) {
        const other = matches[row === matches[0] ? 1 : 0]
        row.issues.push('Однаковий SEO-заголовок у ' + matches.length + ' сторінок. Порівняйте з ' + other.path)
      }
    }
  }
  for (const pair of catalog.plan.overlaps) {
    for (const [a, b] of [[pair.a, pair.b], [pair.b, pair.a]]) {
      const g = groups.get(a)
      const other = groups.get(b)
      if (g && other) rows.get(g.path)?.opportunities.push('Можливий перетин із «' + other.label + '». ' + pair.action)
    }
  }
  for (const row of rows.values()) {
    const { index, search, ga } = row
    if (index && index.verdict !== 'PASS') row.issues.unshift('Перевірте індексацію в Google. ' + (index.coverage || index.verdict))
    if (index?.canonical && index.canonical !== row.path) {
      row.issues.unshift('Google обрав іншу канонічну адресу ' + index.canonical + '. Звірте вміст та посилання.')
    }
    if (search) {
      const [clicks, impressions, position] = search
      if (impressions >= 20 && clicks / impressions < 0.02) {
        row.opportunities.unshift(position <= 10
          ? 'Низький CTR у першій десятці. Звірте заголовок і опис із запитами Google та пропозицією на сторінці.'
          : 'Є покази за межами першої десятки. Розкрийте головний запит у тексті та додайте посилання із суміжних категорій.')
      }
    }
    if (ga && ga[0] >= 20 && !ga[1] && !ga[3] && ['Товар', 'Категорія', 'Бренд у розділі'].includes(row.kind)) {
      row.opportunities.push('Є органічні сеанси без додавань у кошик. Перевірте наявність, ціну, кнопку покупки й подію GA4.')
    }
  }
  return Array.from(rows.values()).sort((a, b) =>
    Number(!!b.opportunities.length) - Number(!!a.opportunities.length)
    || (b.search?.[1] ?? 0) - (a.search?.[1] ?? 0)
    || (b.ga?.[0] ?? 0) - (a.ga?.[0] ?? 0)
    || Number(b.groups.some(g => g.prio === 'P1')) - Number(a.groups.some(g => g.prio === 'P1'))
    || b.groups.length - a.groups.length || b.issues.length - a.issues.length)
}

export function matches(row: Row, phrase: string) {
  const q = normalize(phrase)
  return !q || [row.label, row.path, row.product?.sku, row.product?.brand, row.target, row.title,
    ...row.groups.flatMap(g => [g.label, g.id, ...g.queries.map(item => item.text)]),
    ...row.queries.map(pair => pair[0])].some(value => value && normalize(value).includes(q))
}
