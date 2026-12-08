import type { Icon } from '@tabler/icons-react'
import './site-metrics.css'

type Metric = { label: string; icon: Icon; count: number; total?: number }
const numbers = new Intl.NumberFormat('uk-UA')

export function SiteMetrics({ label, metrics }: { label: string; metrics: Metric[] }) {
  return (
    <dl className="site-metrics" aria-label={label}>
      {metrics.map(({ label: text, icon: Glyph, count, total }) => (
        <div key={text} className="site-metric">
          <dt>
            <Glyph size={15} stroke={1.7} aria-hidden="true" />
            <span>{text}</span>
          </dt>
          <dd>
            {numbers.format(count)}
            {total !== undefined && <small> / {numbers.format(total)}</small>}
          </dd>
        </div>
      ))}
    </dl>
  )
}
