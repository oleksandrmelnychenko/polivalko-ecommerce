import { useContext } from 'react'
import { Navigate } from 'react-router-dom'
import { AccessDenied, isCashierOnlyUser, useAuth, usePermissions } from '@/features/auth'
import { useNavigation } from '@/features/navigation'
import { useDefaultDocumentTitle, useDocumentTitle } from '@/shared/lib/useDocumentTitle'
import { OverlayRouteContext } from '@/shared/ui/DocumentLink'
import { PageState } from '@/shared/ui/PageState'
import type { ConsoleRoute } from './consoleRoutes'
import { LazyRoute } from './lazyRoute'

export function ConsoleRouteElement({ route }: { route: ConsoleRoute }) {
  const { me, permissions } = useAuth()
  const { can, isLoading } = usePermissions()
  const { firstAllowedPath } = useNavigation()
  const isOverlay = Boolean(useContext(OverlayRouteContext))
  useDefaultDocumentTitle(route.title, !isOverlay)

  if (isLoading) return <PageState kind="loading" />

  if (isCashierOnlyUser(me, permissions) && route.path !== '/sales/pos' && route.path !== '/finance/documents/:id') {
    return <Navigate to="/sales/pos" replace />
  }

  const missingPermission = route.requiredPermissions?.find((permission) => !can(permission))
  if (missingPermission || (!can(route.permissionKey) && !route.alsoAllowedBy?.some(can))) {
    if (route.redirectWhenDenied && firstAllowedPath && firstAllowedPath !== route.path) return <Navigate to={firstAllowedPath} replace />
    return <AccessDenied permissionKey={missingPermission ?? route.permissionKey} homePath={firstAllowedPath ?? '/'} />
  }

  const Page = route.page
  return (
    <LazyRoute>
      <Page />
    </LazyRoute>
  )
}

export function NotFoundRoute() {
  useDocumentTitle('Сторінку не знайдено')
  return <PageState kind="empty" title="Сторінку не знайдено" description="Такої адреси в консолі немає. Оберіть розділ у меню зліва." />
}
