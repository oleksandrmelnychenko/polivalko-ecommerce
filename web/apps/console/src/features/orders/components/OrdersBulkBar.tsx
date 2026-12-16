import { IconCheck, IconX } from '@tabler/icons-react'
import { useEffect, useLayoutEffect, useRef, useState } from 'react'
import { createPortal } from 'react-dom'
import type { OrderStatus } from '@polivalko/shared/api/types'
import { orderStatusLabel } from '@polivalko/shared/lib/labels'

const MANUAL_TARGETS: OrderStatus[] = ['confirmed', 'awaitingPayment', 'shipped', 'readyForPickup', 'completed', 'cancelled']

type OrdersBulkMenuProps = {
  position: { x: number; y: number }
  count: number
  busy: boolean
  onSelectStatus: (status: OrderStatus) => void
  onClear: () => void
  onClose: () => void
}

export function OrdersBulkMenu({ position, count, busy, onSelectStatus, onClear, onClose }: OrdersBulkMenuProps) {
  const menuRef = useRef<HTMLDivElement | null>(null)
  const [coords, setCoords] = useState(position)

  useLayoutEffect(() => {
    const el = menuRef.current
    if (!el) return
    const rect = el.getBoundingClientRect()
    const pad = 8
    const x = Math.max(pad, Math.min(position.x, window.innerWidth - rect.width - pad))
    const y = Math.max(pad, Math.min(position.y, window.innerHeight - rect.height - pad))
    setCoords({ x, y })
  }, [position])

  useEffect(() => {
    function handlePointerDown(e: MouseEvent) {
      if (menuRef.current && !menuRef.current.contains(e.target as Node)) onClose()
    }
    function handleKeyDown(e: KeyboardEvent) {
      if (e.key === 'Escape') onClose()
    }
    window.addEventListener('mousedown', handlePointerDown)
    window.addEventListener('keydown', handleKeyDown)
    window.addEventListener('resize', onClose)
    return () => {
      window.removeEventListener('mousedown', handlePointerDown)
      window.removeEventListener('keydown', handleKeyDown)
      window.removeEventListener('resize', onClose)
    }
  }, [onClose])

  return createPortal(
    <div
      ref={menuRef}
      className="app-context-menu"
      role="menu"
      aria-label="Дії з вибраними замовленнями"
      style={{ left: coords.x, top: coords.y }}
      onContextMenu={(e) => e.preventDefault()}
    >
      <div className="app-context-header">
        <span>Вибрано: <b>{count}</b> · Змінити статус на:</span>
      </div>
      {MANUAL_TARGETS.map((status) => (
        <button
          key={status}
          type="button"
          role="menuitem"
          className={`app-context-item${status === 'cancelled' ? ' is-danger' : ''}`}
          disabled={busy}
          onClick={() => {
            onClose()
            onSelectStatus(status)
          }}
        >
          <IconCheck size={14} stroke={1.8} />
          <span>{orderStatusLabel[status]}</span>
        </button>
      ))}
      <div className="app-context-divider" />
      <button
        type="button"
        role="menuitem"
        className="app-context-item is-muted"
        disabled={busy}
        onClick={() => {
          onClose()
          onClear()
        }}
      >
        <IconX size={15} stroke={1.8} />
        <span>Зняти вибір</span>
      </button>
    </div>,
    document.body,
  )
}
