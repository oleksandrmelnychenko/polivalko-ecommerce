import { useCallback, type ReactNode } from 'react'
import { plural } from '@polivalko/shared/lib/format'
import { DataTable } from '@/shared/ui/data-table/DataTable'
import type { DataTableColumn } from '@/shared/ui/data-table/types'
import type { AttributeDefinition } from '../api/dictionariesApi'
import { DictionaryLink } from './DictionaryLayout'
import { AttributeMark } from './AttributeMark'
import { attributeIcon } from '../lib/attributeIcons'

const countFormat = new Intl.NumberFormat('uk-UA')
const getRowId = (row: AttributeDefinition) => row.id

const COLUMNS: DataTableColumn<AttributeDefinition>[] = [
  {
    id: 'name',
    header: 'Характеристика',
    width: 190,
    minWidth: 145,
    fill: true,
    accessor: (row) => row.name,
    cell: (row) => (
      <DictionaryLink id={row.id}>
        <AttributeMark icon={attributeIcon(row)} size={15} />
        <span className="app-split-item-name">{row.name}</span>
      </DictionaryLink>
    ),
  },
  {
    id: 'categories',
    header: 'Фільтр на сайті',
    width: 150,
    sortDescFirst: true,
    accessor: (row) => row.categoryCount,
    cell: (row) =>
      row.categoryCount ? (
        <span className="app-split-item-meta">
          у {row.categoryCount} {plural(row.categoryCount, 'категорії', 'категоріях', 'категоріях')}
        </span>
      ) : (
        <span className="app-split-item-meta is-off">не фільтр</span>
      ),
  },
  {
    id: 'products',
    header: 'Товарів',
    width: 95,
    align: 'right',
    numeric: true,
    sortDescFirst: true,
    accessor: (row) => row.productCount,
    cell: (row) => <span className="app-split-item-count">{countFormat.format(row.productCount)}</span>,
  },
]

type AttributeListPaneProps = {
  rows: AttributeDefinition[]
  selectedId: string | null
  isLoading: boolean
  isFetching: boolean
  emptyText: ReactNode
  onSelect: (id: string) => void
}

export function AttributeListPane({ rows, selectedId, isLoading, isFetching, emptyText, onSelect }: AttributeListPaneProps) {
  const rowClassName = useCallback((row: AttributeDefinition) => (row.id === selectedId ? 'app-split-row-active' : undefined), [selectedId])
  const select = useCallback((row: AttributeDefinition) => onSelect(row.id), [onSelect])

  return (
    <div className="app-split-list">
      <DataTable
        ariaLabel="Характеристики"
        columns={COLUMNS}
        data={rows}
        getRowId={getRowId}
        isLoading={isLoading}
        isFetching={isFetching}
        minWidth={435}
        height="100%"
        emptyText={emptyText}
        onRowClick={select}
        rowClassName={rowClassName}
      />
    </div>
  )
}
