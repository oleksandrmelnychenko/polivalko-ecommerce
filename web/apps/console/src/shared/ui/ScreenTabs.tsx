import type { ReactNode } from 'react'
import './screen-tabs.css'

export type ScreenTab<V extends string> = {
  value: V
  label: ReactNode
  count?: number | null
  meta?: ReactNode
  hot?: boolean
  title?: string
  footer?: ReactNode
}

type ScreenTabsProps<V extends string> = {
  tabs: ScreenTab<V>[]
  value: V
  label: string
  variant?: 'default' | 'pills'
  wrap?: boolean
  onChange: (value: V) => void
}

const countFormat = new Intl.NumberFormat('uk-UA')

export function ScreenTabs<V extends string>({
  tabs,
  value,
  label,
  variant = 'default',
  wrap = false,
  onChange,
}: ScreenTabsProps<V>) {
  const classes = [
    'app-screen-tabs',
    variant === 'pills' ? 'is-pills' : '',
    wrap ? 'is-wrap' : '',
  ]
    .filter(Boolean)
    .join(' ')

  return (
    <div className={classes}>
      <div className="app-screen-tabs-track" role="tablist" aria-label={label}>
        {tabs.map((tab) => {
          const active = tab.value === value
          return (
            <button
              key={tab.value}
              type="button"
              role="tab"
              aria-selected={active}
              title={tab.title}
              className={`app-screen-tab${active ? ' is-active' : ''}`}
              onClick={() => onChange(tab.value)}
            >
              <span className="app-screen-tab-label">{tab.label}</span>
              {tab.count !== undefined ? (
                <span className={`app-screen-tab-count${tab.hot && tab.count ? ' is-hot' : ''}`}>
                  {tab.count == null ? '·' : countFormat.format(tab.count)}
                </span>
              ) : null}
              {tab.meta ? <span className="app-screen-tab-meta">{tab.meta}</span> : null}
              {tab.footer}
            </button>
          )
        })}
      </div>
    </div>
  )
}
