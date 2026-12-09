import { ActionIcon, Tooltip } from '@mantine/core'
import { IconArrowLeft } from '@tabler/icons-react'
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
    <div className="console-detail-heading">
      <Tooltip label="Назад до сторінок" openDelay={300}>
        <ActionIcon component={Link} to={backTo} variant="subtle" color="gray" radius="xl" size="sm" aria-label="Назад до сторінок">
          <IconArrowLeft size={16} stroke={1.8} />
        </ActionIcon>
      </Tooltip>
      <h1>{title}</h1>
    </div>
  )
}
