import type { Icon } from '@tabler/icons-react'
import { useId, type ReactNode } from 'react'
import { MetricLabel } from '@/shared/ui/MetricCard'

type Props = {
  title?: string
  icon?: Icon
  ariaLabel?: string
  hideHeader?: boolean
  actions?: ReactNode
  children: ReactNode
}

export function SalesRegister({ title, icon, ariaLabel, hideHeader = false, actions, children }: Props) {
  const titleId = useId()
  const hasHeading = !hideHeader && Boolean(title)
  const showHeader = !hideHeader && (hasHeading || Boolean(actions))
  return (
    <section
      className="sales-register"
      aria-labelledby={hasHeading ? titleId : undefined}
      aria-label={!hasHeading ? (ariaLabel ?? title) : undefined}
    >
      {showHeader ? (
        <header className="sales-register-head">
          {hasHeading ? (
            <h2 id={titleId}>{icon ? <MetricLabel icon={icon}>{title}</MetricLabel> : title}</h2>
          ) : null}
          {actions ? <div className="sales-register-actions">{actions}</div> : null}
        </header>
      ) : null}
      {children}
    </section>
  )
}
