import {
  IconActivity,
  IconAdjustmentsHorizontal,
  IconArrowsDiff,
  IconArrowsExchange,
  IconBell,
  IconBriefcase,
  IconBuilding,
  IconBuildingBank,
  IconBuildingCommunity,
  IconBuildingStore,
  IconBuildingWarehouse,
  IconCash,
  IconCashRegister,
  IconCategory,
  IconCertificate,
  IconChartHistogram,
  IconChartLine,
  IconZoomQuestion,
  IconClipboardList,
  IconCloudDownload,
  IconCreditCard,
  IconCreditCardRefund,
  IconFileImport,
  IconFileInvoice,
  IconFileText,
  IconFiles,
  IconHistory,
  IconHome,
  IconLayoutDashboard,
  IconLayoutGrid,
  IconListCheck,
  IconPackageExport,
  IconPackageImport,
  IconPercentage,
  IconPhoto,
  IconPlugConnected,
  IconReceipt,
  IconReceiptRefund,
  IconReportMoney,
  IconReportAnalytics,
  IconScale,
  IconSeo,
  IconShieldLock,
  IconShoppingBag,
  IconShoppingCart,
  IconTag,
  IconTags,
  IconLink,
  IconTool,
  IconTransferIn,
  IconTrashX,
  IconTruckDelivery,
  IconTruckReturn,
  IconUser,
  IconUserCog,
  IconUsers,
  IconWallet,
  type Icon,
} from '@tabler/icons-react'
import type { components } from '@polivalko/shared/api/schema'
import { PermissionKeys, type PermissionKey } from '@/shared/auth/permissionKeys'

export type ConsoleSummary = components['schemas']['ConsoleSummaryDto']

export type NavBadgeTone = 'hot' | 'bad'

export type NavItem = {
  id: string
  label: string
  path: string
  matchPaths?: readonly string[]
  permissionKey: PermissionKey
  alsoAllowedBy?: readonly PermissionKey[]
  requiredPermissions?: readonly PermissionKey[]
  icon: Icon
  badge?: (summary: ConsoleSummary) => number
  badgeTone?: NavBadgeTone
}

export type NavSection = {
  id: string
  label: string
  prefix?: string
  items: NavItem[]
}

export const NAV_SECTIONS: readonly NavSection[] = [
  {
    id: 'dashboard',
    label: 'Дашборд',
    items: [{ id: 'dashboard', label: 'Дашборд', path: '/', permissionKey: PermissionKeys.Dashboard.View, icon: IconLayoutDashboard }],
  },
  {
    id: 'sales',
    label: 'Продажі',
    prefix: '/sales',
    items: [
      {
        id: 'pos',
        label: 'Каса',
        path: '/sales/pos',
        permissionKey: PermissionKeys.Accounting.View,
        icon: IconCashRegister,
      },
      {
        id: 'orders',
        label: 'Замовлення',
        path: '/sales/orders',
        permissionKey: PermissionKeys.Orders.View,
        icon: IconShoppingBag,
        badge: (summary) => summary.newOrders + summary.awaitingConfirmation,
        badgeTone: 'hot',
      },
      {
        id: 'activity',
        label: 'На сайті',
        path: '/sales/activity',
        permissionKey: PermissionKeys.Dashboard.View,
        icon: IconActivity,
      },
      {
        id: 'requests',
        label: 'Заявки на послуги',
        path: '/sales/requests',
        permissionKey: PermissionKeys.Requests.View,
        icon: IconClipboardList,
        badge: (summary) => summary.newServiceRequests,
        badgeTone: 'hot',
      },
      { id: 'returns', label: 'Повернення покупців', path: '/sales/returns', permissionKey: PermissionKeys.Accounting.Trade, requiredPermissions: [PermissionKeys.Accounting.View], icon: IconReceiptRefund },
      { id: 'web-returns', label: 'Повернення сайту', path: '/sales/web-returns', permissionKey: PermissionKeys.Orders.View, icon: IconCreditCardRefund },
      { id: 'customers', label: 'Покупці сайту', path: '/sales/customers', permissionKey: PermissionKeys.Customers.View, icon: IconUsers },
      { id: 'invoices', label: 'Рахунки на оплату', path: '/sales/invoices', permissionKey: PermissionKeys.Accounting.Trade, requiredPermissions: [PermissionKeys.Accounting.View], icon: IconFileInvoice },
      { id: 'outgoing', label: 'Видаткові накладні', path: '/sales/outgoing', permissionKey: PermissionKeys.Accounting.Trade, requiredPermissions: [PermissionKeys.Accounting.View], icon: IconPackageExport },
    ],
  },
  {
    id: 'analytics',
    label: 'Аналітика',
    prefix: '/analytics',
    items: [
      { id: 'reports', label: 'Звіти', path: '/analytics/reports', permissionKey: PermissionKeys.Dashboard.View, icon: IconReportAnalytics },
      { id: 'organic', label: 'SEO', path: '/analytics/organic', permissionKey: PermissionKeys.Analytics.ViewProducts, requiredPermissions: [PermissionKeys.Catalog.ViewProducts], icon: IconZoomQuestion },
      { id: 'business-analytics', label: 'Бізнес-аналітика', path: '/analytics/business', permissionKey: PermissionKeys.Analytics.ViewProducts, icon: IconChartLine },
      { id: 'product-analytics', label: 'Аналітика товарів', path: '/analytics/products', permissionKey: PermissionKeys.Analytics.ViewProducts, icon: IconChartHistogram },
    ],
  },
  {
    id: 'catalog',
    label: 'Каталог',
    prefix: '/catalog',
    items: [
      { id: 'products', label: 'Товари', path: '/catalog/products', permissionKey: PermissionKeys.Catalog.ViewProducts, icon: IconTag },
      { id: 'product-links', label: 'Конструктор зв’язків', path: '/catalog/product-links', permissionKey: PermissionKeys.Catalog.EditProducts, icon: IconLink },
      { id: 'prices', label: 'Ціни', path: '/catalog/prices', permissionKey: PermissionKeys.Catalog.AdjustPrices, requiredPermissions: [PermissionKeys.Catalog.ViewProducts], icon: IconCash },
      { id: 'promotions', label: 'Акції', path: '/catalog/promotions', permissionKey: PermissionKeys.Catalog.ViewProducts, icon: IconPercentage },
      {
        id: 'price-benchmarks',
        label: 'Звірка цін',
        path: '/catalog/price-benchmarks',
        permissionKey: PermissionKeys.Analytics.ViewProducts,
        icon: IconArrowsDiff,
      },
      { id: 'categories', label: 'Категорії', path: '/catalog/categories', permissionKey: PermissionKeys.Catalog.ManageCategories, icon: IconCategory },
      { id: 'attributes', label: 'Характеристики', path: '/catalog/attributes', permissionKey: PermissionKeys.Catalog.ManageAttributes, icon: IconAdjustmentsHorizontal },
      { id: 'brands', label: 'Бренди', path: '/catalog/brands', permissionKey: PermissionKeys.Catalog.ManageBrands, icon: IconCertificate },
      { id: 'labels', label: 'Мітки', path: '/catalog/labels', permissionKey: PermissionKeys.Catalog.ManageLabels, icon: IconTags },
      { id: 'collections', label: 'Добірки', path: '/catalog/collections', permissionKey: PermissionKeys.Catalog.ManageCollections, icon: IconLayoutGrid },
      { id: 'import', label: 'Імпорт', path: '/catalog/import', permissionKey: PermissionKeys.Catalog.RunImport, icon: IconFileImport },
    ],
  },
  {
    id: 'warehouse',
    label: 'Склад',
    prefix: '/warehouse',
    items: [
      { id: 'stock', label: 'Залишки', path: '/warehouse/stock', permissionKey: PermissionKeys.Accounting.Trade, requiredPermissions: [PermissionKeys.Accounting.View], icon: IconBuildingWarehouse },
      {
        id: 'suppliers',
        label: 'Закупівлі',
        path: '/warehouse/suppliers',
        permissionKey: PermissionKeys.Accounting.SupplierPurchasing,
        requiredPermissions: [PermissionKeys.Accounting.View, PermissionKeys.Catalog.ViewProducts],
        icon: IconShoppingCart,
      },
      {
        id: 'supplier-movement',
        label: 'Рух за постачальником',
        path: '/warehouse/supplier-movement',
        permissionKey: PermissionKeys.Accounting.SupplierMovement,
        requiredPermissions: [PermissionKeys.Accounting.View, PermissionKeys.Catalog.ViewProducts],
        icon: IconReportMoney,
      },
      {
        id: 'incoming',
        label: 'Надходження',
        path: '/warehouse/incoming',
        permissionKey: PermissionKeys.Accounting.Trade, requiredPermissions: [PermissionKeys.Accounting.View],
        icon: IconPackageImport,
      },
      {
        id: 'supplier-returns',
        label: 'Повернення постачальникам',
        path: '/warehouse/supplier-returns',
        permissionKey: PermissionKeys.Accounting.Trade,
        requiredPermissions: [PermissionKeys.Accounting.View],
        icon: IconTruckReturn,
      },
      {
        id: 'inventory',
        label: 'Інвентаризація',
        path: '/warehouse/inventory',
        permissionKey: PermissionKeys.Accounting.Trade, requiredPermissions: [PermissionKeys.Accounting.View],
        icon: IconListCheck,
      },
      {
        id: 'income',
        label: 'Оприбуткування',
        path: '/warehouse/income',
        permissionKey: PermissionKeys.Accounting.Trade, requiredPermissions: [PermissionKeys.Accounting.View],
        icon: IconTransferIn,
      },
      {
        id: 'write-offs',
        label: 'Списання',
        path: '/warehouse/write-offs',
        permissionKey: PermissionKeys.Accounting.Trade, requiredPermissions: [PermissionKeys.Accounting.View],
        icon: IconTrashX,
      },
      {
        id: 'transfers',
        label: 'Переміщення',
        path: '/warehouse/transfers',
        permissionKey: PermissionKeys.Accounting.Trade, requiredPermissions: [PermissionKeys.Accounting.View],
        icon: IconArrowsExchange,
      },
    ],
  },
  {
    id: 'partners',
    label: 'Контрагенти',
    items: [
      { id: 'partners-suppliers', label: 'Постачальники', path: '/finance/partners?role=supplier', permissionKey: PermissionKeys.Finance.ViewAccounts, icon: IconBriefcase },
      { id: 'partners-clients', label: 'Клієнти', path: '/finance/partners?role=client', permissionKey: PermissionKeys.Finance.ViewAccounts, icon: IconUser },
      { id: 'partners-all', label: 'Усі контрагенти', path: '/finance/partners', permissionKey: PermissionKeys.Finance.ViewAccounts, icon: IconBuilding },
    ],
  },
  {
    id: 'finance',
    label: 'Розрахунки',
    prefix: '/finance',
    items: [
      {
        id: 'accounts',
        label: 'Каси й рахунки',
        path: '/finance/accounts',
        permissionKey: PermissionKeys.Finance.ViewAccounts,
        requiredPermissions: [PermissionKeys.Accounting.View],
        icon: IconBuildingBank,
      },
      {
        id: 'expenses',
        label: 'Витрати',
        path: '/finance/expenses',
        permissionKey: PermissionKeys.Finance.ViewExpenses,
        alsoAllowedBy: [PermissionKeys.Finance.CreateExpenses],
        requiredPermissions: [PermissionKeys.Accounting.View],
        icon: IconReceipt,
      },
      {
        id: 'payments',
        label: 'Черга оплат',
        path: '/finance/payments',
        permissionKey: PermissionKeys.Finance.ViewAccounts,
        icon: IconWallet,
      },
      {
        id: 'balances',
        label: 'Взаєморозрахунки',
        path: '/finance/balances',
        permissionKey: PermissionKeys.Finance.ViewAccounts,
        icon: IconScale,
      },
      {
        id: 'documents',
        label: 'Усі документи',
        path: '/finance/documents',
        permissionKey: PermissionKeys.Finance.ViewAccounts,
        icon: IconFiles,
      },
      {
        id: 'organizations',
        label: 'Організації (ФОП)',
        path: '/finance/organizations',
        permissionKey: PermissionKeys.Finance.ViewAccounts,
        icon: IconBuildingCommunity,
      },
    ],
  },
  {
    id: 'site',
    label: 'Сайт',
    prefix: '/site',
    items: [
      { id: 'home', label: 'Головна', path: '/site/home', permissionKey: PermissionKeys.Site.ManageHome, icon: IconHome },
      { id: 'banners', label: 'Банери', path: '/site/banners', permissionKey: PermissionKeys.Site.ManageHome, icon: IconPhoto },
      { id: 'pages', label: 'Сторінки', path: '/site/pages', permissionKey: PermissionKeys.Content.ManageSite, icon: IconFileText },
      { id: 'services', label: 'Послуги', path: '/site/services', permissionKey: PermissionKeys.Content.ManageSite, icon: IconTool },
      {
        id: 'seo',
        label: 'SEO',
        path: '/site/seo',
        permissionKey: PermissionKeys.Catalog.ManageRedirects,
        alsoAllowedBy: [PermissionKeys.Site.ManageSeo],
        icon: IconSeo,
      },
    ],
  },
  {
    id: 'settings',
    label: 'Налаштування',
    prefix: '/settings',
    items: [
      { id: 'shop', label: 'Магазин', path: '/settings/shop', permissionKey: PermissionKeys.Settings.ManageShop, icon: IconBuildingStore },
      { id: 'delivery', label: 'Доставка', path: '/settings/delivery', permissionKey: PermissionKeys.Content.ManagePickup, icon: IconTruckDelivery },
      {
        id: 'settings-payments',
        label: 'Оплата й чеки',
        path: '/settings/payments',
        permissionKey: PermissionKeys.Integration.ViewStatus,
        alsoAllowedBy: [PermissionKeys.Settings.ManagePayments],
        icon: IconCreditCard,
      },
      { id: 'notifications', label: 'Сповіщення', path: '/settings/notifications', permissionKey: PermissionKeys.Settings.ManageNotifications, icon: IconBell },
    ],
  },
  {
    id: 'system',
    label: 'Система',
    prefix: '/system',
    items: [
      {
        id: 'integrations',
        label: 'Інтеграції',
        path: '/system/integrations',
        permissionKey: PermissionKeys.Integration.ViewStatus,
        icon: IconPlugConnected,
        badge: (summary) => summary.failedOperations,
        badgeTone: 'bad',
      },
      { id: 'navkolo', label: 'Навколо', path: '/system/navkolo', permissionKey: PermissionKeys.Settings.ManageNavkolo, icon: IconCloudDownload },
      { id: 'staff', label: 'Працівники', path: '/system/staff', permissionKey: PermissionKeys.Staff.ManageUsers, icon: IconUserCog },
      { id: 'roles', label: 'Ролі та права', path: '/system/roles', permissionKey: PermissionKeys.Staff.ManageRoles, icon: IconShieldLock },
      { id: 'audit', label: 'Журнал', path: '/system/audit', permissionKey: PermissionKeys.Audit.View, icon: IconHistory },
    ],
  },
]

export function isNavItemAllowed(item: NavItem, has: (key: PermissionKey) => boolean): boolean {
  return (item.requiredPermissions?.every(has) ?? true) && (has(item.permissionKey) || (item.alsoAllowedBy?.some(has) ?? false))
}

function splitPath(itemPath: string): { basePath: string; params: URLSearchParams | null; queryCount: number } {
  const qIndex = itemPath.indexOf('?')
  if (qIndex === -1) return { basePath: itemPath, params: null, queryCount: 0 }
  const params = new URLSearchParams(itemPath.slice(qIndex + 1))
  return { basePath: itemPath.slice(0, qIndex), params, queryCount: [...params.keys()].length }
}

export function matchesPath(itemPath: string, pathname: string, search = ''): boolean {
  const { basePath, params } = splitPath(itemPath)
  const pathMatches = basePath === '/' ? pathname === '/' : pathname === basePath || pathname.startsWith(`${basePath}/`)
  if (!pathMatches) return false
  if (!params) return true
  const actual = new URLSearchParams(search)
  for (const [key, value] of params.entries()) {
    if (actual.get(key) !== value) return false
  }
  return true
}

export function findActive(
  sections: readonly NavSection[],
  pathname: string,
  search = '',
): { section: NavSection; item: NavItem | null } | null {
  let best: { section: NavSection; item: NavItem; baseLen: number; queryCount: number } | null = null
  for (const section of sections) {
    for (const item of section.items) {
      const candidates = item.matchPaths ? [item.path, ...item.matchPaths] : [item.path]
      for (const candidate of candidates) {
        if (!matchesPath(candidate, pathname, search)) continue
        const { basePath, queryCount } = splitPath(candidate)
        if (
          !best ||
          basePath.length > best.baseLen ||
          (basePath.length === best.baseLen && queryCount > best.queryCount)
        ) {
          best = { section, item, baseLen: basePath.length, queryCount }
        }
      }
    }
  }
  if (best) return { section: best.section, item: best.item }
  const section = sections.find((candidate) => candidate.prefix && matchesPath(candidate.prefix, pathname, search))
  return section ? { section, item: null } : null
}

export function sectionByPrefix(sections: readonly NavSection[], prefix: string): NavSection | null {
  return sections.find((section) => section.prefix === prefix) ?? null
}
