import { AppShell } from '@mantine/core'
import type { PropsWithChildren, ReactNode } from 'react'
import { useMatch } from 'react-router-dom'
import { useNavigation } from '@/features/navigation'

export function ConsoleMain({
  children,
  isPos = false,
  secondaryNav,
}: PropsWithChildren<{ isPos?: boolean; secondaryNav?: ReactNode }>) {
  const { activeSection } = useNavigation()
  const siteWorkspace = Boolean(useMatch('/site/*'))
  const settingsWorkspace = Boolean(useMatch('/settings/*'))
  const navkoloWorkspace = Boolean(useMatch('/system/navkolo'))

  return (
    <AppShell.Main
      id="main"
      data-section={activeSection?.id}
      data-pos-workspace={isPos || undefined}
      data-site-workspace={siteWorkspace || settingsWorkspace || navkoloWorkspace || undefined}
    >
      <div className="console-main-body">
        {secondaryNav}
        <div className="console-content">
          <div className="console-frame">{children}</div>
        </div>
      </div>
    </AppShell.Main>
  )
}
