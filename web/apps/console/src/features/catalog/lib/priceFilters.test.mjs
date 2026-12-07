import test from 'node:test'
import assert from 'node:assert/strict'
import {
  countActivePriceFilters,
  hasActivePriceFilters,
  patchPricesSearchParams,
  readPricesFilterState,
  resetPricesFilterParams,
  withCurrentOption,
} from './priceFilters.ts'

test('readPricesFilterState sanitizes invalid URL params and preserves valid filters', () => {
  const validCategory = '11111111-2222-3333-4444-555555555555'
  const valid = readPricesFilterState(
    new URLSearchParams(`q=%20Алеана%20&categoryId=${validCategory}&brand=Алеана&stock=low&price=below_cost&sort=price_desc&page=3&pageSize=100`),
  )
  assert.deepEqual(valid, {
    q: 'Алеана',
    categoryId: validCategory,
    brand: 'Алеана',
    stock: 'low',
    price: 'below_cost',
    sort: 'price_desc',
    page: 3,
    pageSize: 100,
  })
  assert.equal(countActivePriceFilters(valid), 4)
  assert.equal(hasActivePriceFilters(valid), true)

  const invalid = readPricesFilterState(
    new URLSearchParams('categoryId=not-a-guid&stock=bogus&price=bogus&sort=bogus&page=-2'),
  )
  assert.equal(invalid.categoryId, '')
  assert.equal(invalid.stock, 'all')
  assert.equal(invalid.price, 'all')
  assert.equal(invalid.sort, '')
  assert.equal(invalid.page, 1)
  assert.equal(countActivePriceFilters(invalid), 0)
  assert.equal(hasActivePriceFilters(invalid), false)
})

test('resetPricesFilterParams clears all filters, sort and page while keeping pageSize', () => {
  const params = new URLSearchParams('q=вазон&brand=Алеана&stock=in&price=sale&sort=price_asc&page=4&pageSize=100')
  const reset = resetPricesFilterParams(params)
  assert.equal(reset.toString(), 'pageSize=100')

  const defaultReset = resetPricesFilterParams(new URLSearchParams('brand=Алеана&stock=in&sort=name_desc'))
  assert.equal(defaultReset.toString(), '')
})

test('patchPricesSearchParams removes default/empty values and withCurrentOption keeps loading selection', () => {
  const patched = patchPricesSearchParams(new URLSearchParams('brand=Алеана&stock=in&page=2'), {
    stock: 'all',
    price: 'below_cost',
    page: 1,
  })
  assert.equal(patched.get('brand'), 'Алеана')
  assert.equal(patched.get('stock'), null)
  assert.equal(patched.get('price'), 'below_cost')
  assert.equal(patched.get('page'), null)

  const opts = withCurrentOption([{ value: 'B', label: 'B' }], 'Алеана', 'Алеана')
  assert.deepEqual(opts, [
    { value: 'B', label: 'B' },
    { value: 'Алеана', label: 'Алеана' },
  ])
})
