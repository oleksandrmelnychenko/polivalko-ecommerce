import { IconX } from '@tabler/icons-react'
import { memo, useCallback, useEffect, useRef, useState } from 'react'
import type { YoyWindowMode } from '../../api/businessAnalytics'
import { resolveMonthStripSelection, YOY_MONTH_OPTIONS, type MonthStripAction } from './yoyUtils'

const QUARTER_GROUPS = [
  YOY_MONTH_OPTIONS.slice(0, 3),
  YOY_MONTH_OPTIONS.slice(3, 6),
  YOY_MONTH_OPTIONS.slice(6, 9),
  YOY_MONTH_OPTIONS.slice(9, 12),
] as const

function formatMonthRangeLabel(fromMonth: number, toMonth: number): string {
  const fromOpt = YOY_MONTH_OPTIONS[fromMonth - 1]
  const toOpt = YOY_MONTH_OPTIONS[toMonth - 1]
  if (!fromOpt || !toOpt) return ''
  if (fromMonth === toMonth) return fromOpt.label
  return `${fromOpt.short}–${toOpt.short}`
}

export const YoyMonthStrip = memo(function YoyMonthStrip({
  windowMode,
  fromMonth,
  toMonth,
  quarter,
  asOfMonth,
  latestYear,
  onAction,
}: {
  windowMode: YoyWindowMode
  fromMonth: number
  toMonth: number
  quarter: number
  asOfMonth: number
  latestYear: string | null
  onAction: (action: MonthStripAction) => void
}) {
  const [drag, setDrag] = useState<{ anchor: number; current: number } | null>(null)
  const dragRef = useRef<{ anchor: number; current: number } | null>(null)
  const latestPropsRef = useRef({ windowMode, fromMonth, toMonth, onAction })

  useEffect(() => {
    latestPropsRef.current = { windowMode, fromMonth, toMonth, onAction }
  }, [fromMonth, onAction, toMonth, windowMode])

  const commitDrag = useCallback((anchor: number, current: number, shiftKey: boolean) => {
    const p = latestPropsRef.current
    const action = resolveMonthStripSelection({
      anchorMonth: anchor,
      endMonth: current,
      shiftKey,
      windowMode: p.windowMode,
      activeFromMonth: p.fromMonth,
      activeToMonth: p.toMonth,
    })
    p.onAction(action)
  }, [])

  const dragging = drag !== null

  useEffect(() => {
    if (!dragging) return undefined

    const handleMove = (ev: PointerEvent) => {
      const cur = dragRef.current
      if (!cur) return
      const el = document.elementFromPoint(ev.clientX, ev.clientY)
      const btn = el?.closest?.('[data-yoy-month]')
      const raw = btn?.getAttribute('data-yoy-month')
      if (!raw) return
      const m = Number(raw)
      if (m >= 1 && m <= 12 && m !== cur.current) {
        const next = { anchor: cur.anchor, current: m }
        dragRef.current = next
        setDrag(next)
      }
    }

    const handleUp = (ev: PointerEvent) => {
      const cur = dragRef.current
      dragRef.current = null
      setDrag(null)
      if (!cur) return
      commitDrag(cur.anchor, cur.current, ev.shiftKey)
    }

    const handleCancel = () => {
      dragRef.current = null
      setDrag(null)
    }

    window.addEventListener('pointermove', handleMove)
    window.addEventListener('pointerup', handleUp)
    window.addEventListener('pointercancel', handleCancel)
    return () => {
      window.removeEventListener('pointermove', handleMove)
      window.removeEventListener('pointerup', handleUp)
      window.removeEventListener('pointercancel', handleCancel)
    }
  }, [commitDrag, dragging])

  const previewLo = drag ? Math.min(drag.anchor, drag.current) : null
  const previewHi = drag ? Math.max(drag.anchor, drag.current) : null

  const quarterFrom = (quarter - 1) * 3 + 1
  const quarterTo = quarter * 3

  const isInSoftWindow = (m: number): boolean => {
    if (windowMode === 'quarter') return m >= quarterFrom && m <= quarterTo
    if (windowMode === 'ytd') return m <= asOfMonth
    return false
  }

  return (
    <div className="yoy-month-strip" role="group" aria-label="Швидкий вибір місяців">
      <span className="yoy-month-strip-label">Місяці:</span>
      <div className="yoy-month-groups">
        {QUARTER_GROUPS.map((group, qIdx) => (
          <div key={qIdx} className="yoy-month-q-group">
            {group.map((opt) => {
              const m = Number(opt.value)
              const isPreview = previewLo !== null && previewHi !== null && m >= previewLo && m <= previewHi
              const isSelected = !drag && windowMode === 'months' && m >= fromMonth && m <= toMonth
              const isRangeStart =
                (isPreview && m === previewLo && previewLo !== previewHi) ||
                (isSelected && m === fromMonth && fromMonth !== toMonth)
              const isRangeEnd =
                (isPreview && m === previewHi && previewLo !== previewHi) ||
                (isSelected && m === toMonth && fromMonth !== toMonth)
              const isRangeMid =
                (isPreview && previewLo !== null && previewHi !== null && m > previewLo && m < previewHi) ||
                (isSelected && m > fromMonth && m < toMonth)
              const isFuture = m > asOfMonth
              const softWindow = !drag && !isSelected && isInSoftWindow(m)

              const title = isFuture && latestYear
                ? `${opt.label} · у ${latestYear} ще не настав (покаже попередні роки). Потягніть або Shift+клік — діапазон`
                : `${opt.label} · клік — 1 місяць, потягніть або Shift+клік — діапазон`

              return (
                <button
                  key={opt.value}
                  type="button"
                  data-yoy-month={opt.value}
                  className="yoy-month-pill"
                  aria-label={opt.label}
                  aria-pressed={isSelected}
                  title={title}
                  data-active={isSelected || undefined}
                  data-preview={isPreview || undefined}
                  data-in-window={softWindow || undefined}
                  data-future={isFuture || undefined}
                  data-range-start={isRangeStart || undefined}
                  data-range-mid={isRangeMid || undefined}
                  data-range-end={isRangeEnd || undefined}
                  onPointerDown={(e) => {
                    if (e.button !== 0) return
                    e.preventDefault()
                    if (e.shiftKey) {
                      commitDrag(m, m, true)
                      return
                    }
                    const next = { anchor: m, current: m }
                    dragRef.current = next
                    setDrag(next)
                  }}
                  onPointerEnter={() => {
                    const cur = dragRef.current
                    if (!cur || cur.current === m) return
                    const next = { anchor: cur.anchor, current: m }
                    dragRef.current = next
                    setDrag(next)
                  }}
                  onClick={(e) => {
                    // Mouse/touch clicks commit on pointerup; handle keyboard activation here
                    if (e.detail !== 0) return
                    commitDrag(m, m, e.shiftKey)
                  }}
                >
                  {opt.short}
                </button>
              )
            })}
          </div>
        ))}
      </div>

      {previewLo !== null && previewHi !== null ? (
        <span className="yoy-month-strip-badge is-preview">
          {formatMonthRangeLabel(previewLo, previewHi)}
        </span>
      ) : windowMode === 'months' ? (
        <span className="yoy-month-strip-badge">
          <span>{formatMonthRangeLabel(fromMonth, toMonth)}</span>
          <button
            type="button"
            className="yoy-month-strip-clear"
            aria-label="Скинути вибір місяців"
            title="Повернути «Зіставні дати»"
            onClick={() => onAction({ kind: 'ytd' })}
          >
            <IconX size={11} stroke={2.2} aria-hidden="true" />
          </button>
        </span>
      ) : (
        <span className="yoy-month-strip-hint">Клік — місяць · потягніть — діапазон</span>
      )}
    </div>
  )
})
