import assert from 'node:assert/strict'
import test from 'node:test'
import { buildRows, importSearch, matches, site } from './organic.ts'

const path = '/catalog/test'
const group = { path, id: 'a', label: 'Дощувачі', kind: 'Категорія', lead: 'дощувачі', queries: [{ text: 'газон' }] }
const catalog = {
  categories: [{ slug: 'test', name: 'Дощувачі', seoTitle: 'Полив' }],
  products: [{ id: '123', slug: 'x', name: 'Модель', brand: 'Hunter', sku: '987', seoTitle: 'полив' }],
  plan: { groups: [group, { ...group, id: 'b', kind: 'Вибірка', lead: 'імпульсні' }], overlaps: [] },
}
const input = { version: 1, site, start: '2026-11-01', end: '2026-11-30', pages: { [path]: [0, 30, 7] }, queries: {} }

test('one page with two clusters counts once and shows the low CTR action', () => {
  const rows = buildRows(catalog, { search: importSearch(JSON.stringify(input)) })
  assert.equal(rows.length, 2)
  assert.equal(rows[0].groups.length, 2)
  assert.equal(rows[0].target, 'дощувачі')
  assert.match(rows[0].opportunities[0], /CTR/)
  assert.equal(rows.filter(r => r.search).length, 1)
  assert.ok(matches(rows[0], 'ГаЗон'))
  assert.equal(rows[1].search, undefined)
  assert.ok(matches(rows[1], '987'))
  assert.equal(rows[1].target, 'модель hunter')
  assert.ok(rows[1].issues.some(s => s.includes('характеристики')))
  assert.ok(rows.every(r => r.issues.some(s => s.includes('заголовок'))))
})

test('no GSC data does not imply index exclusion and no GA data does not imply lost sales', () => {
  const row = buildRows({ ...catalog, products: [] })[0]
  assert.deepEqual(row.issues, [])
  assert.deepEqual(row.opportunities, [])
  assert.equal(row.index, undefined)
  const result = buildRows(catalog, {
    inspection: { pages: { [path]: { verdict: 'FAIL', coverage: 'Виключено', canonical: '/catalog/other' } } },
    ga: { pages: { [path]: [24, 0, 0, 0, 0] } },
  }).find(r => r.path === path)
  assert.ok(result.issues.some(s => s.includes('канонічну')))
  assert.ok(result.issues.some(s => s.includes('Виключено')))
  assert.match(result.opportunities[0], /кошик/)
})

test('keeps paginated GSC rows distinct without allowing arbitrary query strings', () => {
  const paginated = { ...input, pages: { ...input.pages, [path + '?page=57']: [0, 1, 10] } }
  const rows = buildRows(catalog, { search: importSearch(JSON.stringify(paginated)) })
  assert.equal(rows.filter(r => r.search).length, 2)
  assert.throws(() => importSearch(JSON.stringify({ ...input, pages: { [path + '?key=x']: [0, 1, 10] } })))
})

test('local snapshots reject foreign domains, unsafe paths, inconsistent dates and corrupt metrics', () => {
  for (const invalid of [{ site: 'https://example.org/' }, { pages: { '//example.org': [0, 20, 7] } },
    { start: '2026-11-31' }, { end: '2024-10-10' }, { pages: { [path]: [0, -1, 1] } },
    { queries: { '/different': [] } }, { queries: { [path]: [['x', 0, 1, 1, 'false']] } }]) {
    assert.throws(() => importSearch(JSON.stringify({ ...input, ...invalid })))
  }
})
