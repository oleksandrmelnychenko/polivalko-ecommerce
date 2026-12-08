import { AppShell } from '@mantine/core'
import { useCallback, useState, type ReactNode } from 'react'
import { Outlet, useMatch } from 'react-router-dom'
import { isCashierOnlyUser, useAuth } from '@/features/auth'
import { NavigationProvider } from '@/features/navigation'
import { SearchPalette } from '@/features/search'
import { PageHeaderActionsProvider } from '@/shared/ui/page-header-actions/PageHeaderActions'
import { ConsoleHeader } from './components/ConsoleHeader'
import { ConsoleMain } from './components/ConsoleMain'
import { ConsoleSectionNav } from './components/ConsoleSectionNav'
import './layout.css'

const SIDEBAR_STORAGE_KEY = 'polivalko.console.sidebarCollapsed'
const POS_SIDEBAR_EXPANDED_KEY = 'polivalko.console.posSidebarExpanded'

function readStoredFlag(key: string): boolean {
  try {
    return window.localStorage.getItem(key) === '1'
  } catch {
    return false
  }
}

function writeStoredFlag(key: string, value: boolean): void {
  try {
    window.localStorage.setItem(key, value ? '1' : '0')
  } catch {
    // Ignore storage errors in restricted contexts.
  }
}

export function ConsoleLayout({ overlay }: { overlay?: ReactNode }) {
  const { me, permissions } = useAuth()
  const isPos = Boolean(useMatch('/sales/pos'))
  const cashierOnly = isCashierOnlyUser(me, permissions)
  const [sidebarCollapsed, setSidebarCollapsed] = useState(() => readStoredFlag(SIDEBAR_STORAGE_KEY))
  const [posSidebarExpanded, setPosSidebarExpanded] = useState(() => readStoredFlag(POS_SIDEBAR_EXPANDED_KEY))
  const effectiveSidebarCollapsed = isPos ? !posSidebarExpanded : sidebarCollapsed
  const toggleSidebar = useCallback(() => {
    if (isPos) {
      setPosSidebarExpanded((prev) => {
        const next = !prev
        writeStoredFlag(POS_SIDEBAR_EXPANDED_KEY, next)
        return next
      })
      return
    }
    setSidebarCollapsed((prev) => {
      const next = !prev
      writeStoredFlag(SIDEBAR_STORAGE_KEY, next)
      return next
    })
  }, [isPos])
  const expandSidebar = useCallback(() => {
    if (isPos) {
      setPosSidebarExpanded(true)
      writeStoredFlag(POS_SIDEBAR_EXPANDED_KEY, true)
      return
    }
    setSidebarCollapsed(false)
    writeStoredFlag(SIDEBAR_STORAGE_KEY, false)
  }, [isPos])
  return (
    <NavigationProvider>
      <PageHeaderActionsProvider>
        <AppShell
          header={{ height: { base: 54, sm: 58 } }}
          navbar={{
            width: cashierOnly ? 0 : effectiveSidebarCollapsed ? 60 : 274,
            breakpoint: '64em',
            collapsed: { mobile: true, desktop: cashierOnly },
          }}
          padding={0}
        >
          {!cashierOnly ? (
            <AppShell.Navbar
              className={`console-sidebar${effectiveSidebarCollapsed ? ' is-collapsed' : ''}`}
              data-collapsed={effectiveSidebarCollapsed || undefined}
            >
              <ConsoleSectionNav collapsed={effectiveSidebarCollapsed} onRequestExpand={expandSidebar} />
            </AppShell.Navbar>
          ) : null}
          <ConsoleHeader
            isPos={isPos}
            cashierOnly={cashierOnly}
            sidebarCollapsed={effectiveSidebarCollapsed}
            onToggleSidebar={toggleSidebar}
          />
          <ConsoleMain isPos={isPos}>
            <Outlet />
          </ConsoleMain>
        </AppShell>
        {!cashierOnly ? <SearchPalette /> : null}
        {overlay}
      </PageHeaderActionsProvider>
    </NavigationProvider>
  )
}
