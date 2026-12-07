import { AppShell } from '@mantine/core'
import type { ReactNode } from 'react'
import { Outlet, useMatch } from 'react-router-dom'
import { isCashierOnlyUser, useAuth } from '@/features/auth'
import { NavigationProvider } from '@/features/navigation'
import { SearchPalette } from '@/features/search'
import { PageHeaderActionsProvider } from '@/shared/ui/page-header-actions/PageHeaderActions'
import { ConsoleHeader } from './components/ConsoleHeader'
import { ConsoleMain } from './components/ConsoleMain'
import { ConsoleSectionNav } from './components/ConsoleSectionNav'
import './layout.css'

export function ConsoleLayout({ overlay }: { overlay?: ReactNode }) {
  const { me, permissions } = useAuth()
  const dashboard = Boolean(useMatch('/'))
  const isPos = Boolean(useMatch('/sales/pos'))
  const cashierOnly = isCashierOnlyUser(me, permissions)
  const hideSidebar = cashierOnly
  return (
    <NavigationProvider>
      <PageHeaderActionsProvider>
        <AppShell
          header={{ height: { base: 60, sm: 68 } }}
          navbar={{ width: 248, breakpoint: '64em', collapsed: { mobile: true, desktop: hideSidebar } }}
          padding={0}
        >
          {!cashierOnly ? (
            <AppShell.Navbar className="console-sidebar">
              <ConsoleSectionNav />
            </AppShell.Navbar>
          ) : null}
          <ConsoleHeader dashboard={dashboard} isPos={isPos} cashierOnly={cashierOnly} />
          <ConsoleMain dashboard={dashboard} isPos={isPos} cashierOnly={cashierOnly}>
            <Outlet />
          </ConsoleMain>
        </AppShell>
        {!cashierOnly ? <SearchPalette /> : null}
        {overlay}
      </PageHeaderActionsProvider>
    </NavigationProvider>
  )
}
