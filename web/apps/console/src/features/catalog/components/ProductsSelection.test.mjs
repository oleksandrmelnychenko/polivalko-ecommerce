import assert from 'node:assert/strict'
import { existsSync, readFileSync } from 'node:fs'
import { createRequire } from 'node:module'
import test from 'node:test'
import { runInThisContext } from 'node:vm'
import { createElement as h } from 'react'
import { renderToStaticMarkup } from 'react-dom/server'
import ts from 'typescript'

const require = createRequire(import.meta.url)
const { MantineProvider } = require('@mantine/core')
const { MemoryRouter } = require('react-router-dom')
const dependencies = {
  'react-dom': { createPortal: children => children },
  '@/shared/ui/ListPage': { ListPageFooter: ({ children }) => children },
  '@polivalko/shared/lib/searchEngine': {},
  '@polivalko/shared/lib/format': {},
  '@polivalko/shared/lib/images': {},
  '@/shared/lib/siteUrl': { siteUrl: path => path },
  '@/shared/ui/Money': { Money: () => null, NumberValue: () => null },
  '@/shared/ui/TableChip': { TableChip: () => null },
  '../lib/productFilters': { productName: row => row.name, productHref: id => '/' + id },
  './LabelChip': {},
  './StockText': { LOW_STOCK: 0 },
}

function load(url) {
  const { outputText } = ts.transpileModule(readFileSync(url, 'utf8'), {
    compilerOptions: { module: ts.ModuleKind.CommonJS, jsx: ts.JsxEmit.ReactJSX, target: ts.ScriptTarget.ES2022 },
  })
  const result = {}
  runInThisContext(`(exports, require, document) => { ${outputText}\n }`)(result, name => {
    if (name.endsWith('.css')) return {}
    if (dependencies[name]) return dependencies[name]
    if (!name.startsWith('.')) return require(name)
    const source = new URL(name + '.ts', url)
    return load(existsSync(source) ? source : new URL(name + '.tsx', url))
  }, { body: {} })
  return result
}

test('archive and permanent deletion have independent permissions', () => {
  const { ProductsBulkMenu } = load(new URL('./ProductsBulkBar.tsx', import.meta.url))
  for (const canEdit of [false, true]) {
    for (const canDelete of [false, true]) {
      const html = renderToStaticMarkup(h(MantineProvider, null, h(ProductsBulkMenu, { position: { x: 0, y: 0 }, count: 2, pending: null, canEdit, canDelete, onMerge: () => {} })))
      assert.equal(html.includes('Об’єднати дублікати'), canEdit && canDelete)
      assert.equal(html.includes('В архів'), canEdit)
      assert.equal(html.includes('Видалити назавжди'), canDelete)
    }
  }
})

const { DataTable } = load(new URL('../../../shared/ui/data-table/DataTable.tsx', import.meta.url))
const { ProductsTiles } = load(new URL('./ProductsTiles.tsx', import.meta.url))
const rows = [{ id: 'p1', name: 'Кран', sku: 'PV-1', internalCode: '004411', supplierSku: 'PV-1', stock: 5, labels: [], hasDescription: true }]
const selection = { selected: new Set(), onChange() {} }

for (const [view, render] of [
  ['table', isFetching => h(DataTable, { isFetching, selection, data: rows, getRowId: row => row.id, columns: [{ id: 'name', header: 'Назва', cell: row => row.name }] })],
  ['tiles', isFetching => h(ProductsTiles, { isFetching, selection, rows, isLoading: false })],
]) {
  test(`${view} disables select-all and individual rows while the preceding page is shown`, () => {
    for (const isFetching of [false, true]) {
      const html = renderToStaticMarkup(h(MantineProvider, null, h(MemoryRouter, null, render(isFetching))))
      if (view === 'tiles') {
        assert.match(html, /Код 004411/)
        assert.match(html, /Арт. PV-1/)
      }
      const boxes = html.match(/<input[^>]+type="checkbox"[^>]*>/g) ?? []
      assert.equal(boxes.length, 2)
      for (const box of boxes) assert.equal(/\sdisabled=/.test(box), isFetching)
    }
  })
}
