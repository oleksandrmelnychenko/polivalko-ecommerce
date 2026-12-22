import { IconHistory, IconCopy, IconGitMerge, IconArchive, IconCategory, IconCheck, IconEditOff, IconEye, IconEyeOff, IconLink, IconPrinter, IconTag, IconTagOff, IconTrademark, IconTrash, IconTruckDelivery, IconX } from '@tabler/icons-react'
import { useEffect, useLayoutEffect, useRef, useState } from 'react'
import { createPortal } from 'react-dom'
import type { BulkAction } from './ProductsBulkDialog'
import './catalog.css'

export type BulkQuickAction = 'show' | 'hide' | 'copy' | 'markEdited' | 'clearEdited'

type ProductsBulkMenuProps = {
  position: { x: number; y: number }
  count: number
  pending: BulkQuickAction | null
  canEdit: boolean
  canDelete: boolean
  onCopy: () => void
  onHistory?: () => void
  onMerge?: () => void
  onRemove: (action: 'archive' | 'delete') => void
  canBrand: boolean
  canLabels: boolean
  onPrintLabels: () => void
  onVisible: (visible: boolean) => void
  onEdited: (edited: boolean) => void
  onAction: (action: BulkAction) => void
  onClear: () => void
  onClose: () => void
}

export function ProductsBulkMenu({
  position,
  count,
  pending,
  canEdit,
  canDelete,
  onCopy,
  onHistory,
  onMerge,
  onRemove,
  canBrand,
  canLabels,
  onPrintLabels,
  onVisible,
  onEdited,
  onAction,
  onClear,
  onClose,
}: ProductsBulkMenuProps) {
  const menuRef = useRef<HTMLDivElement | null>(null)
  const [coords, setCoords] = useState(position)
  const busy = pending !== null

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

  function run(fn: () => void) {
    onClose()
    fn()
  }

  return createPortal(
    <div
      ref={menuRef}
      className="catalog-context-menu"
      role="menu"
      aria-label="Дії з вибраними товарами"
      style={{ left: coords.x, top: coords.y }}
      onContextMenu={(e) => e.preventDefault()}
    >
      <div className="catalog-context-header">
        <span>Вибрано: <b>{count}</b></span>
      </div>

      {onHistory && (
        <button type="button" role="menuitem" className="catalog-context-item" disabled={busy} onClick={() => run(onHistory)}>
          <IconHistory size={15} stroke={1.8} />
          <span>Історія товару</span>
        </button>
      )}

      <button type="button" role="menuitem" className="catalog-context-item" disabled={busy} onClick={() => run(onPrintLabels)}>
        <IconPrinter size={15} stroke={1.8} />
        <span>Друк цінників</span>
      </button>

      {canEdit && count === 1 && (
        <button type="button" role="menuitem" className="catalog-context-item" disabled={busy} onClick={() => run(onCopy)}>
          <IconCopy size={15} stroke={1.8} />
          <span>Копіювати</span>
        </button>
      )}

      {canEdit ? (
        <>
          <div className="catalog-context-divider" />
          <button type="button" role="menuitem" className="catalog-context-item" disabled={busy} onClick={() => run(() => onVisible(true))}>
            <IconEye size={15} stroke={1.8} />
            <span>Показати на сайті</span>
          </button>
          <button type="button" role="menuitem" className="catalog-context-item" disabled={busy} onClick={() => run(() => onVisible(false))}>
            <IconEyeOff size={15} stroke={1.8} />
            <span>Приховати</span>
          </button>
          <button type="button" role="menuitem" className="catalog-context-item" disabled={busy} onClick={() => run(() => onEdited(true))}>
            <IconCheck size={15} stroke={1.8} />
            <span>Позначити відредагованими</span>
          </button>
          <button type="button" role="menuitem" className="catalog-context-item" disabled={busy} onClick={() => run(() => onEdited(false))}>
            <IconEditOff size={15} stroke={1.8} />
            <span>Зняти позначку</span>
          </button>
          <div className="catalog-context-divider" />
          <button type="button" role="menuitem" className="catalog-context-item" disabled={busy} onClick={() => run(() => onAction('availabilityMode'))}>
            <IconTruckDelivery size={15} stroke={1.8} />
            <span>Режим наявності</span>
          </button>
          <button type="button" role="menuitem" className="catalog-context-item" disabled={busy} onClick={() => run(() => onAction('addComplements'))}>
            <IconLink size={15} stroke={1.8} />
            <span>Додати супутні товари</span>
          </button>
          <button type="button" role="menuitem" className="catalog-context-item" disabled={busy} onClick={() => run(() => onAction('category'))}>
            <IconCategory size={15} stroke={1.8} />
            <span>Призначити категорію</span>
          </button>
          {canBrand ? (
            <button type="button" role="menuitem" className="catalog-context-item" disabled={busy} onClick={() => run(() => onAction('brand'))}>
              <IconTrademark size={15} stroke={1.8} />
              <span>Призначити бренд</span>
            </button>
          ) : null}
          {canLabels ? (
            <>
              <button type="button" role="menuitem" className="catalog-context-item" disabled={busy} onClick={() => run(() => onAction('addLabel'))}>
                <IconTag size={15} stroke={1.8} />
                <span>Додати мітку</span>
              </button>
              <button type="button" role="menuitem" className="catalog-context-item" disabled={busy} onClick={() => run(() => onAction('removeLabel'))}>
                <IconTagOff size={15} stroke={1.8} />
                <span>Зняти мітку</span>
              </button>
            </>
          ) : null}
        </>
      ) : null}

      {count === 2 && canEdit && canDelete && onMerge && (
        <button type="button" role="menuitem" className="catalog-context-item" disabled={busy} onClick={() => run(onMerge)}>
          <IconGitMerge size={15} stroke={1.8} />
          <span>Об’єднати дублікати</span>
        </button>
      )}
      {canEdit || canDelete ? <div className="catalog-context-divider" /> : null}
      {canEdit ? (
        <button type="button" role="menuitem" className="catalog-context-item" disabled={busy} onClick={() => run(() => onRemove('archive'))}>
          <IconArchive size={15} stroke={1.8} />
          <span>В архів</span>
        </button>
      ) : null}
      {canDelete ? (
        <button type="button" role="menuitem" className="catalog-context-item is-danger" disabled={busy} onClick={() => run(() => onRemove('delete'))}>
          <IconTrash size={15} stroke={1.8} />
          <span>Видалити назавжди</span>
        </button>
      ) : null}

      <div className="catalog-context-divider" />
      <button type="button" role="menuitem" className="catalog-context-item is-muted" disabled={busy} onClick={() => run(onClear)}>
        <IconX size={15} stroke={1.8} />
        <span>Зняти вибір</span>
      </button>
    </div>,
    document.body,
  )
}
