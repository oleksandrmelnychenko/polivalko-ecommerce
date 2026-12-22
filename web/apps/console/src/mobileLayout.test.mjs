import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import test from 'node:test'

const source = path => readFileSync(new URL(path, import.meta.url), 'utf8')
const pos = source('./features/pos/PosPage.tsx')
const css = source('./features/pos/pos.css')

test('mobile checkout keeps all stages mounted but separates the catalog, cart and payment', () => {
  assert.match(pos, /data-panel=\{mobilePanel\}/)
  assert.match(pos, /aria-pressed=\{mobilePanel === panel\}/)
  const panels = css.slice(css.lastIndexOf('@media (max-width: 820px)'))
  for (const selector of [
    ':not([data-panel=products]) :is(.pos-center-col, .pos-cat-sidebar)',
    '[data-panel=products] .pos-right-col',
    '[data-panel=cart] .pos-payment-card',
    '[data-panel=payment] .pos-cart-card',
  ]) assert.ok(panels.includes(selector), selector)
  assert.match(panels, /pos-payment-card,[\s\S]*pos-cart-card\s*\{\s*display: none/)
  assert.match(pos, /setCart\(baseItems\)\s*setMobilePanel\('cart'\)/)
  assert.match(pos, /setCart\(\[\]\)\s*setMobilePanel\('products'\)/)
})

test('mobile F9 shows the payment panel before the checkout handler can run', () => {
  const shortcut = pos.slice(pos.indexOf("if (event.key === 'F9')"), pos.indexOf('void handleCheckout()', pos.indexOf("if (event.key === 'F9')")))
  assert.match(shortcut, /mobileNav.current\?\.offsetHeight && mobilePanel !== 'payment'[\s\S]*setMobilePanel\('payment'\)\s*return/)
})

test('price cards preserve every numeric column in the desktop order, including both inputs', () => {
  const prices = source('./features/catalog/pages/PricesPage.tsx')
  const labels = [...prices.matchAll(/<td className="num" data-label="([^"]+)">/g)].map(match => match[1])
  assert.deepEqual(labels, ['Залишок', 'Закупівля', 'Націнка', 'Маржа', 'Поточна ціна', 'Нова ціна, грн', 'Стара, грн', 'Зміна'])
  assert.equal(labels.length, (prices.match(/<th className="num"/g) ?? []).length)
  const styles = source('./features/catalog/pages/prices-page.css')
  assert.match(styles, /\.prices-table tbody tr\s*\{\s*display: grid/)
  assert.match(styles, /content: attr\(data-label\)/)
  assert.match(styles, /\.prices-register \.prices-table-wrap\s*\{ flex: none; overflow: visible/)
})

test('short screens can scroll filters and narrow screens fit search next to the filter toggle', () => {
  const filters = source('./features/catalog/components/catalog.css')
  assert.match(filters, /\.products-filters-popover\s*\{[^}]*max-height: calc\(100dvh[^}]*overflow-y: auto/)
  const narrow = source('./shared/ui/filter-bar.css').split('@media (max-width: 48em)')[1]
  assert.match(narrow, /\.app-filter-fields\s*\{\s*flex: 1 1 100%/)
  assert.match(narrow, /\.app-filter-fields > \.app-filter-wide\s*\{\s*flex: 1 1 160px;\s*min-width: 0;/)
  assert.match(narrow, /\.app-filter-fields > \.app-filter-toggle\s*\{[^}]*flex: 0 0 auto;/)
  assert.match(narrow, /\.app-filter-bar:not\(\[data-expanded\]\) \.app-filter-more\s*\{\s*display: none;/)
  assert.match(source('./features/accounting/registers.css'), /\.ledger-form-block\.draft-details\s*\{ grid-template-columns: minmax\(0, 1fr\)/)
})

test('mobile header reserves space for switches and order actions, including the shell offset', () => {
  const layout = source('./app/layout/layout.css')
  const row = layout.match(/\.mantine-AppShell-root:has\([^{}]+orders-invoice-filter[^{}]+\{([^}]+)\}/)?.[1]
  assert.ok(row)
  const height = row.match(/--app-shell-header-height: (\d+)px/)?.[1]
  assert.ok(Number(height) > 60)
  assert.ok(row.includes('--app-shell-header-offset: ' + height + 'px'))
  assert.match(source('./features/orders/pages/OrdersPage.tsx'), /className="orders-invoice-filter"/)
  assert.match(source('./features/dashboard/pages/dashboard.css'), /\.dash-mobile-period\.mantine-SegmentedControl-root\s*\{[^}]+repeat\(3,/)
  const analytics = source('./features/product-analytics/pages/product-analytics.css')
  assert.match(analytics, /@media \(max-width: 600px\)[\s\S]*\.pa-product-workspace \.pa-filters \{ display: grid/)
  assert.match(analytics, /\.pa-period-options \.mantine-SegmentedControl-label\s*\{\s*padding-inline: 3px/)
})

test('mobile register actions keep the shift background and label together, including during a tap', () => {
  assert.match(css, /\.pos-toolbar-pill\.is-shift-open\s*\{[^}]*background: var\(--brand-graphite\);[^}]*color: white;/)
  const actions = [...css.matchAll(/\.pos-sheet-body \.pos-toolbar-pill(?::active)?\s*\{([^}]*)\}/g)]
  assert.ok(actions.some(([, rule]) => rule.includes('min-height: 48px')))
  for (const [, rule] of actions) assert.doesNotMatch(rule, /(?:^|;)\s*(?:background(?:-color)?|color):/)
})

test('mobile price search can occupy its own row without clipping the filter and formula actions', () => {
  const prices = source('./features/catalog/pages/prices-page.css')
  const narrow = prices.slice(prices.indexOf('@media (max-width: 30em)'), prices.indexOf('@media (max-width: 48em)'))
  assert.match(narrow, /\.prices-toolbar-fields\s*\{[^}]*flex-wrap: wrap/)
  assert.match(narrow, /\.prices-toolbar-search\s*\{[^}]*100%[^}]*max-width: none/)
})
