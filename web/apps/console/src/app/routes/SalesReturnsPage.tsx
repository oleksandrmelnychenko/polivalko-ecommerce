import { lazy } from 'react'
import { Navigate, useSearchParams } from 'react-router-dom'
import { usePermissions } from '@/features/auth'
import { PermissionKeys } from '@/shared/auth/permissionKeys'

const AccountingReturns = lazy(() => import('@/features/accounting/pages/AccountingReturnsPage').then((m) => ({ default: m.AccountingReturnsPage })))

const WEB_REFUND_STATUSES = new Set(['pending', 'succeeded', 'failed'])

function buildSearch(params: URLSearchParams): string {
  const next = new URLSearchParams(params)
  next.delete('source')
  const qs = next.toString()
  return qs ? `?${qs}` : ''
}

export default function SalesReturnsPage() {
  const { can } = usePermissions()
  const [params] = useSearchParams()
  const canViewAccounting = can(PermissionKeys.Accounting.View)
  const canViewShop = can(PermissionKeys.Orders.View)
  const requested = params.get('source')

  if (!canViewAccounting) {
    return <Navigate to={`/sales/web-returns${buildSearch(params)}`} replace />
  }
  if (requested === 'supplier') {
    return <Navigate to={`/warehouse/supplier-returns${buildSearch(params)}`} replace />
  }
  const status = params.get('status')
  const isLegacyWebLink =
    requested === 'web' ||
    (!requested && (params.has('id') || params.has('pageSize') || Boolean(status && WEB_REFUND_STATUSES.has(status))))
  if (isLegacyWebLink && canViewShop) {
    return <Navigate to={`/sales/web-returns${buildSearch(params)}`} replace />
  }
  return <AccountingReturns />
}
