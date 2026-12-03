import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import { createRequire } from 'node:module'
import test from 'node:test'
import { runInThisContext } from 'node:vm'
import { createElement } from 'react'
import { renderToStaticMarkup } from 'react-dom/server'
import ts from 'typescript'

const require = createRequire(import.meta.url)
const source = readFileSync(new URL('./SupplierOrders.tsx', import.meta.url), 'utf8')
const { outputText } = ts.transpileModule(source, {
  compilerOptions: { module: ts.ModuleKind.CommonJS, jsx: ts.JsxEmit.ReactJSX, target: ts.ScriptTarget.ES2022 },
})
const dependencies = {
  '@/shared/lib/salesFormat': { dateLabel: s => s },
  '@/shared/ui/DocumentLink': { DocumentLink: ({ children }) => createElement('span', null, children) },
  '../lib/insights': { numberFormat: new Intl.NumberFormat('uk-UA') },
}
const component = {}
runInThisContext(`(exports,require) => { ${outputText}\n }`)(component, name => dependencies[name] ?? require(name))

function summary(lines) {
  const orders = lines.map(([remaining, unit, timing = 'within'], i) => ({
    id: String(i), ordered: 20, received: remaining == null ? null : 20 - remaining, remaining, unit, timing,
    day: '2026-12-02', eta: '2026-12-06',
  }))
  const html = renderToStaticMarkup(createElement(component.SupplierOrders, { supply: { orders, confirmed: 0, inTransit: 0 }, unit: 'шт' }))
  return html.match(/<summary>(.*?)<\/summary>/)[1]
}

test('a supplier receipt awaiting reconciliation has no known outstanding quantity', () => {
  assert.match(summary([[null, 'шт']]), /^Кількість до отримання потрібно уточнити\./)
})

test('only known outstanding quantities contribute, grouped by unit and scoped to the warehouse', () => {
  const mixed = summary([[1.5, 'шт'], [2, 'шт'], [null, 'шт'], [0.25, 'кг'], [8, 'шт', 'other-store']])
  assert.match(mixed, /^Відомий залишок за замовленнями · 3,5 шт, 0,25 кг\. Решту потрібно уточнити\./)
  assert.match(summary([[3, 'шт'], [null, 'шт', 'other-store']]), /^Ще очікуємо за замовленнями · 3 шт\. Очікуємо/)
  assert.equal(summary([[null, 'шт', 'other-store']]), 'Є замовлення лише для іншого складу або організації')
})
