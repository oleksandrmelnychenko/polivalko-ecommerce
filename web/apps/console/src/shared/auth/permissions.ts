import { isAdminOnlyPermission } from './permissionKeys'
import type { MyPermissions } from './permissionsApi'

export function hasPermission(permissionKey: string, permissions: MyPermissions | null): boolean {
  if (!permissions) return false
  if (permissions.isSuperuser) return true
  return !isAdminOnlyPermission(permissionKey) && permissions.permissionKeys.includes(permissionKey)
}
