import { DocumentLink } from '@/shared/ui/DocumentLink'
import { DataTable } from '@/shared/ui/data-table/DataTable'
import type { DataTableColumn, DataTableSortingState } from '@/shared/ui/data-table/types'
import { DocumentStatus } from './DocumentTable'
import { useRowNavigate } from './lib/rowNav'
import { kindName, money, paymentNames, type Doc } from './api'

const columns: DataTableColumn<Doc>[] = [
  {
    id: 'document',
    header: 'Документ',
    fill: true,
    width: 186,
    enableSorting: true,
    cell: (doc) => (
      <div className="partner-doc-name">
        <DocumentLink id={doc.id}>{kindName(doc)} № {doc.number || doc.sourceId}</DocumentLink>
        {doc.organization && <small>{doc.organization}</small>}
      </div>
    ),
  },
  { id: 'date', header: 'Дата', width: 100, enableSorting: true, sortDescFirst: true, cell: (doc) => doc.day ?? '—' },
  { id: 'amount', header: 'Сума', width: 120, align: 'right', numeric: true, enableSorting: true, sortDescFirst: true, cell: (doc) => money(doc.amount, doc.currency) },
  { id: 'status', header: 'Стан документа', width: 120, cell: (doc) => <DocumentStatus doc={doc} /> },
  { id: 'payment', header: 'Оплата', width: 152, cell: (doc) => paymentNames[doc.paymentStatus ?? ''] ?? doc.paymentStatus ?? '—' },
]

const getRowId = (doc: Doc) => doc.id

export function PartnerDocumentsGrid({
  rows,
  loading,
  fetching = false,
  sorting,
  onSortingChange,
}: {
  rows: Doc[]
  loading: boolean
  fetching?: boolean
  sorting?: DataTableSortingState
  onSortingChange?: (sorting: DataTableSortingState) => void
}) {
  const { openDocument } = useRowNavigate()
  return (
    <DataTable
      ariaLabel="Документи контрагента"
      columns={columns}
      data={rows}
      getRowId={getRowId}
      minWidth={0}
      maxHeight="min(60dvh, 540px)"
      density="compact"
      isLoading={loading}
      isFetching={fetching}
      manualSorting
      sorting={sorting}
      onSortingChange={onSortingChange}
      onRowClick={(doc) => openDocument(doc.id)}
      emptyText="Документів за цими умовами немає."
    />
  )
}
