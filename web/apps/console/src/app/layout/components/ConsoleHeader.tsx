import { AppShell, Burger, Tooltip } from '@mantine/core'
import { useMediaQuery } from '@mantine/hooks'
import { IconChevronRight, IconLayoutSidebarLeftCollapse, IconLayoutSidebarLeftExpand } from '@tabler/icons-react'
import { useCallback, useEffect, useState } from 'react'
import { useLocation } from 'react-router-dom'
import { Can, usePermissions } from '@/features/auth'
import { FiscalRegistersControl } from '@/features/fiscal-registers'
import { useNavigation } from '@/features/navigation'
import { SearchButton } from '@/features/search'
import { StorefrontModeControl } from '@/features/storefront-mode'
import { PermissionKeys } from '@/shared/auth/permissionKeys'
import { PageHeaderActionsSlot, PageHeaderTitleSlot } from '@/shared/ui/page-header-actions/PageHeaderActions'
import { ConsoleAccountMenu } from './ConsoleAccountMenu'
import { ConsoleBrand } from './ConsoleBrand'
import { ConsoleMobileNav } from './ConsoleMobileNav'
import { KyivClock } from './KyivClock'

export function ConsoleHeader({
  isPos = false,
  cashierOnly = false,
  sidebarCollapsed = false,
  onToggleSidebar,
}: {
  isPos?: boolean
  cashierOnly?: boolean
  sidebarCollapsed?: boolean
  onToggleSidebar?: () => void
}) {
  const location = useLocation()
  const isDesktop = useMediaQuery('(min-width: 64em)')
  const [menuLocationKey, setMenuLocationKey] = useState<string | null>(null)
  const menuOpened = !isDesktop && menuLocationKey === location.key
  const toggleMenu = useCallback(
    () => setMenuLocationKey((prev) => (prev === location.key ? null : location.key)),
    [location.key],
  )
  const closeMenu = useCallback(() => setMenuLocationKey(null), [])

  useEffect(() => {
    const mql = window.matchMedia('(min-width: 64em)')
    const onChange = (event: MediaQueryListEvent) => {
      if (event.matches) setMenuLocationKey(null)
    }
    mql.addEventListener('change', onChange)
    return () => mql.removeEventListener('change', onChange)
  }, [])

  const { activeSection, activeItem, firstAllowedPath } = useNavigation()
  const { canAny } = usePermissions()
  const canSwitchFiscalRegisters = canAny([PermissionKeys.Settings.SwitchFiscalRegisters, PermissionKeys.Settings.ManagePayments])
  const brandTo = cashierOnly ? null : (firstAllowedPath ?? '/')
  const showSectionCrumb = Boolean(!isPos && activeSection && activeItem && activeSection.label !== activeItem.label)
  const toggleLabel = sidebarCollapsed ? 'Закріпити меню' : 'Згорнути меню в іконки'

  return (
    <AppShell.Header className="console-header">
      <div className="console-header-main" data-cashier-only={cashierOnly || undefined}>
        <div className="console-header-brand">
          {!cashierOnly ? (
            <>
              <Burger
                className="console-burger"
                opened={menuOpened}
                onClick={toggleMenu}
                size="sm"
                aria-label="Відкрити меню розділів"
              />
              {onToggleSidebar ? (
                <Tooltip label={toggleLabel} openDelay={350}>
                  <button
                    type="button"
                    className={`console-sidebar-toggle${!sidebarCollapsed ? ' is-pinned' : ''}`}
                    onClick={onToggleSidebar}
                    aria-label={toggleLabel}
                    aria-expanded={!sidebarCollapsed}
                    aria-pressed={!sidebarCollapsed}
                  >
                    {sidebarCollapsed ? (
                      <IconLayoutSidebarLeftExpand size={19} stroke={1.7} aria-hidden="true" />
                    ) : (
                      <IconLayoutSidebarLeftCollapse size={19} stroke={1.7} aria-hidden="true" />
                    )}
                  </button>
                </Tooltip>
              ) : null}
            </>
          ) : null}
          <ConsoleBrand to={brandTo} />
        </div>

        <span className="console-header-brand-sep" aria-hidden="true" />

        <div className="console-header-context">
          <PageHeaderTitleSlot className="console-header-page-title" />
          <h1 className="console-heading-fallback">
            {isPos ? (
              <>
                <span className="console-pos-pill">Каса</span>
                <span className="visually-hidden">Каса (POS)</span>
              </>
            ) : showSectionCrumb ? (
              <>
                <span className="console-crumb-section">{activeSection?.label}</span>
                <IconChevronRight className="console-crumb-sep" size={13} stroke={1.9} aria-hidden="true" />
                <span className="console-crumb-page">{activeItem?.label}</span>
              </>
            ) : (
              <span className="console-crumb-page">{activeItem?.label ?? activeSection?.label ?? 'Консоль'}</span>
            )}
          </h1>
        </div>

        <PageHeaderActionsSlot className="console-header-page-actions" />
        <span className="console-header-divider" aria-hidden="true" />

        <div className="console-header-right">
          <div className="console-header-tools">
            {!cashierOnly ? <SearchButton /> : null}
            {canSwitchFiscalRegisters ? <FiscalRegistersControl /> : null}
            {!cashierOnly ? (
              <Can permission={PermissionKeys.Catalog.ManageCollections}>
                <StorefrontModeControl />
              </Can>
            ) : null}
          </div>
          <KyivClock />
          <ConsoleAccountMenu />
        </div>
      </div>
      {!cashierOnly ? <ConsoleMobileNav opened={menuOpened} onClose={closeMenu} brandTo={brandTo} /> : null}
    </AppShell.Header>
  )
}
