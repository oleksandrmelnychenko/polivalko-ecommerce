import type { MyPermissions, StaffMe } from '@/shared/auth/permissionsApi'

const CASHIER_ROLE_RE = /(?:^|[\s/])касир(?:$|[\s/])|^cashier$/iu

/**
 * Staff assigned to a Cashier role (and not a superuser) work in dedicated
 * cashier mode: they land directly on /sales/pos and see only their terminal.
 */
export function isCashierOnlyUser(me: StaffMe | null, permissions: MyPermissions | null): boolean {
  if (!me || permissions?.isSuperuser) return false
  return CASHIER_ROLE_RE.test(me.roleName.trim())
}
