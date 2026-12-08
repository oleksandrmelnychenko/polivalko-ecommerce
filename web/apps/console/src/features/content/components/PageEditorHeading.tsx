import { IconChevronRight } from '@tabler/icons-react'
import { Link, useLocation } from 'react-router-dom'
import { CONTENT_PAGES_PATH } from '../lib/contentLinks'

export function PageEditorHeading({ title }: { title: string }) {
  const location = useLocation()
  const rawBackTo = (location.state as { backTo?: unknown } | null)?.backTo
  const backTo =
    typeof rawBackTo === 'string' && (rawBackTo === CONTENT_PAGES_PATH || rawBackTo.startsWith(`${CONTENT_PAGES_PATH}?`))
      ? rawBackTo
      : CONTENT_PAGES_PATH

  return (
    <nav className="content-crumbs" aria-label="Хлібні крихти">
      <Link to={backTo}>Сторінки</Link>
      <IconChevronRight size={14} stroke={1.8} aria-hidden="true" />
      <span aria-current="page">{title}</span>
    </nav>
  )
}
