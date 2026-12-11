import { AppShell } from '@mantine/core'
import { useCallback, useMemo, useState, type ReactNode } from 'react'
import { Outlet, useMatch, useNavigate } from 'react-router-dom'
import { isCashierOnlyUser, useAuth } from '@/features/auth'
import { NavigationProvider, useNavigation } from '@/features/navigation'
import { SearchPalette } from '@/features/search'
import { PageHeaderActionsProvider } from '@/shared/ui/page-header-actions/PageHeaderActions'
import { ADMIN_SECTION_IDS, ConsoleAdminNav } from './components/ConsoleAdminNav'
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

function ConsoleShell({
  isPos,
  cashierOnly,
  sidebarCollapsed,
  onToggleSidebar,
  overlay,
}: {
  isPos: boolean
  cashierOnly: boolean
  sidebarCollapsed: boolean
  onToggleSidebar: () => void
  overlay?: ReactNode
}) {
  const { sections, activeSection } = useNavigation()
  const navigate = useNavigate()
  const activeSectionId = activeSection?.id
  const activeInAdmin = Boolean(activeSectionId && ADMIN_SECTION_IDS.has(activeSectionId))
  const [adminOverride, setAdminOverride] = useState<{ sectionId: string | undefined; open: boolean } | null>(null)

  const firstAdminPath = useMemo(() => {
    for (const section of sections) {
      if (ADMIN_SECTION_IDS.has(section.id) && section.items.length > 0) {
        return section.items[0].path
      }
    }
    return null
  }, [sections])

  const adminMenuOpen =
    !cashierOnly &&
    (adminOverride && adminOverride.sectionId === activeSectionId ? adminOverride.open : activeInAdmin)

  const handleToggleAdminMenu = useCallback(() => {
    if (!activeInAdmin && firstAdminPath) {
      setAdminOverride(null)
      navigate(firstAdminPath)
      return
    }
    setAdminOverride((prev) => {
      const currentOpen = prev && prev.sectionId === activeSectionId ? prev.open : activeInAdmin
      return { sectionId: activeSectionId, open: !currentOpen }
    })
  }, [activeInAdmin, activeSectionId, firstAdminPath, navigate])

  const handleCloseAdminMenu = useCallback(() => {
    setAdminOverride({ sectionId: activeSectionId, open: false })
  }, [activeSectionId])

  return (
    <>
      <AppShell
        header={{ height: { base: 60, sm: 68 } }}
        navbar={{ width: sidebarCollapsed ? 68 : 248, breakpoint: '64em', collapsed: { mobile: true, desktop: cashierOnly } }}
        padding={0}
      >
        {!cashierOnly ? (
          <AppShell.Navbar className="console-sidebar" data-collapsed={sidebarCollapsed || undefined}>
            <ConsoleSectionNav
              collapsed={sidebarCollapsed}
              adminMenuOpen={adminMenuOpen}
              onToggleAdminMenu={handleToggleAdminMenu}
              onSelectPrimary={handleCloseAdminMenu}
            />
          </AppShell.Navbar>
        ) : null}
        <ConsoleHeader
          isPos={isPos}
          cashierOnly={cashierOnly}
          sidebarCollapsed={sidebarCollapsed}
          onToggleSidebar={onToggleSidebar}
        />
        <ConsoleMain
          isPos={isPos}
          secondaryNav={adminMenuOpen ? <ConsoleAdminNav /> : null}
        >
          <Outlet />
        </ConsoleMain>
      </AppShell>
      {!cashierOnly ? <SearchPalette /> : null}
      {overlay}
    </>
  )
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

  return (
    <NavigationProvider>
      <PageHeaderActionsProvider>
        <ConsoleShell
          isPos={isPos}
          cashierOnly={cashierOnly}
          sidebarCollapsed={sidebarCollapsed}
          onToggleSidebar={toggleSidebar}
          overlay={overlay}
        />
      </PageHeaderActionsProvider>
    </NavigationProvider>
  )
}
