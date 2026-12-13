import { useEffect, useMemo, useRef } from 'react'
import { Link } from 'react-router-dom'
import { useNavigation, useNavigationBadge } from '@/features/navigation'
import { NavBadge } from './NavBadge'

export const ADMIN_SECTION_IDS = new Set(['site', 'settings', 'system'])

export function ConsoleAdminNav() {
  const { sections, activeItem } = useNavigation()
  const badgeOf = useNavigationBadge()
  const currentId = activeItem?.id
  const activeLinkRef = useRef<HTMLAnchorElement>(null)

  const adminSections = useMemo(
    () => sections.filter((section) => ADMIN_SECTION_IDS.has(section.id)),
    [sections],
  )

  useEffect(() => {
    activeLinkRef.current?.scrollIntoView({ block: 'nearest' })
  }, [currentId])

  if (adminSections.length === 0) return null

  return (
    <aside className="console-admin-nav" aria-label="Меню адміністрування">
      <div className="console-admin-nav-header">
        <span className="console-admin-nav-title">Адміністрування</span>
      </div>
      <nav className="console-admin-nav-body" aria-label="Розділи адміністрування">
        {adminSections.map((section) => (
          <div key={section.id} className="console-mobile-section">
            <p className="console-mobile-section-title">{section.label}</p>
            {section.items.map((item) => {
              const ItemIcon = item.icon
              const current = item.id === currentId
              return (
                <Link
                  key={item.id}
                  ref={current ? activeLinkRef : undefined}
                  to={item.path}
                  className={`console-mobile-link${current ? ' is-active' : ''}`}
                  aria-current={current ? 'page' : undefined}
                >
                  <ItemIcon size={18} stroke={1.7} aria-hidden="true" />
                  <span>{item.label}</span>
                  <NavBadge count={badgeOf(item)} tone={item.badgeTone} label={item.label} />
                </Link>
              )
            })}
          </div>
        ))}
      </nav>
    </aside>
  )
}
