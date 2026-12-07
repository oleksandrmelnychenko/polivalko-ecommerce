import { useEffect, useRef } from 'react'
import { Link, useMatch } from 'react-router-dom'
import { useNavigation } from '@/features/navigation'
import { NavBadge } from './NavBadge'

export function ConsoleSectionNav({ onNavigate }: { onNavigate?: () => void }) {
  const { sections, activeItem, badgeOf } = useNavigation()
  const onCatalogImport = Boolean(useMatch('/catalog/import'))
  const currentId = onCatalogImport ? 'products' : activeItem?.id
  const activeLinkRef = useRef<HTMLAnchorElement>(null)

  useEffect(() => {
    activeLinkRef.current?.scrollIntoView({ block: 'nearest' })
  }, [currentId])

  if (sections.length === 0) return null

  return (
    <nav className="console-section-nav" aria-label="Розділи консолі">
      {sections.map((section) => (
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
                aria-current={current ? (onCatalogImport ? 'location' : 'page') : undefined}
                onClick={onNavigate}
              >
                <ItemIcon size={18} stroke={1.7} aria-hidden="true" />
                <span className="console-nav-label">{item.label}</span>
                <NavBadge count={badgeOf(item)} tone={item.badgeTone} label={item.label} />
              </Link>
            )
          })}
        </div>
      ))}
    </nav>
  )
}
