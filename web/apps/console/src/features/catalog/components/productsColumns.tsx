import { ProductMeta } from '@/shared/ui/ProductCode'
import { Tooltip } from '@mantine/core'
import { IconArrowUpRight } from '@tabler/icons-react'
import { Link, useLocation } from 'react-router-dom'
import { formatDateTime } from '@polivalko/shared/lib/format'
import { siteUrl } from '@/shared/lib/siteUrl'
import type { DataTableColumn } from '@/shared/ui/data-table/types'
import { Money } from '@/shared/ui/Money'
import { TableChip } from '@/shared/ui/TableChip'
import type { ProductRow } from '../api/catalogApi'
import { productHref, productName } from '../lib/productFilters'
import { LabelChip } from './LabelChip'
import { ProductThumb } from './ProductThumb'
import { StockText } from './StockText'

function ProductIdentity({ row }: { row: ProductRow }) {
  const { search } = useLocation()
  const name = productName(row)
  return (
    <div className="catalog-row-identity">
      <ProductThumb url={row.imageUrl} size={26} />
      <Link className="catalog-product-name" to={{ pathname: productHref(row.id), search }} state={{ fromProductList: true }} title={name}>{name}</Link>
    </div>
  )
}

function CategoryAndLabels({ row }: { row: ProductRow }) {
  return (
    <div className="catalog-row-category">
      <span>{row.categoryName}</span>
      {(!!row.labels?.length || !row.hasDescription) && (
        <span className="catalog-label-list">
          {row.labels?.map((label) => <LabelChip key={label.id} name={label.name} tone={label.tone} />)}
          {row.hasDescription ? null : <TableChip tone="warning" value="Без опису" />}
        </span>
      )}
    </div>
  )
}

function WarehouseCell({ row }: { row: ProductRow }) {
  if (!row.warehouseStoreTitle && row.warehouseStoreId == null) {
    return <span className="catalog-cell-empty">—</span>
  }
  const title = row.warehouseStoreTitle || 'Прив’язаний'
  return <TableChip tone="product" value={title} />
}

function LabelsCell({ row }: { row: ProductRow }) {
  const hasLabels = Boolean(row.labels?.length)
  const missingDesc = !row.hasDescription
  if (!hasLabels && !missingDesc) {
    return <span className="catalog-cell-empty">—</span>
  }
  return (
    <div className="catalog-row-labels catalog-label-list">
      {row.labels?.map((label) => <LabelChip key={label.id} name={label.name} tone={label.tone} />)}
      {missingDesc ? <TableChip tone="warning" value="Без опису" /> : null}
    </div>
  )
}

function SiteLink({ row }: { row: ProductRow }) {
  return (
    <a className="catalog-row-site" data-visible={row.isVisible} href={siteUrl(`/product/${row.slug}`)}
      target="_blank" rel="noopener" aria-label={`Відкрити «${productName(row)}» на сайті (${row.isVisible ? 'показується' : 'прихований'})`}>
      {row.isVisible ? 'Показується' : 'Прихований'} <IconArrowUpRight size={14} aria-hidden="true" />
    </a>
  )
}

function EditedStatus({ row, showDate = false }: { row: ProductRow; showDate?: boolean }) {
  if (row.editedAt) {
    const label = row.editedBy
      ? `Відредагував(ла): ${row.editedBy} · ${formatDateTime(row.editedAt)}`
      : `Відредаговано ${formatDateTime(row.editedAt)}`
    return (
      <Tooltip label={label} openDelay={200}>
        <div className="catalog-row-edited">
          <TableChip tone="success" dot value="Відредаговано" />
          {showDate ? (
            <time className="catalog-row-date" dateTime={row.editedAt}>{formatDateTime(row.editedAt)}</time>
          ) : null}
        </div>
      </Tooltip>
    )
  }
  return (
    <Tooltip label={`Ще не редагувався вручну · оновлено системою ${formatDateTime(row.updatedAt)}`} openDelay={200}>
      <div className="catalog-row-edited">
        <TableChip tone="neutral" value="Не редагувався" />
      </div>
    </Tooltip>
  )
}

function EditedDateCell({ row }: { row: ProductRow }) {
  if (!row.editedAt) {
    return <span className="catalog-cell-empty">—</span>
  }
  const timeEl = <time className="catalog-row-date" dateTime={row.editedAt}>{formatDateTime(row.editedAt)}</time>
  if (!row.editedBy) return timeEl
  return (
    <Tooltip label={`Відредагував(ла): ${row.editedBy}`} openDelay={200}>
      {timeEl}
    </Tooltip>
  )
}

const codeColumn: DataTableColumn<ProductRow> = {
  id: 'code',
  header: 'Код',
  width: 84,
  enableSorting: true,
  className: 'catalog-sku-column',
  cell: (row) => <span className="catalog-row-sku">{row.internalCode ?? '—'}</span>,
}

const skuColumn: DataTableColumn<ProductRow> = {
  id: 'sku',
  header: 'Артикул',
  width: 92,
  enableSorting: true,
  className: 'catalog-sku-column',
  cell: (row) => <span className="catalog-row-sku">{row.supplierSku ?? '—'}</span>,
}

export const productsColumns: DataTableColumn<ProductRow>[] = [
  codeColumn,
  skuColumn,
  { id: 'name', header: 'Товар', width: 228, fill: true, enableSorting: true, cell: (row) => <ProductIdentity row={row} /> },
  { id: 'edited', header: 'Редагування', width: 138, enableSorting: true, sortDescFirst: true, cell: (row) => <EditedStatus row={row} /> },
  { id: 'editedAt', header: 'Дата', width: 152, cell: (row) => <EditedDateCell row={row} /> },
  { id: 'price', header: 'Ціна', width: 104, align: 'right', numeric: true, enableSorting: true, sortDescFirst: true, className: 'catalog-cell-strong', cell: (row) => <Money value={row.price} /> },
  {
    id: 'stock',
    header: 'Залишок',
    width: 96,
    align: 'right',
    numeric: true,
    enableSorting: true,
    sortDescFirst: true,
    className: 'catalog-cell-strong',
    cell: (row) => (
      <StockText
        stock={row.stock}
        reserved={row.reservedQuantity}
        available={row.availableQuantity}
      />
    ),
  },
  { id: 'warehouse', header: 'Склад', width: 140, cell: (row) => <WarehouseCell row={row} /> },
  {
    id: 'category',
    header: 'Категорія',
    width: 180,
    enableSorting: true,
    cell: (row) => <span className="catalog-row-category-name" title={row.categoryName}>{row.categoryName}</span>,
  },
  { id: 'labels', header: 'Мітки', width: 128, cell: (row) => <LabelsCell row={row} /> },
  { id: 'visible', header: 'На сайті', width: 124, enableSorting: true, sortDescFirst: true, cell: (row) => <SiteLink row={row} /> },
]

export const mobileProductsColumns: DataTableColumn<ProductRow>[] = [
  {
    id: 'product', header: 'Товар', width: 146, fill: true,
    cell: (row) => (
      <div className="catalog-row-mobile">
        <ProductIdentity row={row} />
        <ProductMeta code={row.internalCode} sku={row.supplierSku} />
        <CategoryAndLabels row={row} />
        <dl className="catalog-row-figures">
          <div><dt>Ціна</dt><dd><Money value={row.price} /></dd></div>
          <div><dt>Залишок</dt><dd><StockText stock={row.stock} reserved={row.reservedQuantity} available={row.availableQuantity} warehouseStoreTitle={row.warehouseStoreTitle} warehouseLinked={row.warehouseStoreId != null} /></dd></div>
        </dl>
        <div className="catalog-row-foot"><EditedStatus row={row} showDate /><SiteLink row={row} /></div>
      </div>
    ),
  },
]
