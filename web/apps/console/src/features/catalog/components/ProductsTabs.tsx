import { IconCalendarPlus, IconChecklist, IconEditOff, IconEyeOff, IconPackage, IconPackageOff } from '@tabler/icons-react'
import { ScreenTabs, type ScreenTab } from '@/shared/ui/ScreenTabs'
import type { ProductCounts } from '../api/catalogApi'
import { NEW_PRODUCT_DAYS, type ProductsTab } from '../lib/productFilters'

type ProductsTabsProps = {
  value: ProductsTab
  counts?: ProductCounts
  onChange: (tab: ProductsTab) => void
}

export function ProductsTabs({ value, counts, onChange }: ProductsTabsProps) {
  const tabs: ScreenTab<ProductsTab>[] = selections.map(({ value, label, icon: Icon, key }) => ({
    value,
    label: (
      <span className="products-tab-label">
        <Icon size={15} stroke={1.7} aria-hidden="true" />
        <span>{label}</span>
      </span>
    ),
    count: counts?.[key] ?? null,
  }))
  return <ScreenTabs<ProductsTab> label="Вибірка товарів" variant="pills" wrap tabs={tabs} value={value} onChange={onChange} />
}

const selections = [
  { value: 'all', label: 'Усі', icon: IconPackage, key: 'all' },
  { value: 'not_edited', label: 'Не редагувались', icon: IconEditOff, key: 'notEdited' },
  { value: 'fill', label: 'Потребують наповнення', icon: IconChecklist, key: 'needsFilling' },
  { value: 'new', label: `Нові за ${NEW_PRODUCT_DAYS} днів`, icon: IconCalendarPlus, key: 'recent30' },
  { value: 'hidden', label: 'Приховані із залишком', icon: IconEyeOff, key: 'hiddenWithStock' },
  { value: 'out', label: 'Немає в наявності', icon: IconPackageOff, key: 'outOfStock' },
] as const
