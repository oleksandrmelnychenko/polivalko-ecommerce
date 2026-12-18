import type { Product } from '../api/catalogApi'

// Older imports can also store codes in the list of characteristics.
function identifier(name: string) {
  const key = name.toLowerCase().replace(/[\s._:/–—-]+/gu, '')
  return /^(?:(?:штрихкод|barcode|баркод|ean|gtin|upc|isbn)\d*|sku|артикул|арт|код|кодтовару|кодтовара|productcode|кодноменклатури|navkoloid)(?:dntrade|навколо)?$/u.test(key)
}

export function productCopyDraft(product: Product) {
  return {
    name: product.navkolo.name.trim().replace(/^[\s/]+/, ''),
    displayName: product.displayName ?? '',
    categoryId: product.categoryId,
    brand: product.brand,
    descriptionHtml: product.descriptionHtml ?? '',
    attributes: product.attributes.filter(({ name }) => !identifier(name)).map(({ name, value }) => ({ name, value })),
    labelIds: [...product.labelIds],
    deliveryRestriction: product.deliveryRestriction ?? 'standard',
  }
}

export type ProductCopyDraft = ReturnType<typeof productCopyDraft>
