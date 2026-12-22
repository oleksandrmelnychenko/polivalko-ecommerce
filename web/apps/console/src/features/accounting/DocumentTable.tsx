import { usePermissions } from '@/features/auth'
import { PermissionKeys } from '@/shared/auth/permissionKeys'
import { Table } from '@mantine/core'
import { IconArrowBackUp, IconArrowsExchange, IconFileInvoice, IconListCheck, IconPackageExport, IconPackageImport, IconReceipt, IconTransferIn, IconTrashX } from '@tabler/icons-react'
import { DocumentLink, PartnerDetailLink } from '@/shared/ui/DocumentLink'
import { TableChip, type TableChipTone } from '@/shared/ui/TableChip'
import { Grid } from './RegisterTable'
import { isInteractiveClick, useRowNavigate } from './lib/rowNav'
import { kindName, money, paymentNames, statusNames, type Doc } from './api'

export function PartnerLink({ doc, chip = false }: { doc: Doc; chip?: boolean }) {
  const { can } = usePermissions()
  const label = doc.partnerTitle || (doc.partnerId ? 'Контрагент' : '—')
  const content = chip && label !== '—' ? <TableChip tone="document" value={label} /> : label
  return doc.partnerId && can(PermissionKeys.Finance.ViewAccounts)
    ? <PartnerDetailLink id={doc.partnerId}>{content}</PartnerDetailLink>
    : <>{content}</>
}

function statusTone(status: string | null | undefined): TableChipTone {
  if (status === 'posted' || status === 'active') return 'success'
  if (status === 'draft') return 'warning'
  if (status === 'deleted' || status === 'cancelled') return 'danger'
  return 'neutral'
}

function paymentTone(status: string | null | undefined): TableChipTone {
  if (status === 'settled' || status === 'paid') return 'success'
  if (status === 'partial') return 'warning'
  return 'neutral'
}

export function DocumentStatus({ doc }: { doc: Doc }) {
  const label = statusNames[doc.status ?? ''] ?? doc.status ?? '—'
  if (label === '—') return <span>—</span>
  return <TableChip tone={statusTone(doc.status)} dot value={label} />
}

export function documentIcon(doc: Doc) {
  if (doc.entityType === 'customerReturn' || doc.entityType === 'supplierReturn' || doc.kind === 'back_from_provider') return IconArrowBackUp
  if (doc.entityType === 'receipt') return IconReceipt
  if (doc.entityType === 'invoice' && doc.kind === 'out') return IconPackageExport
  if (doc.entityType === 'invoice' && doc.kind === 'in') return IconPackageImport
  if (doc.entityType === 'invoice') {
    if (doc.kind === 'comming') return IconTransferIn
    if (doc.kind === 'writeoff') return IconTrashX
    if (doc.kind === 'move') return IconArrowsExchange
    if (doc.kind === 'inventarization') return IconListCheck
  }
  if (doc.entityType === 'stockOperation') {
    if (doc.kind === 'income') return IconTransferIn
    if (doc.kind === 'writeOff') return IconTrashX
    if (doc.kind === 'transfer') return IconArrowsExchange
    return IconListCheck
  }
  return IconFileInvoice
}

export function DocTable({ rows, direction, balanceLabel, separateNumber = direction === 'out' }: {
  rows: Doc[]; balanceLabel?: string; direction?: 'in' | 'out' | null; separateNumber?: boolean
}) {
  const { openDocument } = useRowNavigate()
  const outgoing = direction === 'out'
  const partnerLabel = direction === 'in' ? 'Постачальник' : outgoing ? 'Покупець' : 'Контрагент'
  const dueLabel = balanceLabel ?? (outgoing ? 'До отримання' : 'До сплати')
  const showIcons = separateNumber || Boolean(balanceLabel)
  return (
    <div className="doc-list" data-separate-number={separateNumber || undefined}>
      <Grid columns={[...(separateNumber ? ['Номер'] : []), 'Документ', 'Сума', 'Організація', partnerLabel, 'Дата', 'Стан документа', 'Оплата', ...(direction || balanceLabel ? [dueLabel] : [])]}>
        {rows.map((d) => {
          const RowIcon = documentIcon(d)
          return <Table.Tr
            key={d.id}
            className="app-row-clickable"
            onClick={(e) => {
              if (isInteractiveClick(e)) return
              openDocument(d.id)
            }}
          >
            {separateNumber && <Table.Td className="doc-invoice-number doc-icon-cell">
              <RowIcon className="doc-row-icon" size={32} aria-hidden="true" />
              <DocumentLink id={d.id} aria-label={`${kindName(d) || 'Документ'} № ${d.number || d.sourceId}`}>№ {d.number || d.sourceId}</DocumentLink>
            </Table.Td>}
            <Table.Td className={showIcons && !separateNumber ? 'doc-name doc-icon-cell' : 'doc-name'}>
              {showIcons && !separateNumber && <RowIcon className="doc-row-icon" size={32} aria-hidden="true" />}
              <DocumentLink id={d.id}>
                {kindName(d) || 'Документ'}{!separateNumber && <> № <span>{d.number || d.sourceId}</span></>}
              </DocumentLink>
            </Table.Td>
            <Table.Td data-label="Сума" className="register-money">{money(d.amount, d.currency)}</Table.Td>
            <Table.Td data-label="Організація">{d.organization || '—'}</Table.Td>
            <Table.Td data-label={partnerLabel}><PartnerLink doc={d} /></Table.Td>
            <Table.Td data-label="Дата" className="ledger-number">{d.day ?? '—'}</Table.Td>
            <Table.Td data-label="Стан документа"><DocumentStatus doc={d} /></Table.Td>
            <Table.Td data-label="Оплата">
              {d.paymentStatus
                ? <TableChip tone={paymentTone(d.paymentStatus)} value={paymentNames[d.paymentStatus] ?? d.paymentStatus} />
                : '—'}
            </Table.Td>
            {(direction || balanceLabel) && <Table.Td data-label={dueLabel} className="register-money">{money(d.due ?? null, d.currency)}</Table.Td>}
          </Table.Tr>
        })}
      </Grid>
    </div>
  )
}
