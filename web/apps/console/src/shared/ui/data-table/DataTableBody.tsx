import { memo, useCallback, useLayoutEffect, useRef, type CSSProperties } from 'react'
import { Checkbox, Table } from '@mantine/core'
import { flexRender, type Cell, type Column, type Row, type RowData, type Table as TableInstance } from '@tanstack/react-table'
import type { DataTableFeatures } from './dataTableFeatures'
import { hasTextSelectionWithin, isInteractiveTarget } from './dataTableRowInteraction'
import type { DataTableColumnMeta, DataTableSelection } from './types'

const SKELETON_ROW_COUNT = 10
const SKELETON_LINE_WIDTHS = ['78%', '62%', '46%', '70%', '54%', '84%', '58%', '38%'] as const

type DataTableBodyProps<TData extends RowData> = {
  columnWidths?: ReadonlyMap<string, number>
  fillerColumnWidth: number
  fillColumnId?: string
  isLoading: boolean
  selectionDisabled: boolean
  selection?: DataTableSelection
  selectRowLabel: string
  table: TableInstance<DataTableFeatures, TData>
  onRowClick?: (row: TData) => void
  rowClassName?: (row: TData) => string | undefined
}

type DataTableBodyRowProps<TData extends RowData> = {
  columnWidths?: ReadonlyMap<string, number>
  fillerColumnWidth: number
  fillColumnId?: string
  selectLabel: string
  toggleRow: (id: string) => void
  isSelected: boolean
  selectionDisabled: boolean
  row: Row<DataTableFeatures, TData>
  onRowClick?: (row: TData) => void
  rowClassName?: (row: TData) => string | undefined
}

function cellClassName(meta?: DataTableColumnMeta): string {
  return ['data-table-cell', meta?.numeric ? 'data-table-numeric-cell' : '', meta?.select ? 'data-table-select-cell' : '', meta?.className ?? '']
    .filter(Boolean)
    .join(' ')
}

function cellStyle<TData extends RowData>(column: Column<DataTableFeatures, TData, unknown>, width?: number, fillColumnId?: string): CSSProperties {
  const meta = column.columnDef.meta as DataTableColumnMeta | undefined
  return {
    width,
    minWidth: width === undefined ? undefined : column.columnDef.minSize,
    maxWidth: width === undefined || column.id === fillColumnId ? undefined : column.columnDef.maxSize,
    textAlign: meta?.align ?? 'left',
  }
}

function DataTableBodyRowInner<TData extends RowData>({ columnWidths, fillerColumnWidth, fillColumnId, isSelected, selectionDisabled, selectLabel, toggleRow, row, onRowClick, rowClassName }: DataTableBodyRowProps<TData>) {
  function renderCell(cell: Cell<DataTableFeatures, TData, unknown>) {
    const meta = cell.column.columnDef.meta as DataTableColumnMeta | undefined
    return (
      <Table.Td key={cell.id} className={cellClassName(meta)} style={cellStyle(cell.column, columnWidths?.get(cell.column.id), fillColumnId)}>
        {meta?.select ? (
          <Checkbox aria-label={selectLabel} checked={isSelected} disabled={selectionDisabled} size="xs" onChange={() => toggleRow(row.id)} />
        ) : flexRender(cell.column.columnDef.cell, cell.getContext())}
      </Table.Td>
    )
  }

  const className = ['data-table-row', onRowClick ? 'data-table-row-clickable' : '', isSelected ? 'is-selected' : '', rowClassName?.(row.original) ?? '']
    .filter(Boolean)
    .join(' ')

  return (
    <Table.Tr
      data-row-id={row.id}
      aria-selected={isSelected || undefined}
      className={className}
      onClick={
        onRowClick
          ? (event) => {
              if (isInteractiveTarget(event.target, event.currentTarget)) return
              if (!hasTextSelectionWithin(event.currentTarget)) onRowClick(row.original)
            }
          : undefined
      }
    >
      {row.getVisibleCells().map(renderCell)}
      {fillerColumnWidth > 0 ? <Table.Td aria-hidden className="data-table-cell data-table-filler-cell" style={{ width: fillerColumnWidth }} /> : null}
    </Table.Tr>
  )
}

const DataTableBodyRow = memo(DataTableBodyRowInner) as typeof DataTableBodyRowInner

export function DataTableBody<TData extends RowData>({ columnWidths, fillerColumnWidth, fillColumnId, isLoading, selection, selectionDisabled, selectRowLabel, table, onRowClick, rowClassName }: DataTableBodyProps<TData>) {
  // Keep row handlers stable while reading the latest committed selection on each click.
  const selectionRef = useRef(selection)
  useLayoutEffect(() => { selectionRef.current = selection }, [selection])
  const toggleRow = useCallback((id: string) => {
    const current = selectionRef.current
    if (!current) return
    const next = new Set(current.selected)
    if (!next.delete(id)) next.add(id)
    current.onChange(next)
  }, [])

  if (isLoading) {
    const columns = table.getVisibleLeafColumns()
    return (
      <Table.Tbody aria-busy="true" className="data-table-skeleton-body">
        {Array.from({ length: SKELETON_ROW_COUNT }, (_, rowIndex) => (
          <Table.Tr key={`loading-${rowIndex}`} className="data-table-row data-table-skeleton-row">
            {columns.map((column, columnIndex) => {
              const meta = column.columnDef.meta as DataTableColumnMeta | undefined
              const align = meta?.align ?? 'left'
              return (
                <Table.Td
                  key={column.id}
                  className={`${cellClassName(meta)} data-table-skeleton-cell data-table-skeleton-cell-align-${align}`}
                  style={cellStyle(column, columnWidths?.get(column.id), fillColumnId)}
                >
                  <span
                    className={`data-table-skeleton-line${meta?.select ? ' data-table-skeleton-line-icon' : columnIndex === 0 ? ' data-table-skeleton-line-primary' : ''}`}
                    style={{ '--data-table-skeleton-width': SKELETON_LINE_WIDTHS[(rowIndex + columnIndex) % SKELETON_LINE_WIDTHS.length] } as CSSProperties}
                  />
                </Table.Td>
              )
            })}
            {fillerColumnWidth > 0 ? <Table.Td aria-hidden className="data-table-cell data-table-filler-cell" style={{ width: fillerColumnWidth }} /> : null}
          </Table.Tr>
        ))}
      </Table.Tbody>
    )
  }

  const rows = table.getRowModel().rows
  if (rows.length === 0) return <Table.Tbody />

  return (
    <Table.Tbody>
      {rows.map((row) => (
        <DataTableBodyRow
          key={row.id}
          columnWidths={columnWidths}
          fillerColumnWidth={fillerColumnWidth}
          fillColumnId={fillColumnId}
          isSelected={Boolean(selection?.selected.has(row.id))}
          selectionDisabled={Boolean(selection && selectionDisabled)}
          selectLabel={selection?.rowLabel?.(row.id) ?? selectRowLabel}
          toggleRow={toggleRow}
          row={row}
          onRowClick={onRowClick}
          rowClassName={rowClassName}
        />
      ))}
    </Table.Tbody>
  )
}
