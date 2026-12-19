import type { components } from '@polivalko/shared/api/schema'
import type { ProductRow } from '../api/catalogApi'

export type LinkKind = 'complements' | 'alternatives'
export type LinkMode = 'add' | 'replace' | 'remove' | 'clear'
export type LinkSelection = components['schemas']['ProductLinkSelection']
export type LinkItem = Pick<components['schemas']['ProductComplementDto'], 'id' | 'name' | 'sku' | 'internalCode' | 'isArchived'>
  & Partial<Pick<ProductRow, 'imageUrl' | 'availableQuantity' | 'price' | 'isVisible'>>

export const maxSources = 200
export const maxLinks = 10

export function initialSources(ids: string[] = []): LinkItem[] {
  return [...new Set(ids)].map(id => ({ id, name: 'Вибраний товар', sku: id, internalCode: null, isArchived: false }))
}

export function linkItem(row: ProductRow): LinkItem {
  return {
    id: row.id, name: row.displayName || row.name, sku: row.sku, internalCode: row.internalCode ?? null,
    imageUrl: row.imageUrl, availableQuantity: row.availableQuantity, price: row.price,
    isVisible: row.isVisible, isArchived: false,
  }
}

export function planChanges(rows: LinkSelection['rows'], kind: LinkKind, mode: LinkMode, picks: LinkItem[]) {
  const ids = picks.map(item => item.id)
  const other = kind === 'complements' ? 'alternatives' : 'complements'
  return rows.map(row => {
    const before = row[kind]
    const after = mode === 'clear' ? []
      : mode === 'replace' ? ids
      : mode === 'remove' ? before.filter(id => !ids.includes(id))
      : [...new Set([...before, ...ids])]
    const overlap = picks.find(item => after.includes(item.id) && row[other].includes(item.id))
    const issue = after.length > maxLinks ? `Буде ${after.length} з ${maxLinks} дозволених`
      : after.includes(row.productId) ? 'Товар не може посилатися на себе'
      : overlap ? `«${overlap.name}» уже є у списку «${kind === 'complements' ? 'Аналоги' : 'Супутні товари'}»`
      : picks.some(item => item.isArchived && after.includes(item.id) && !before.includes(item.id)) ? 'Один із товарів в архіві'
      : null
    return { productId: row.productId, before, after, issue, changed: before.join() !== after.join() }
  })
}

export type LinkPlan = ReturnType<typeof planChanges>
