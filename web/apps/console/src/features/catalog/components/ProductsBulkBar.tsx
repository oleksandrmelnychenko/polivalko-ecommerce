import { Button } from '@mantine/core'
import { IconArchive, IconTrash, IconCategory, IconCheck, IconEditOff, IconEye, IconEyeOff, IconPrinter, IconTag, IconTagOff, IconTrademark, IconTruckDelivery, IconX } from '@tabler/icons-react'
import { ListPageFooter } from '@/shared/ui/ListPage'
import type { BulkAction } from './ProductsBulkDialog'
import './catalog.css'

export type BulkQuickAction = 'show' | 'hide' | 'markEdited' | 'clearEdited'

type ProductsBulkBarProps = {
  count: number
  pending: BulkQuickAction | null
  canEdit: boolean
  canDelete: boolean
  onRemove: (action: 'archive' | 'delete') => void
  canBrand: boolean
  canLabels: boolean
  onPrintLabels: () => void
  onVisible: (visible: boolean) => void
  onEdited: (edited: boolean) => void
  onAction: (action: BulkAction) => void
  onClear: () => void
}

export function ProductsBulkBar({
  count,
  pending,
  canEdit,
  canDelete,
  onRemove,
  canBrand,
  canLabels,
  onPrintLabels,
  onVisible,
  onEdited,
  onAction,
  onClear,
}: ProductsBulkBarProps) {
  const busy = pending !== null
  return (
    <ListPageFooter>
      <div className="catalog-bulk-bar" role="region" aria-label="Дії з вибраними товарами">
        <span className="catalog-bulk-count">
          <b>{count}</b> вибрано
        </span>
        <Button size="sm" variant={canEdit ? 'default' : 'filled'} leftSection={<IconPrinter size={16} stroke={1.8} />} disabled={busy} onClick={onPrintLabels}>
          Друк цінників
        </Button>
        {canEdit ? (
          <>
            <Button size="sm" leftSection={<IconEye size={16} stroke={1.8} />} disabled={busy && pending !== 'show'} loading={pending === 'show'} onClick={() => onVisible(true)}>
              Показати на сайті
            </Button>
            <Button
              size="sm"
              variant="default"
              leftSection={<IconEyeOff size={16} stroke={1.8} />}
              disabled={busy && pending !== 'hide'}
              loading={pending === 'hide'}
              onClick={() => onVisible(false)}
            >
              Приховати
            </Button>
            <Button
              size="sm"
              variant="default"
              leftSection={<IconCheck size={16} stroke={1.8} />}
              disabled={busy && pending !== 'markEdited'}
              loading={pending === 'markEdited'}
              onClick={() => onEdited(true)}
            >
              Позначити відредагованими
            </Button>
            <Button
              size="sm"
              variant="default"
              leftSection={<IconEditOff size={16} stroke={1.8} />}
              disabled={busy && pending !== 'clearEdited'}
              loading={pending === 'clearEdited'}
              onClick={() => onEdited(false)}
            >
              Зняти позначку
            </Button>
            <Button size="sm" variant="default" leftSection={<IconTruckDelivery size={16} stroke={1.8} />} disabled={busy} onClick={() => onAction('availabilityMode')}>
              Режим наявності
            </Button>
            <Button size="sm" variant="default" leftSection={<IconCategory size={16} stroke={1.8} />} disabled={busy} onClick={() => onAction('category')}>
              Призначити категорію
            </Button>
            {canBrand ? (
              <Button size="sm" variant="default" leftSection={<IconTrademark size={16} stroke={1.8} />} disabled={busy} onClick={() => onAction('brand')}>
                Призначити бренд
              </Button>
            ) : null}
            {canLabels ? (
              <>
                <Button size="sm" variant="default" leftSection={<IconTag size={16} stroke={1.8} />} disabled={busy} onClick={() => onAction('addLabel')}>
                  Додати мітку
                </Button>
                <Button size="sm" variant="default" leftSection={<IconTagOff size={16} stroke={1.8} />} disabled={busy} onClick={() => onAction('removeLabel')}>
                  Зняти мітку
                </Button>
              </>
            ) : null}
          </>
        ) : null}
        {canEdit ? (
          <Button size="sm" variant="default" leftSection={<IconArchive size={16} />} disabled={busy} onClick={() => onRemove('archive')}>
            В архів
          </Button>
        ) : null}
        {canDelete ? (
          <Button size="sm" variant="light" color="red" leftSection={<IconTrash size={16} />} disabled={busy} onClick={() => onRemove('delete')}>
            Видалити назавжди
          </Button>
        ) : null}
        <Button size="sm" variant="subtle" color="gray" leftSection={<IconX size={15} />} disabled={busy} onClick={onClear}>
          Зняти вибір
        </Button>
      </div>
    </ListPageFooter>
  )
}
