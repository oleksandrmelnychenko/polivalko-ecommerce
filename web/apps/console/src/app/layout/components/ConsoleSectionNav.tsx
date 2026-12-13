import { Tooltip } from '@mantine/core'
import { IconChevronDown, IconChevronRight, IconSettings } from '@tabler/icons-react'
import { useEffect, useMemo, useRef, useState } from 'react'
import { Link } from 'react-router-dom'
import { useNavigation, useNavigationBadge, type NavSection } from '@/features/navigation'
import { ADMIN_SECTION_IDS } from './ConsoleAdminNav'
import { NavBadge } from './NavBadge'

interface ConsoleSectionNavProps {
  onNavigate?: () => void
  collapsed?: boolean
  inlineAdmin?: boolean
  adminMenuOpen?: boolean
  onToggleAdminMenu?: () => void
  onSelectPrimary?: () => void
}

export function ConsoleSectionNav({
  onNavigate,
  collapsed = false,
  inlineAdmin = false,
  adminMenuOpen = false,
  onToggleAdminMenu,
  onSelectPrimary,
}: ConsoleSectionNavProps) {
  const { sections, activeSection, activeItem } = useNavigation()
  const badgeOf = useNavigationBadge()
  const currentId = activeItem?.id
  const activeLinkRef = useRef<HTMLAnchorElement>(null)
  const activeInAdmin = Boolean(activeSection && ADMIN_SECTION_IDS.has(activeSection.id))
  const [mobileAdminExpanded, setMobileAdminExpanded] = useState<boolean | null>(null)
  const inlineOpen = mobileAdminExpanded ?? activeInAdmin

  const { primarySections, adminSections } = useMemo(() => {
    const primary: NavSection[] = []
    const admin: NavSection[] = []
    for (const section of sections) {
      if (ADMIN_SECTION_IDS.has(section.id)) admin.push(section)
      else primary.push(section)
    }
    return { primarySections: primary, adminSections: admin }
  }, [sections])

  const adminBadge = useMemo(() => {
    let count = 0
    let tone: 'hot' | 'bad' = 'hot'
    for (const section of adminSections) {
      for (const item of section.items) {
        const value = badgeOf(item)
        count += value
        if (value > 0 && item.badgeTone === 'bad') tone = 'bad'
      }
    }
    return { count, tone }
  }, [adminSections, badgeOf])

  useEffect(() => {
    activeLinkRef.current?.scrollIntoView({ block: 'nearest' })
  }, [currentId])

  if (sections.length === 0) return null

  const renderSection = (section: NavSection, isPrimary: boolean, nested = false) => (
    <div key={section.id} className={nested ? 'console-nav-sub-section' : 'console-mobile-section'}>
      <p className="console-mobile-section-title">{section.label}</p>
      {section.items.map((item) => {
        const ItemIcon = item.icon
        const current = item.id === currentId
        const link = (
          <Link
            key={item.id}
            ref={current ? activeLinkRef : undefined}
            to={item.path}
            className={`console-mobile-link${current ? ' is-active' : ''}`}
            aria-current={current ? 'page' : undefined}
            aria-label={collapsed ? item.label : undefined}
            onClick={() => {
              if (isPrimary) onSelectPrimary?.()
              onNavigate?.()
            }}
          >
            <ItemIcon size={collapsed ? 20 : 18} stroke={1.7} aria-hidden="true" />
            <span>{item.label}</span>
            <NavBadge count={badgeOf(item)} tone={item.badgeTone} label={item.label} />
          </Link>
        )
        return collapsed ? (
          <Tooltip key={item.id} label={item.label} position="right" withArrow openDelay={150}>
            {link}
          </Tooltip>
        ) : (
          link
        )
      })}
    </div>
  )

  const triggerActive = inlineAdmin ? !inlineOpen && activeInAdmin : activeInAdmin
  const triggerOpen = !inlineAdmin && !activeInAdmin && adminMenuOpen
  const adminTrigger = (
    <button
      type="button"
      className={`console-mobile-link console-nav-group-trigger${triggerActive ? ' is-active' : ''}${triggerOpen ? ' is-open' : ''}`}
      aria-expanded={inlineAdmin ? inlineOpen : adminMenuOpen}
      aria-label={collapsed ? 'Адміністрування' : undefined}
      onClick={() => {
        if (inlineAdmin) setMobileAdminExpanded(!inlineOpen)
        else onToggleAdminMenu?.()
      }}
    >
      <IconSettings size={collapsed ? 20 : 18} stroke={1.7} aria-hidden="true" />
      <span>Адміністрування</span>
      <NavBadge count={adminBadge.count} tone={adminBadge.tone} label="Адміністрування" />
      {inlineAdmin && inlineOpen ? (
        <IconChevronDown size={15} stroke={1.8} className="console-nav-group-chevron" aria-hidden="true" />
      ) : (
        <IconChevronRight size={15} stroke={1.8} className="console-nav-group-chevron" aria-hidden="true" />
      )}
    </button>
  )

  return (
    <nav className="console-section-nav" aria-label="Розділи консолі">
      {primarySections.map((section) => renderSection(section, true))}
      {adminSections.length > 0 ? (
        <div className="console-mobile-section">
          {collapsed ? (
            <Tooltip label="Адміністрування" position="right" withArrow openDelay={150} disabled={adminMenuOpen}>
              {adminTrigger}
            </Tooltip>
          ) : (
            adminTrigger
          )}
          {inlineAdmin && inlineOpen ? (
            <div className="console-nav-submenu">
              {adminSections.map((section) => renderSection(section, false, true))}
            </div>
          ) : null}
        </div>
      ) : null}
    </nav>
  )
}
