import { Select } from '@mantine/core'
import { useSearchParams } from 'react-router-dom'
import { readBusiness } from '@/shared/api/readBusiness'
import { useApiQuery } from '@/shared/api/useApiQuery'
import './supplier-filter.css'

type Option = { value: string; label: string; aliases?: string[] }

export function SupplierFilter({ through, onChange, compact = false, withinPortal = true }: {
  through?: string
  onChange?: (supplier: string) => void
  compact?: boolean
  withinPortal?: boolean
}) {
  const [params, setParams] = useSearchParams()
  const supplier = params.get('supplier') ?? ''
  const query = new URLSearchParams({ analysis: 'suppliers' })
  if (through) query.set('to', through)
  const options = useApiQuery('report-suppliers:' + query,
    signal => readBusiness<Option[]>('documents', query.toString(), signal),
    { staleTime: 300_000 })

  function change(value: string | null) {
    if (onChange) return onChange(value ?? '')
    setParams(current => {
      const next = new URLSearchParams(current)
      if (value) next.set('supplier', value)
      else next.delete('supplier')
      for (const key of ['page', 'partnerPage', 'product']) next.delete(key)
      return next
    }, { replace: true, preventScrollReset: true })
  }

  const failed = options.status === 'error' || options.status === 'forbidden'
  const data = options.data ?? []
  const selected = data.find(item => item.value === supplier || item.aliases?.includes(supplier))
  const unavailable = supplier && !selected
  return (
    <div className="supplier-filter">
      <Select
        label={compact ? undefined : 'Постачальник'}
        aria-label="Постачальник"
        title={supplier === '__none__' ? 'Товари без визначеного постачальника на кінець періоду та позиції без збігу з каталогом' : selected?.label ?? 'За останнім надходженням товару на кінець періоду'}
        size="sm"
        radius="xl"
        placeholder={options.isLoading ? 'Завантаження…' : compact ? 'Усі постачальники' : 'Усі'}
        searchable clearable
        clearButtonProps={{ 'aria-label': 'Скинути постачальника', 'aria-hidden': false, tabIndex: 0 }}
        value={selected?.value ?? (supplier || null)}
        data={unavailable ? [{ value: supplier, label: options.isLoading ? 'Завантаження…' : failed ? 'Список недоступний' : 'Немає надходжень за вибором' }, ...data] : data}
        nothingFoundMessage="Постачальників не знайдено"
        comboboxProps={{ withinPortal }}
        onChange={change}
      />
      {failed && <button type="button" onClick={options.reload}>Повторити завантаження постачальників</button>}
    </div>
  )
}
