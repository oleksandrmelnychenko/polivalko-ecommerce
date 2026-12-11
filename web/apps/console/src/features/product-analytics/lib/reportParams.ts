const YEARLY = ['invoices', 'markets']

export const FORECAST_SORTS = new Set([
  'order_desc',
  'name_asc',
  'name_desc',
  'sku_asc',
  'sku_desc',
  'forecast_desc',
  'relevance',
])

// The address of the business analytics page after a change of section or filter.
export function nextReportParams(current: URLSearchParams, tab: string, changes: Record<string, string>): URLSearchParams {
  const p = new URLSearchParams(current)
  if (!('page' in changes)) p.delete('page')
  if (changes.tab && changes.tab !== tab) {
    for (const key of ['season', 'week', 'partner', 'kind', 'sort', 'horizon']) p.delete(key)
    if (tab === 'markets') for (const name of ['region', 'source', 'metric', 'carrier', 'partnerSearch', 'partnerPage', 'partnerSort']) p.delete(name)
    if (tab === 'yoy') {
      for (const name of ['window', 'quarter', 'fromMonth', 'toMonth', 'baseYear', 'compareYear', 'metric', 'trend', 'brand', 'origin', 'stockout', 'priceUpQtyDown', 'groupBy', 'mix']) {
        p.delete(name)
      }
    }
    if (changes.tab === 'yoy') {
      for (const name of ['from', 'to', 'category', 'categoryId', 'product', 'pageSize', 'limit', 'refresh']) {
        p.delete(name)
      }
    }
    // The year passes only between the two yearly reports. Kept through another section, it would
    // come back later and open a report on an old year instead of the newest one.
    if (!YEARLY.includes(tab) || !YEARLY.includes(changes.tab)) p.delete('year')
    // Offers API rejects ranges longer than 366 days; reset multi-year spans (e.g. "all history") on entry.
    if (changes.tab === 'offers') {
      p.delete('from')
      p.delete('to')
    }
    // Overview has no search input; carrying search from assortment/demand/yoy silently filters the documents table.
    if (changes.tab === 'overview') {
      p.delete('search')
    }
  }
  for (const [key, value] of Object.entries(changes)) {
    if (value) p.set(key, value)
    else p.delete(key)
  }
  return p
}
