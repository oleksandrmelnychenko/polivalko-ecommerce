import test from 'node:test'
import assert from 'node:assert/strict'
import { initialSources, planChanges } from './productLinks.ts'

test('the register selection includes earlier pages, keeping order and all 200 products', () => {
  const pages = Array.from({ length: 200 }, (_, i) => String(i))
  const selection = initialSources([...pages, pages[0]])
  assert.deepEqual(selection.map(item => item.id), pages)
  assert.deepEqual(initialSources(), [])
})

const source = { productId: 'hose', complements: ['a', 'b'], alternatives: ['c'] }
const second = { productId: 'other', complements: ['b'], alternatives: [] }
const plan = (mode, ids, kind = 'complements') =>
  planChanges([source, second], kind, mode, ids.map(id => ({ id })))

test('append preserves order and skips repeats independently on every card', () => {
  assert.deepEqual(plan('add', ['b', 'a', 'd']).map(r => r.after), [['a', 'b', 'd'], ['b', 'a', 'd']])
  assert.equal(plan('add', ['b']).some(r => r.changed), false)
})

test('replacing, removing and clearing give precise ordered previews without mutating the source', () => {
  assert.deepEqual(plan('replace', ['b', 'a'])[0].after, ['b', 'a'])
  assert.equal(plan('replace', ['b', 'a'])[0].changed, true)
  assert.deepEqual(plan('remove', ['a']).map(r => r.changed), [true, false])
  assert.deepEqual(plan('clear', [], 'alternatives').map(r => r.after), [[], []])
  assert.deepEqual(source.complements, ['a', 'b'])
  assert.deepEqual(source.alternatives, ['c'])
})

test('prevent invalid combinations and limits before the write', () => {
  assert.ok(plan('add', ['hose'])[0].issue)
  assert.ok(plan('add', ['a'], 'alternatives')[0].issue)
  assert.ok(plan('replace', ['c'])[0].issue)
  assert.ok(plan('add', Array.from({length: 9}, (_, i) => String(i)))[0].issue)
  assert.equal(plan('add', Array.from({length: 8}, (_, i) => String(i)))[0].issue, null)
})
