import {
  IconAddressBook,
  IconBasket,
  IconBoxSeam,
  IconChartPie,
  IconChevronDown,
  IconCoins,
  IconPackages,
  IconServerCog,
  IconSettings,
  IconWorld,
  type Icon,
} from '@tabler/icons-react'
import { useCallback, useEffect, useId, useRef, useState, type MouseEvent } from 'react'
import { Link } from 'react-router-dom'
import { useNavigation } from '@/features/navigation'
import { NavBadge } from './NavBadge'

const OPEN_SECTIONS_STORAGE_KEY = 'polivalko.console.navOpenSections'

const SECTION_ICONS: Readonly<Record<string, Icon>> = {
  sales: IconBasket,
  catalog: IconPackages,
  warehouse: IconBoxSeam,
  partners: IconAddressBook,
  finance: IconCoins,
  analytics: IconChartPie,
  site: IconWorld,
  settings: IconSettings,
  system: IconServerCog,
}

function readStoredOpenMap(): Record<string, boolean> {
  try {
    const raw = window.localStorage.getItem(OPEN_SECTIONS_STORAGE_KEY)
    if (!raw) return {}
    const parsed: unknown = JSON.parse(raw)
    if (!parsed || typeof parsed !== 'object' || Array.isArray(parsed)) return {}
    const result: Record<string, boolean> = {}
    for (const [key, value] of Object.entries(parsed)) {
      if (typeof value === 'boolean') result[key] = value
    }
    return result
  } catch {
    return {}
  }
}

function writeStoredOpenMap(map: Record<string, boolean>): void {
  try {
    window.localStorage.setItem(OPEN_SECTIONS_STORAGE_KEY, JSON.stringify(map))
  } catch {
    // Ignore storage errors in restricted contexts.
  }
}

export function ConsoleSectionNav({
  onNavigate,
  collapsed = false,
  onRequestExpand,
}: {
  onNavigate?: () => void
  collapsed?: boolean
  onRequestExpand?: () => void
}) {
  const { sections, activeSection, activeItem, badgeOf } = useNavigation()
  const idPrefix = useId()
  const currentId = activeItem?.id
  const activeNavKey = currentId ?? activeSection?.id ?? ''
  const activeLinkRef = useRef<HTMLAnchorElement>(null)
  const [openMap, setOpenMap] = useState<Record<string, boolean>>(readStoredOpenMap)
  const [closedActiveKey, setClosedActiveKey] = useState<string | null>(null)

  const toggleSection = useCallback(
    (sectionId: string, currentlyOpen: boolean, isActiveSection: boolean) => {
      const isCoarseCollapsed =
        collapsed && typeof window !== 'undefined' && !window.matchMedia('(hover: hover) and (pointer: fine)').matches
      const nextOpen = isCoarseCollapsed ? true : !currentlyOpen
      setOpenMap((prev) => {
        const next = { ...prev, [sectionId]: nextOpen }
        writeStoredOpenMap(next)
        return next
      })
      if (isActiveSection) {
        setClosedActiveKey(nextOpen ? null : `${sectionId}:${activeNavKey}`)
      }
      if (isCoarseCollapsed) {
        onRequestExpand?.()
      }
    },
    [activeNavKey, collapsed, onRequestExpand],
  )

  const handleLinkClick = useCallback(
    (event: MouseEvent<HTMLAnchorElement>) => {
      onNavigate?.()
      if (collapsed) {
        event.currentTarget.blur()
      }
    },
    [collapsed, onNavigate],
  )

  useEffect(() => {
    activeLinkRef.current?.scrollIntoView({ block: 'nearest' })
  }, [currentId])

  if (sections.length === 0) return null

  return (
    <nav className="console-section-nav" aria-label="Розділи консолі">
      {sections.map((section) => {
        if (section.items.length === 1) {
          const item = section.items[0]
          const ItemIcon = item.icon
          const current = item.id === currentId
          return (
            <div key={section.id} className="console-mobile-section console-nav-single">
              <Link
                ref={current ? activeLinkRef : undefined}
                to={item.path}
                title={collapsed ? item.label : undefined}
                className={`console-mobile-link${current ? ' is-active' : ''}`}
                aria-current={current ? 'page' : undefined}
                onClick={handleLinkClick}
              >
                <ItemIcon size={18} stroke={1.7} aria-hidden="true" />
                <span className="console-nav-label">{item.label}</span>
                <NavBadge count={badgeOf(item)} tone={item.badgeTone} label={item.label} />
              </Link>
            </div>
          )
        }

        const isActiveSection = section.id === activeSection?.id
        const activeExplicitlyClosed = closedActiveKey === `${section.id}:${activeNavKey}`
        const isOpen = (openMap[section.id] ?? false) || (isActiveSection && !activeExplicitlyClosed)
        const SectionIcon = SECTION_ICONS[section.id] ?? section.items[0].icon
        const sectionBadgeCount = section.items.reduce((sum, item) => sum + badgeOf(item), 0)
        const sectionBadgeTone = section.items.some((item) => item.badgeTone === 'bad' && badgeOf(item) > 0) ? 'bad' : 'hot'
        const panelId = `${idPrefix}-section-${section.id}`

        return (
          <div key={section.id} className="console-mobile-section">
            <button
              type="button"
              className={`console-nav-group-toggle${isActiveSection ? ' is-active-section' : ''}${isOpen ? ' is-open' : ''}`}
              aria-expanded={isOpen}
              aria-controls={panelId}
              title={collapsed ? section.label : undefined}
              onClick={() => toggleSection(section.id, isOpen, isActiveSection)}
            >
              <SectionIcon size={18} stroke={1.7} aria-hidden="true" />
              <span className="console-nav-label">{section.label}</span>
              {!isOpen ? <NavBadge count={sectionBadgeCount} tone={sectionBadgeTone} label={section.label} /> : null}
              <IconChevronDown className="console-nav-group-chevron" size={14} stroke={1.9} aria-hidden="true" />
            </button>
            {isOpen ? (
              <div id={panelId} className="console-nav-group-items">
                {section.items.map((item) => {
                  const ItemIcon = item.icon
                  const current = item.id === currentId
                  return (
                    <Link
                      key={item.id}
                      ref={current ? activeLinkRef : undefined}
                      to={item.path}
                      title={collapsed ? item.label : undefined}
                      className={`console-mobile-link console-nav-sublink${current ? ' is-active' : ''}`}
                      aria-current={current ? 'page' : undefined}
                      onClick={handleLinkClick}
                    >
                      <ItemIcon size={18} stroke={1.7} aria-hidden="true" />
                      <span className="console-nav-label">{item.label}</span>
                      <NavBadge count={badgeOf(item)} tone={item.badgeTone} label={item.label} />
                    </Link>
                  )
                })}
              </div>
            ) : null}
          </div>
        )
      })}
    </nav>
  )
}
