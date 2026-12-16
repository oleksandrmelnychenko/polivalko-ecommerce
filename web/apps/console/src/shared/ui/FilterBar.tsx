import { Button, Popover, Stack } from '@mantine/core'
import { IconAdjustmentsHorizontal } from '@tabler/icons-react'
import { useEffect, useRef, useState, type ReactNode } from 'react'
import './filter-bar.css'

type FilterBarProps = {
  search?: ReactNode
  children?: ReactNode
  actions?: ReactNode
  activeCount?: number
  label?: string
  inlineMinWidth?: number
}

export function FilterBar({ search, children, actions, activeCount = 0, label = 'Фільтри', inlineMinWidth = 680 }: FilterBarProps) {
  const [expanded, setExpanded] = useState(false)
  const [narrow, setCollapsed] = useState(false)
  const collapsed = Boolean(children) && narrow
  const barRef = useRef<HTMLDivElement | null>(null)
  const actionsRef = useRef<HTMLDivElement | null>(null)

  useEffect(() => {
    if (!children) return
    const node = barRef.current
    if (!node || typeof ResizeObserver === 'undefined') return
    const updateFit = () => {
      const actionsWidth = actionsRef.current?.offsetWidth ?? 360
      setCollapsed(node.clientWidth > 0 && node.clientWidth < actionsWidth + inlineMinWidth)
    }
    const observer = new ResizeObserver(updateFit)
    observer.observe(node)
    if (actionsRef.current) observer.observe(actionsRef.current)
    return () => observer.disconnect()
  }, [children, inlineMinWidth])

  return (
    <div
      ref={barRef}
      className="app-filter-bar"
      role="search"
      aria-label={label}
      data-expanded={expanded || undefined}
      data-collapsed={collapsed || undefined}
    >
      {search || children ? (
        <div className="app-filter-fields">
          {search}
          {children ? (
            collapsed ? (
              <Popover
                opened={expanded}
                onChange={setExpanded}
                width={320}
                middlewares={{ shift: { crossAxis: true, padding: 8 } }}
                position="bottom-start"
                shadow="md"
                withinPortal
                trapFocus={false}
                closeOnClickOutside
              >
                <Popover.Target>
                  <Button
                    className="app-filter-popover-btn"
                    variant={expanded || activeCount > 0 ? 'filled' : 'default'}
                    aria-expanded={expanded}
                    leftSection={<IconAdjustmentsHorizontal size={16} stroke={1.7} />}
                    rightSection={activeCount > 0 ? <span className="app-filter-toggle-count">{activeCount}</span> : null}
                    onClick={() => setExpanded((value) => !value)}
                  >
                    Фільтри
                  </Button>
                </Popover.Target>
                <Popover.Dropdown className="app-filter-popover-dropdown">
                  <Stack gap="xs">{children}</Stack>
                </Popover.Dropdown>
              </Popover>
            ) : (
              <div className="app-filter-more">{children}</div>
            )
          ) : null}
        </div>
      ) : null}
      {actions ? <div ref={actionsRef} className="app-filter-actions">{actions}</div> : null}
    </div>
  )
}
