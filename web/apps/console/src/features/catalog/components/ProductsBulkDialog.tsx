import { Alert, Button, Select, Stack, Text } from '@mantine/core'
import { IconAlertCircle } from '@tabler/icons-react'
import { useMemo, useState, type FormEvent } from 'react'
import { createSmartOptionsFilter, smartOptionsFilter } from '@/shared/lib/smartSelect'
import { AppModal, AppModalFooter } from '@/shared/ui/AppModal'
import { PRODUCT_AVAILABILITY_MODE_OPTIONS } from '../api/catalogApi'
import { ProductComplementsField, type LinkedProduct } from './ProductComplementsField'

export type BulkAction = 'category' | 'brand' | 'addLabel' | 'removeLabel' | 'availabilityMode' | 'addComplements'

export const NO_BRAND = '__none__'

type Option = { value: string; label: string }

type ProductsBulkDialogProps = {
  action: BulkAction | null
  productIds: string[]
  categories: Option[]
  categoryMeta?: ReadonlyMap<string, string | readonly string[]>
  brands: Option[]
  labels: Option[]
  busy: boolean
  error: string | null
  onSubmit: (action: BulkAction, value: string, complementIds?: string[]) => void
  onClose: () => void
}

const COPY: Record<BulkAction, { title: string; field: string; placeholder: string; submit: string; empty: string }> = {
  addComplements: { title: 'Додати супутні товари', field: '', placeholder: '', submit: 'Додати до вибраних карток', empty: '' },
  category: { title: 'Призначити категорію', field: 'Категорія', placeholder: 'Оберіть категорію', submit: 'Призначити категорію', empty: 'Категорій немає.' },
  brand: { title: 'Призначити бренд', field: 'Бренд', placeholder: 'Оберіть бренд', submit: 'Призначити бренд', empty: 'Довідник брендів порожній.' },
  addLabel: { title: 'Додати мітку', field: 'Мітка', placeholder: 'Оберіть мітку', submit: 'Додати мітку', empty: 'Ручних міток ще немає.' },
  removeLabel: { title: 'Зняти мітку', field: 'Мітка', placeholder: 'Оберіть мітку', submit: 'Зняти мітку', empty: 'Ручних міток ще немає.' },
  availabilityMode: { title: 'Режим наявності на сайті', field: 'Режим наявності', placeholder: 'Оберіть режим', submit: 'Застосувати режим', empty: 'Немає режимів.' },
}

export function ProductsBulkDialog({ action, productIds, categories, categoryMeta, brands, labels, busy, error, onSubmit, onClose }: ProductsBulkDialogProps) {
  const count = productIds.length
  const [complements, setComplements] = useState<LinkedProduct[]>([])
  const [value, setValue] = useState<string | null>(null)
  const [seenAction, setSeenAction] = useState(action)
  const categoryFilter = useMemo(
    () => (categoryMeta ? createSmartOptionsFilter(categoryMeta) : smartOptionsFilter),
    [categoryMeta],
  )

  if (seenAction !== action) {
    setSeenAction(action)
    setValue(null)
    setComplements([])
  }

  const copy = action ? COPY[action] : COPY.category
  const data = action === 'category'
    ? categories
    : action === 'brand'
      ? brands
      : action === 'availabilityMode'
        ? PRODUCT_AVAILABILITY_MODE_OPTIONS
        : labels

  function submit(event: FormEvent) {
    event.preventDefault()
    if (busy) return
    if (action === 'addComplements' && complements.length) onSubmit(action, '', complements.map((item) => item.id))
    else if (action && value) onSubmit(action, value)
  }

  return (
    <AppModal opened={action !== null} title={copy.title} closeOnClickOutside={!busy} closeOnEscape={!busy} withCloseButton={!busy} onClose={onClose}>
      <form noValidate onSubmit={submit} aria-label={copy.title}>
        <Stack gap="sm">
          <Text size="sm" className="catalog-bulk-select-hint">
            {action === 'addComplements'
              ? `Додаємо супутні товари до ${count} карток. Наявні зв’язки залишаться.`
              : action === 'category'
              ? `Вибрані товари (${count}) перейдуть у вибрану категорію.`
              : action === 'brand'
                ? `Вибрані товари (${count}) отримають вибраний бренд.`
                : action === 'availabilityMode'
                  ? `Для вибраних товарів (${count}) зміниться правило розрахунку статусу «У наявності» на вітрині.`
                  : action === 'addLabel'
                    ? `Вибрані товари (${count}) отримають вибрану мітку. Автоматичні мітки («Акція», «Новинка») ставляться самі, тому в списку їх немає.`
                    : `Мітка зникне з вибраних товарів, у яких вона є. Вибрано: ${count}.`}
          </Text>
          {action === 'addComplements' ? (
            <ProductComplementsField kind="bulk" exclude={productIds} value={complements} onChange={setComplements} disabled={busy} />
          ) : <Select
            label={copy.field}
            placeholder={copy.placeholder}
            data={data}
            value={value}
            searchable
            filter={action === 'category' ? categoryFilter : smartOptionsFilter}
            nothingFoundMessage={data.length ? 'Нічого не знайдено' : copy.empty}
            comboboxProps={{ withinPortal: true }}
            onChange={setValue}
            data-autofocus
          />}
          {error ? (
            <Alert color="red" variant="light" icon={<IconAlertCircle size={18} />} role="alert">
              {error}
            </Alert>
          ) : null}
        </Stack>
        <AppModalFooter>
          <Button variant="default" disabled={busy} onClick={onClose}>
            Скасувати
          </Button>
          <Button type="submit" loading={busy} disabled={action === 'addComplements' ? !complements.length : !value}>
            {copy.submit}
          </Button>
        </AppModalFooter>
      </form>
    </AppModal>
  )
}
