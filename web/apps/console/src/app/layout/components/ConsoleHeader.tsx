import { AppShell, Burger } from '@mantine/core'
import { useDisclosure } from '@mantine/hooks'
import { Can, usePermissions } from '@/features/auth'
import { FiscalRegistersControl } from '@/features/fiscal-registers'
import { SearchButton } from '@/features/search'
import { StorefrontModeControl } from '@/features/storefront-mode'
import { PermissionKeys } from '@/shared/auth/permissionKeys'
import { PageHeaderActionsSlot } from '@/shared/ui/page-header-actions/PageHeaderActions'
import { ConsoleBrand } from './ConsoleBrand'
import { KyivClock } from './KyivClock'
import { ConsoleAccountMenu } from './ConsoleAccountMenu'
import { ConsoleMobileNav } from './ConsoleMobileNav'

export function ConsoleHeader({
  dashboard,
  isPos = false,
  cashierOnly = false,
}: {
  dashboard: boolean
  isPos?: boolean
  cashierOnly?: boolean
}) {
  const [menuOpened, menu] = useDisclosure(false)
  const { canAny } = usePermissions()
  const canSwitchFiscalRegisters = canAny([PermissionKeys.Settings.SwitchFiscalRegisters, PermissionKeys.Settings.ManagePayments])

  return (
    <AppShell.Header className="console-header">
      <div className="console-header-main">
        <div className="console-header-brand">
          {!cashierOnly ? (
            <Burger
              className={isPos ? 'console-burger console-burger-always' : 'console-burger'}
              opened={menuOpened}
              onClick={menu.toggle}
              size="sm"
              aria-label="Відкрити меню розділів"
            />
          ) : null}
          <ConsoleBrand />
          {isPos ? <span className="console-pos-pill">Каса</span> : null}
        </div>
        <KyivClock />
        <ConsoleAccountMenu />
        {dashboard && <PageHeaderActionsSlot className="console-period-slot" />}
        <div className="console-header-tools">
          {!cashierOnly ? <SearchButton /> : null}
          {canSwitchFiscalRegisters ? <FiscalRegistersControl /> : null}
          {!cashierOnly ? <Can permission={PermissionKeys.Catalog.ManageCollections}><StorefrontModeControl /></Can> : null}
        </div>
      </div>
      {!cashierOnly ? <ConsoleMobileNav opened={menuOpened} onClose={menu.close} /> : null}
    </AppShell.Header>
  )
}
