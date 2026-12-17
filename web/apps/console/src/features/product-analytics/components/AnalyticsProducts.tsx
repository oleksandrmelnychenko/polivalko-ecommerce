import { ProductCode } from '@/shared/ui/ProductCode'
import { CloseButton, Group, Select, TextInput } from '@mantine/core'
import { IconArrowDown, IconArrowsSort, IconArrowUp, IconSearch } from '@tabler/icons-react'
import type { FormEvent } from 'react'
import { smartOptionsFilter } from '@/shared/lib/smartSelect'
import { useDebouncedSearch } from '@/shared/lib/useDebouncedSearch'
import { Paginator } from '@/shared/ui/paginator/Paginator'
import { TableChip } from '@/shared/ui/TableChip'
import type { ProductAnalytics, ProductAnalyticsSort } from '../api/productAnalyticsApi'
import { dateLabel, formatAmount, formatChange, formatDays, formatPrice, formatUnits } from '../lib/format'
import { AnalyticsCard } from './AnalyticsCard'

const SORT_OPTIONS: { value: ProductAnalyticsSort; label: string }[] = [
  { value: 'net_desc', label: 'Чистий обсяг продажів: більше спочатку' },
  { value: 'net_asc', label: 'Чистий обсяг продажів: менше спочатку' },
  { value: 'units_desc', label: 'Продано: більше спочатку' },
  { value: 'units_asc', label: 'Продано: менше спочатку' },
  { value: 'trend_desc', label: 'Зміна попиту: зростання спочатку' },
  { value: 'name_asc', label: 'Назва: А → Я' },
  { value: 'name_desc', label: 'Назва: Я → А' },
  { value: 'sku_asc', label: 'Артикул: А → Я' },
  { value: 'sku_desc', label: 'Артикул: Я → А' },
  { value: 'stock_desc', label: 'Залишок: більше спочатку' },
  { value: 'stock_asc', label: 'Залишок: менше спочатку' },
  { value: 'cover_asc', label: 'Запас (дні): менше спочатку' },
  { value: 'cover_desc', label: 'Запас (дні): більше спочатку' },
]

type Props = {
  products: ProductAnalytics['products']
  search: string
  sort: ProductAnalyticsSort
  productKey: string | undefined
  returnsAvailable: boolean
  isFetching: boolean
  onSearch: (value: string) => void
  onSortChange: (sort: ProductAnalyticsSort) => void
  onPageChange: (page: number) => void
  onSelect: (key: string) => void
}

export function AnalyticsProducts({ products, search, sort, productKey, returnsAvailable, isFetching, onSearch, onSortChange, onPageChange, onSelect }: Props) {
  const debounced = useDebouncedSearch(search, onSearch, 300)

  function handleSortClick(asc: ProductAnalyticsSort, desc: ProductAnalyticsSort, defaultDir: 'asc' | 'desc' = 'desc') {
    debounced.flush()
    if (sort === desc) onSortChange(asc)
    else if (sort === asc) onSortChange(desc)
    else onSortChange(defaultDir === 'desc' ? desc : asc)
  }

  function renderSortButton(label: string, asc: ProductAnalyticsSort, desc: ProductAnalyticsSort, defaultDir: 'asc' | 'desc' = 'desc') {
    const isAsc = sort === asc
    const isDesc = sort === desc
    const Icon = isAsc ? IconArrowUp : isDesc ? IconArrowDown : IconArrowsSort
    return (
      <button
        type="button"
        className="ba-sort-btn"
        onClick={() => handleSortClick(asc, desc, defaultDir)}
        aria-label={`Сортувати за полем «${label}»`}
      >
        <span>{label}</span>
        <Icon size={14} stroke={1.8} aria-hidden="true" style={{ opacity: isAsc || isDesc ? 1 : 0.45 }} />
      </button>
    )
  }

  const paginator =
    products.total > products.pageSize ? (
      <Paginator
        page={products.page}
        pageSize={products.pageSize}
        totalPages={Math.ceil(products.total / products.pageSize)}
        isLoading={isFetching}
        onPageChange={onPageChange}
      />
    ) : null

  return (
    <AnalyticsCard
      id="analytics-products"
      title="Товари за чистим обсягом продажів"
      description={`Товарів у списку: ${formatAmount(products.total)}. Виберіть товар, щоб відкрити його звіт.`}
      actions={
        <Group gap="xs" wrap="wrap">
          <ProductSearch
            value={debounced.text}
            onChange={debounced.changeText}
            onClear={debounced.clear}
            onFlush={debounced.flush}
          />
          <Select
            size="sm"
            aria-label="Сортування товарів"
            allowDeselect={false}
            searchable
            filter={smartOptionsFilter}
            value={sort}
            data={SORT_OPTIONS}
            onChange={(value) => {
              debounced.flush()
              if (value) onSortChange(value as ProductAnalyticsSort)
            }}
            style={{ width: 220 }}
          />
          {paginator}
        </Group>
      }
    >
      {products.items.length > 0 ? (
        <div className="pa-table-scroll" tabIndex={0} role="region" aria-label="Товари за чистим обсягом продажів">
          <table className="pa-table pa-products-table">
            <thead>
              <tr>
                <th scope="col" aria-sort={sort === 'name_asc' ? 'ascending' : sort === 'name_desc' ? 'descending' : 'none'}>
                  {renderSortButton('Товар', 'name_asc', 'name_desc', 'asc')}
                </th>
                <th scope="col" aria-sort={sort === 'sku_asc' ? 'ascending' : sort === 'sku_desc' ? 'descending' : 'none'}>
                  {renderSortButton('Артикул', 'sku_asc', 'sku_desc', 'asc')}
                </th>
                <th scope="col" aria-sort={sort === 'units_asc' ? 'ascending' : sort === 'units_desc' ? 'descending' : 'none'}>
                  {renderSortButton('Продано, од.', 'units_asc', 'units_desc', 'desc')}
                </th>
                <th scope="col" aria-sort={sort === 'net_asc' ? 'ascending' : sort === 'net_desc' ? 'descending' : 'none'}>
                  {renderSortButton(returnsAvailable ? 'Чистий обсяг продажів' : 'Оборот', 'net_asc', 'net_desc', 'desc')}
                </th>
                <th scope="col" title="Зміна кількості продажів проти попереднього періоду" aria-sort={sort === 'trend_desc' ? 'descending' : 'none'}>
                  <button
                    type="button"
                    className="ba-sort-btn"
                    onClick={() => { debounced.flush(); onSortChange('trend_desc') }}
                    aria-label="Сортувати за зміною попиту"
                  >
                    <span>Зміна попиту</span>
                    {sort === 'trend_desc' ? <IconArrowDown size={14} stroke={1.8} aria-hidden="true" /> : <IconArrowsSort size={14} stroke={1.8} aria-hidden="true" style={{ opacity: 0.45 }} />}
                  </button>
                </th>
                <th scope="col" title="Частка товару в обороті: A — основні продажі (до 80%), B — середній внесок, C — найменша частка">Внесок (A/B/C)</th>
                <th scope="col" aria-sort={sort === 'stock_asc' ? 'ascending' : sort === 'stock_desc' ? 'descending' : 'none'}>
                  {renderSortButton('Залишок на сайті', 'stock_asc', 'stock_desc', 'desc')}
                </th>
                <th scope="col" aria-sort={sort === 'cover_asc' ? 'ascending' : sort === 'cover_desc' ? 'descending' : 'none'}>
                  {renderSortButton('Запас, дн.', 'cover_asc', 'cover_desc', 'asc')}
                </th>
                <th scope="col">Останній продаж</th>
              </tr>
            </thead>
            <tbody>
              {products.items.map((row) => (
                <tr
                  key={row.productKey}
                  className="app-row-clickable"
                  data-selected={row.productKey === productKey || undefined}
                  onClick={(event) => {
                    if (event.target instanceof HTMLElement && event.target.closest('a, button, input')) return
                    onSelect(row.productKey)
                  }}
                >
                  <th scope="row">
                    <button type="button" className="pa-product-link" onClick={() => onSelect(row.productKey)} aria-current={row.productKey === productKey || undefined}>
                      <strong>{row.name}</strong>
                    </button>
                  </th>
                  <td className="pa-sku-cell"><ProductCode id={row.catalogProductId} />{row.sku || '—'}</td>
                  <td className="app-number">{formatUnits(row.soldUnits)}</td>
                  <td className="app-money">{formatPrice(row.netRevenue)}</td>
                  <td><DemandChange current={row.soldUnits} previous={row.previousSoldUnits} /></td>
                  <td>{row.abcClass ? <TableChip value={row.abcClass} tone={row.abcClass === 'A' ? 'success' : 'neutral'} title={row.abcClass === 'A' ? 'Група A — основні продажі (до 80% обороту)' : row.abcClass === 'B' ? 'Група B — середній внесок (наступні 15% обороту)' : 'Група C — найменша частка (останні 5% обороту)'} /> : '—'}</td>
                  <td className="app-number">{row.stock == null ? '—' : formatUnits(row.stock)}</td>
                  <td className="app-number">{row.stockDays == null ? '—' : formatDays(row.stockDays)}</td>
                  <td>{row.lastSaleDay ? dateLabel(row.lastSaleDay) : '—'}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      ) : (
        <p className="pa-empty">{search ? 'За цим пошуком товарів немає.' : 'За цей період товарів із продажами немає.'}</p>
      )}
      {paginator ? <div className="app-table-bottom-pager">{paginator}</div> : null}
    </AnalyticsCard>
  )
}

function ProductSearch({ value, onChange, onClear, onFlush }: { value: string; onChange: (value: string) => void; onClear: () => void; onFlush: () => void }) {
  function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    onFlush()
  }

  return (
    <form className="pa-search" onSubmit={submit} role="search" aria-label="Пошук товарів">
      <TextInput
        aria-label="Назва або артикул"
        placeholder="Назва або артикул…"
        leftSection={<IconSearch size={16} stroke={1.7} />}
        rightSection={value ? <CloseButton aria-label="Очистити пошук" onClick={onClear} /> : null}
        rightSectionPointerEvents={value ? 'all' : 'none'}
        maxLength={120}
        value={value}
        onChange={(event) => onChange(event.currentTarget.value)}
      />
    </form>
  )
}

export function DemandChange({ current, previous }: { current: number; previous?: number | null }) {
  if (previous == null || previous <= 0) return <span className="pa-muted">—</span>
  const change = (current - previous) / previous
  const tone = change === 0 ? 'flat' : change > 0 ? 'up' : 'down'
  return <span className="pa-change" data-change={tone}>{formatChange(change)}</span>
}
