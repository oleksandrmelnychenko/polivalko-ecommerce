import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import { createRequire } from 'node:module'
import test from 'node:test'
import { runInThisContext } from 'node:vm'
import { createElement } from 'react'
import { renderToStaticMarkup } from 'react-dom/server'
import ts from 'typescript'

const source = readFileSync(new URL('./ProductCode.tsx', import.meta.url), 'utf8')
const { outputText } = ts.transpileModule(source, {
  compilerOptions: { module: ts.ModuleKind.CommonJS, jsx: ts.JsxEmit.ReactJSX, target: ts.ScriptTarget.ES2022 },
})
const components = {}
const require = createRequire(import.meta.url)
runInThisContext(`(exports, require) => { ${outputText}\n }`)(components, key => key === '@/shared/api/client' ? {} : require(key))
const render = props => renderToStaticMarkup(createElement(components.ProductMeta, props))

test('preserve zeroes, label the article separately and suppress duplicate numbers', () => {
  const html = render({ code: '001234567890123', sku: 'T-02227834' })
  assert.match(html, /Код 001234567890123/)
  assert.match(html, /Арт. T-02227834/)
  assert.doesNotMatch(render({ code: '004411', sku: '004411' }), /Арт\./)
})

test('do not present an unresolved catalog UUID as a code', () => {
  const html = render({ code: '109acffd-7aaa-4678-bee9-ead832404010', sku: 'Н6293' })
  assert.doesNotMatch(html, /Код|109acffd/)
  assert.match(html, /Арт. Н6293/)
})

test('a separate code column preserves leading zeroes without repeating its heading', () => {
  const cell = props => renderToStaticMarkup(createElement(components.ProductCodeValue, props))
  assert.equal(cell({ code: '001234' }), '<span translate="no">001234</span>')
  assert.equal(cell({ id: '109acffd-7aaa-4678-bee9-ead832404010' }), '<span translate="no">—</span>')
})
