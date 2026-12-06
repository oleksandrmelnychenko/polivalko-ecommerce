import { AppShell } from '@mantine/core'
import type { PropsWithChildren } from 'react'
import { useLocation, useMatch } from 'react-router-dom'
import { useNavigation } from '@/features/navigation'
import { PageHeaderActionsSlot, PageHeaderTitleSlot } from '@/shared/ui/page-header-actions/PageHeaderActions'
import { ConsoleSectionTabs } from './ConsoleSectionTabs'

export function ConsoleMain({
  children,
  dashboard,
  isPos = false,
  cashierOnly = false,
}: PropsWithChildren<{ dashboard: boolean; isPos?: boolean; cashierOnly?: boolean }>) {
  const { pathname } = useLocation()
  const { activeItem, activeSection, activeSectionItems } = useNavigation()
  const matchesTabPath = Boolean(
    activeItem &&
      [activeItem.path.split('?')[0], ...(activeItem.matchPaths ?? [])].some(
        (candidate) => candidate.split('?')[0] === pathname,
      ),
  )
  const productDialog = useMatch('/catalog/products/:id')
  const catalogImport = useMatch('/catalog/import')
  const isCatalogList = activeSection?.id === 'catalog' && Boolean(matchesTabPath || productDialog || catalogImport)
  const siteWorkspace = Boolean(useMatch('/site/*'))
  const pageEditor = useMatch('/site/pages/:slug')
  const settingsWorkspace = useMatch('/settings/*')
  const hasTabHeading = activeSectionItems.length > 1 && matchesTabPath
  const compactHeader = isPos || hasTabHeading || isCatalogList || activeSection?.id === 'partners' || (siteWorkspace && !pageEditor)
  return (
    <AppShell.Main
      id="main"
      data-section={activeSection?.id}
      data-pos-workspace={isPos || undefined}
      data-site-workspace={siteWorkspace || Boolean(settingsWorkspace) || undefined}
    >
      <div className="console-content">
        {compactHeader && <h1 className="visually-hidden">{catalogImport ? 'Імпорт товарів' : activeItem?.label}</h1>}
        {!dashboard && !compactHeader && <div className="console-page-title-row">
          <PageHeaderTitleSlot className="console-header-page-title" />
          <h1 className="console-heading-fallback">{activeItem?.label ?? activeSection?.label ?? 'Консоль'}</h1>
        </div>}
        {!(isPos && cashierOnly) ? (
          <div className="console-page-toolbar">
            {!cashierOnly ? <ConsoleSectionTabs /> : null}
            {!dashboard && <PageHeaderActionsSlot className="console-header-page-actions" />}
          </div>
        ) : (
          <div className="console-page-toolbar console-pos-cashier-bar">
            <PageHeaderActionsSlot className="console-header-page-actions" />
          </div>
        )}
        <div className="console-frame">{children}</div>
      </div>
    </AppShell.Main>
  )
}
