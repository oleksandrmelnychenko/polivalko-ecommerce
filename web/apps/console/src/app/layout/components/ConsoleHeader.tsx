import { AppShell, Burger, Tooltip } from '@mantine/core'
import { useDisclosure } from '@mantine/hooks'
import { IconLayoutSidebar } from '@tabler/icons-react'
import { Can, usePermissions } from '@/features/auth'
import { FiscalRegistersControl } from '@/features/fiscal-registers'
import { SearchButton } from '@/features/search'
import { StorefrontModeControl } from '@/features/storefront-mode'
import { PermissionKeys } from '@/shared/auth/permissionKeys'
import { ConsoleBrand } from './ConsoleBrand'
import { KyivClock } from './KyivClock'
import { ConsoleAccountMenu } from './ConsoleAccountMenu'
import { ConsoleMobileNav } from './ConsoleMobileNav'

export function ConsoleHeader({
  isPos = false,
  cashierOnly = false,
  sidebarCollapsed = false,
  onToggleSidebar,
}: {
  dashboard?: boolean
  isPos?: boolean
  cashierOnly?: boolean
  sidebarCollapsed?: boolean
  onToggleSidebar?: () => void
}) {
  const [menuOpened, menu] = useDisclosure(false)
  const { canAny } = usePermissions()
  const canSwitchFiscalRegisters = canAny([PermissionKeys.Settings.SwitchFiscalRegisters, PermissionKeys.Settings.ManagePayments])

  return (
    <AppShell.Header className="console-header">
      <div className="console-header-main">
        <div className="console-header-brand">
          {!cashierOnly ? (
            <>
              <Burger
                className="console-burger"
                opened={menuOpened}
                onClick={menu.toggle}
                size="sm"
                aria-label="Відкрити меню розділів"
              />
              {onToggleSidebar ? (
                <Tooltip label={sidebarCollapsed ? 'Закріпити меню' : 'Згорнути меню в іконки'} openDelay={350}>
                  <button
                    type="button"
                    className="console-sidebar-toggle"
                    onClick={onToggleSidebar}
                    aria-label={sidebarCollapsed ? 'Закріпити меню' : 'Згорнути меню в іконки'}
                    aria-expanded={!sidebarCollapsed}
                  >
                    <IconLayoutSidebar size={20} stroke={1.7} aria-hidden="true" />
                  </button>
                </Tooltip>
              ) : null}
            </>
          ) : null}
          <ConsoleBrand />
          {isPos ? <span className="console-pos-pill">Каса</span> : null}
        </div>
        <KyivClock />
        <ConsoleAccountMenu />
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
