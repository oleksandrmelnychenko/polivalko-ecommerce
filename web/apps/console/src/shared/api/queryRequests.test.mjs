import assert from 'node:assert/strict'
import test from 'node:test'
import { acquireQuery, cancelQueryRequests } from './queryRequests.ts'

test('shared request survives until the last consumer leaves', async () => {
  const { promise, resolve } = Promise.withResolvers()
  const first = acquireQuery('orders', () => promise, false)
  const second = acquireQuery('orders', () => assert.fail('duplicate request'), false)
  first.release()
  assert.equal(second.signal.aborted, false)
  resolve(42)
  assert.equal(await second.promise, 42)
  second.release()
  assert.equal(second.signal.aborted, true)
})

test('failed loads release their key without an unhandled rejection', async () => {
  const failed = acquireQuery('orders', async () => { throw new Error('offline') }, false)
  await assert.rejects(failed.promise, /offline/)
  const retry = acquireQuery('orders', async () => 2, false)
  assert.equal(await retry.promise, 2)
  failed.release()
  retry.release()
})

test('session reset aborts manual reloads too and late cleanup leaves a new session intact', async () => {
  const { promise, resolve } = Promise.withResolvers()
  const first = acquireQuery('orders', () => promise, false)
  const reload = acquireQuery('orders', () => promise, true)
  assert.notEqual(first.signal, reload.signal)
  cancelQueryRequests()
  assert.ok(first.signal.aborted && reload.signal.aborted)
  const next = Promise.withResolvers()
  const active = acquireQuery('orders', () => next.promise, false)
  resolve(1)
  await promise
  first.release()
  reload.release()
  const shared = acquireQuery('orders', () => assert.fail('lost new session'), false)
  assert.equal(shared.signal, active.signal)
  next.resolve(2)
  assert.equal(await shared.promise, 2)
  active.release()
  shared.release()
})
