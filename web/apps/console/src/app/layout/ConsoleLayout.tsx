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

function readSidebarCollapsed(): boolean {
  try {
    return window.localStorage.getItem(SIDEBAR_STORAGE_KEY) === '1'
  } catch {
    return false
  }
}

export function ConsoleLayout({ overlay }: { overlay?: ReactNode }) {
  const { me, permissions } = useAuth()
  const isPos = Boolean(useMatch('/sales/pos'))
  const cashierOnly = isCashierOnlyUser(me, permissions)
  const [sidebarCollapsed, setSidebarCollapsed] = useState(readSidebarCollapsed)
  const toggleSidebar = useCallback(() => {
    setSidebarCollapsed((prev) => {
      const next = !prev
      try {
        window.localStorage.setItem(SIDEBAR_STORAGE_KEY, next ? '1' : '0')
      } catch {
        // Ignore storage errors in restricted contexts.
      }
      return next
    })
  }, [])
  const hideSidebar = cashierOnly || sidebarCollapsed
  return (
    <NavigationProvider>
      <PageHeaderActionsProvider>
        <AppShell
          header={{ height: { base: 54, sm: 58 } }}
          navbar={{ width: 248, breakpoint: '64em', collapsed: { mobile: true, desktop: hideSidebar } }}
          padding={0}
        >
          {!cashierOnly ? (
            <AppShell.Navbar className="console-sidebar">
              <ConsoleSectionNav />
            </AppShell.Navbar>
          ) : null}
          <ConsoleHeader
            isPos={isPos}
            cashierOnly={cashierOnly}
            sidebarCollapsed={sidebarCollapsed}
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
