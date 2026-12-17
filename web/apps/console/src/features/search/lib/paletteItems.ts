import { IconCategory, IconFileInvoice, IconPackage, IconShoppingBag, IconUser, IconUsers, type Icon } from '@tabler/icons-react'
import type { components } from '@polivalko/shared/api/schema'
import { formatDateTime, formatMoney, formatPrice } from '@polivalko/shared/lib/format'
import { orderStatusLabel } from '@polivalko/shared/lib/labels'
import { searchRecords } from '@polivalko/shared/lib/searchEngine'
import type { NavSection } from '@/features/navigation'

export type SearchCategoryHit = components['schemas']['SearchCategoryHitDto']
export type SearchPartnerHit = components['schemas']['SearchPartnerHitDto']
export type SearchDocumentHit = components['schemas']['SearchDocumentHitDto']
export type SearchResult = components['schemas']['ConsoleSearchDto']

export type PaletteItem = {
  productId?: string
  key: string
  href: string
  icon: Icon
  image?: string | null
  title: string
  sub: string
  sideIsMoney?: boolean
  side?: string
  current?: boolean
}

export type PaletteGroup = { title: string; items: PaletteItem[] }

export type PaletteOptions = {
  canViewCustomers?: boolean
  canViewOrders?: boolean
  activeNavId?: string | null
  currentPathname?: string | null
}

export const MIN_TERM_LENGTH = 2

export function formatDocumentTotal(total: string | number | null | undefined): string | undefined {
  if (total === null || total === undefined) return undefined
  const raw = String(total).trim()
  if (!raw) return undefined
  const normalized = raw.replace(/\s+/g, '').replace(',', '.')
  const num = Number(normalized)
  if (!Number.isFinite(num)) return `${raw} ₴`
  return formatPrice(num)
}

function isCurrentNavItem(itemId: string, itemPath: string, options: PaletteOptions): boolean {
  if (!options.activeNavId || itemId !== options.activeNavId) return false
  if (!options.currentPathname) return true
  const [targetPath] = itemPath.split('?')
  return targetPath === options.currentPathname
}

export function paletteGroups(
  term: string,
  sections: NavSection[],
  result: SearchResult | null,
  options: PaletteOptions = {},
): PaletteGroup[] {
  const trimmed = term.trim()
  if (!trimmed) {
    return sections.map((section) => ({
      title: section.label,
      items: section.items.map((item) => ({
        key: `nav-${item.id}`,
        href: item.path,
        icon: item.icon,
        title: item.label,
        sub: section.label,
        current: isCurrentNavItem(item.id, item.path, options),
      })),
    }))
  }

  const navEntries = sections.flatMap((section) =>
    section.items.map((item) => ({
      sectionLabel: section.label,
      item,
    })),
  )
  const navHits = searchRecords(navEntries, trimmed, {
    fields: [
      { name: 'label', weight: 9, value: (entry) => entry.item.label },
      { name: 'section', weight: 5, value: (entry) => entry.sectionLabel },
      { name: 'path', weight: 4, value: (entry) => entry.item.path },
    ],
    limit: trimmed.length < MIN_TERM_LENGTH ? 20 : 6,
  })

  const navGroup: PaletteGroup | null = navHits.length
    ? {
        title: 'Розділи консолі',
        items: navHits.map(({ item: entry }) => ({
          key: `nav-${entry.item.id}`,
          href: entry.item.path,
          icon: entry.item.icon,
          title: entry.item.label,
          sub: entry.sectionLabel,
          current: isCurrentNavItem(entry.item.id, entry.item.path, options),
        })),
      }
    : null

  if (trimmed.length < MIN_TERM_LENGTH) {
    return navGroup ? [navGroup] : []
  }

  const hasCustomersNav = sections.some((section) => section.items.some((item) => item.path === '/sales/customers'))
  const hasOrdersNav = sections.some((section) => section.items.some((item) => item.path === '/sales/orders'))
  const canViewCustomers = options.canViewCustomers ?? (hasCustomersNav || !hasOrdersNav)
  const canViewOrders = options.canViewOrders ?? (hasOrdersNav || !hasCustomersNav)

  const groups: PaletteGroup[] = []
  if (result) {
    if (result.orders.length) {
      groups.push({
        title: 'Замовлення',
        items: result.orders.map((order) => ({
          key: `o-${order.number}`,
          href: `/sales/orders/${encodeURIComponent(order.number)}`,
          icon: IconShoppingBag,
          title: `${order.number} · ${order.customerName}`,
          sub: `${orderStatusLabel[order.status]} · ${formatDateTime(order.createdAt)} · ${order.phone}`,
          sideIsMoney: true,
          side: formatMoney(order.total),
        })),
      })
    }
    if (result.products.length) {
      groups.push({
        title: 'Товари',
        items: result.products.map((product) => ({
          key: `p-${product.id}`,
          productId: product.id,
          href: `/catalog/products/${product.id}`,
          icon: IconPackage,
          image: product.imageUrl,
          title: product.name,
          sub: `${product.sku}${product.isVisible ? '' : ' · прихований'}`,
          sideIsMoney: true,
          side: formatMoney(product.price),
        })),
      })
    }
    if (result.categories?.length) {
      groups.push({
        title: 'Категорії',
        items: result.categories.map((cat) => ({
          key: `cat-${cat.id}`,
          href: `/catalog/categories?id=${encodeURIComponent(cat.id)}`,
          icon: IconCategory,
          title: cat.name,
          sub: [cat.path || cat.parentName, cat.slug ? `/${cat.slug}` : null, cat.isVisible === false ? 'прихована' : null]
            .filter(Boolean)
            .join(' · ') || 'Категорія каталогу',
          side: typeof cat.productCount === 'number' ? `${cat.productCount} тов.` : undefined,
        })),
      })
    }
    if (result.customers.length && (canViewCustomers || canViewOrders)) {
      const customerBase = canViewCustomers ? '/sales/customers' : '/sales/orders'
      groups.push({
        title: 'Покупці',
        items: result.customers.map((customer) => ({
          key: `c-${customer.phone}`,
          href: `${customerBase}?q=${encodeURIComponent(customer.phone)}`,
          icon: IconUser,
          title: customer.name,
          sub: customer.phone,
          side: customer.orders == null ? undefined : `${customer.orders} замовл.`,
        })),
      })
    }
    if (result.partners?.length) {
      groups.push({
        title: 'Контрагенти',
        items: result.partners.map((partner) => ({
          key: `pt-${partner.id}`,
          href: `/finance/partners/${encodeURIComponent(partner.id)}`,
          icon: IconUsers,
          title: partner.title,
          sub: [partner.category, partner.note, partner.sourceId].filter(Boolean).join(' · ') || 'Контрагент',
        })),
      })
    }
    if (result.documents?.length) {
      groups.push({
        title: 'Документи обліку',
        items: result.documents.map((doc) => {
          const formattedTotal = formatDocumentTotal(doc.total)
          return {
            key: `doc-${doc.id}`,
            href: `/finance/documents/${encodeURIComponent(doc.id)}`,
            icon: IconFileInvoice,
            title: doc.number ? `Документ ${doc.number}` : `Документ ${doc.id.slice(0, 8)}`,
            sub: [doc.partnerTitle, doc.day, doc.kind].filter(Boolean).join(' · '),
            sideIsMoney: Boolean(formattedTotal),
            side: formattedTotal,
          }
        }),
      })
    }
  }
  if (navGroup) {
    groups.push(navGroup)
  }
  return groups
}
