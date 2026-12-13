import { memo, type ReactNode } from 'react'
import { Table, UnstyledButton } from '@mantine/core'
import { IconArrowsSort, IconChevronDown, IconChevronUp } from '@tabler/icons-react'
import { flexRender, type Header, type RowData } from '@tanstack/react-table'
import type { DataTableFeatures } from './dataTableFeatures'
import type { DataTableColumnMeta, DataTableLabels } from './types'

type DataTableHeaderCellProps<TData extends RowData> = {
  columnWidth?: number
  header: Header<DataTableFeatures, TData, unknown>
  isFillColumn: boolean
  labels: DataTableLabels
  selectControl?: ReactNode
  sorted: false | 'asc' | 'desc'
}

function DataTableHeaderCellInner<TData extends RowData>({ columnWidth, header, isFillColumn, labels, selectControl, sorted }: DataTableHeaderCellProps<TData>) {
  const meta = header.column.columnDef.meta as DataTableColumnMeta | undefined
  const align = meta?.align ?? 'left'
  const canSort = header.column.getCanSort()
  const willSortDesc = sorted === 'asc' || (sorted === false && Boolean(header.column.columnDef.sortDescFirst))
  const nextSortLabel = willSortDesc ? labels.sortDescending : labels.sortAscending
  const ariaSort = sorted === 'asc' ? 'ascending' : sorted === 'desc' ? 'descending' : canSort ? 'none' : undefined
  const content = selectControl ?? flexRender(header.column.columnDef.header, header.getContext())

  return (
    <Table.Th
      aria-sort={ariaSort}
      className={['data-table-th', meta?.select ? 'data-table-select-th' : '', meta?.className ?? ''].filter(Boolean).join(' ')}
      data-align={align}
      scope="col"
      style={{
        width: columnWidth,
        minWidth: columnWidth === undefined ? undefined : header.column.columnDef.minSize,
        maxWidth: columnWidth === undefined || isFillColumn ? undefined : header.column.columnDef.maxSize,
        textAlign: align,
      }}
    >
      {canSort ? (
        <UnstyledButton className="data-table-header-button" data-sortable="true" title={nextSortLabel} onClick={header.column.getToggleSortingHandler()}>
          <span className="data-table-header-label">{content}</span>
          <span className="data-table-sort-icon" data-sorted={sorted ? 'true' : 'false'} aria-hidden="true">
            {sorted === 'asc' ? <IconChevronUp size={14} stroke={2} /> : sorted === 'desc' ? <IconChevronDown size={14} stroke={2} /> : <IconArrowsSort size={13} stroke={1.8} />}
          </span>
        </UnstyledButton>
      ) : (
        <div className="data-table-header-static">{content}</div>
      )}
    </Table.Th>
  )
}

export const DataTableHeaderCell = memo(DataTableHeaderCellInner) as typeof DataTableHeaderCellInner
