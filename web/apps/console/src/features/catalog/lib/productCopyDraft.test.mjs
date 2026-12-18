import assert from 'node:assert/strict'
import test from 'node:test'
import { productCopyDraft } from './productCopyDraft.ts'

test('copy descriptive fields without accounting identifiers, pricing or publication', () => {
  const product = {
    id: 'old', categoryId: 'grass', brand: 'A', labelIds: ['green'], isVisible: true,
    navkolo: { name: '/ Насіння', stock: 12, sku: 'ABC-123', price: { value: 15 } },
    slug: 'old', images: [{ id: 'old' }], descriptionHtml: '<p>Газон</p>', deliveryRestriction: 'pickup_only',
    attributes: ['Колір', 'Одиниця виміру', 'Артикул DNTrade', 'Код товару', 'Штрих-код', 'EAN 13', 'barcode', 'GTIN-14']
      .map((name) => ({ name, value: '1' })),
  }
  const draft = productCopyDraft(product)
  assert.deepEqual(draft, {
    name: 'Насіння', displayName: '', categoryId: 'grass', brand: 'A', labelIds: ['green'],
    descriptionHtml: '<p>Газон</p>', deliveryRestriction: 'pickup_only', attributes: product.attributes.slice(0, 2),
  })
  draft.attributes[0].value = 'червоний'
  draft.labelIds.pop()
  assert.equal(product.attributes[0].value, '1')
  assert.equal(product.labelIds.length, 1)
})
