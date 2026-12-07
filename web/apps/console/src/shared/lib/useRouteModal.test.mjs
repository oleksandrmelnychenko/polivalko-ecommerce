import assert from 'node:assert/strict'
import test from 'node:test'
import { isRouteModalOpen, ROUTE_MODAL_EXIT_FALLBACK_MS } from './useRouteModal.ts'

test('route modal starts open for any location key and closes only for that exact key', () => {
  assert.equal(isRouteModalOpen(null, 'loc-1'), true)
  assert.equal(isRouteModalOpen('loc-1', 'loc-1'), false)
})

test('route modal automatically reopens when navigating to a new location key (same or different product)', () => {
  assert.equal(isRouteModalOpen('loc-1', 'loc-2'), true)
  assert.equal(isRouteModalOpen('loc-2', 'loc-2'), false)
  assert.equal(isRouteModalOpen('loc-2', 'loc-3'), true)
})

test('exit fallback timeout exceeds modal exit transition duration', () => {
  assert.ok(ROUTE_MODAL_EXIT_FALLBACK_MS >= 200)
})
