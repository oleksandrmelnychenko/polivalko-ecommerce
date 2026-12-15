import { ProductCode } from '@/shared/ui/ProductCode'
import { ActionIcon, Alert, Button, CloseButton, Group, Loader, Modal, Select, Stack, Table, Text, TextInput, Tooltip } from '@mantine/core'
import {
  IconCheck,
  IconFileInvoice,
  IconFilterOff,
  IconPackageExport,
  IconPencil,
  IconPlus,
  IconPrinter,
  IconQrcode,
  IconSearch,
  IconTrash,
  IconX,
} from '@tabler/icons-react'
import { useCallback, useMemo, useState, type FormEvent } from 'react'
import { Link, useLocation, useNavigate, useSearchParams } from 'react-router-dom'
import { usePermissions } from '@/features/auth'
import { PermissionKeys } from '@/shared/auth/permissionKeys'
import { problemMessage } from '@/shared/api/problem'
import { serverPassthroughFilter, smartOptionsFilter } from '@/shared/lib/smartSelect'
import { useDebouncedSearch } from '@/shared/lib/useDebouncedSearch'
import { AppDateInput } from '@/shared/ui/AppDateInput'
import { AppEditorModal } from '@/shared/ui/AppEditorModal'
import { DateRangeFilter } from '@/shared/ui/DateRangeFilter'
import { FilterBar } from '@/shared/ui/FilterBar'
import { MetricLabel } from '@/shared/ui/MetricCard'
import { notifyError, notifySuccess } from '@/shared/ui/notify'
import { PageHeader } from '@/shared/ui/PageHeader'
import { PageState } from '@/shared/ui/PageState'
import { Paginator } from '@/shared/ui/paginator/Paginator'
import { TableChip } from '@/shared/ui/TableChip'
import { normalizeDateRange, useAccountingAsyncSelect } from './lib/accountingSearch'
import { isInteractiveClick } from './lib/rowNav'
import { BarcodeScannerBar, formatPriceInput, incrementLineQuantity, searchAccountingProducts, type AccountingProductLookup, type ScanOutcome } from './BarcodeScannerBar'
import type { OrganizationRequisitesRow } from './OrganizationsPage'
import { Grid } from './RegisterTable'
import { formatKopecks, money, read, remove, save, useRegister, type Page, type Partner, type Ref } from './api'

type BillStatus = 'issued' | 'paid' | 'shipped' | 'cancelled'

type PaymentBillRow = {
  id: string
  number: string
  day: string
  validUntil: string | null
  status: BillStatus
  organizationId: string
  organization: string
  storeId: string | null
  store: string | null
  partnerId: string | null
  buyerName: string
  buyerTaxId: string | null
  buyerPhone: string | null
  note: string | null
  total: number
  lineCount: number
  convertedDocumentId: string | null
  convertedDocumentNumber: string | null
  createdBy: string | null
  createdAt: string
}

type PaymentBillLine = {
  position: number
  productId: string | null
  sku: string | null
  title: string
  unit: string
  quantity: number
  price: number
  total: number
}

type PaymentBillDetail = {
  bill: PaymentBillRow
  lines: PaymentBillLine[]
}

type PaymentBillListResponse = {
  items: PaymentBillRow[]
  total: number
  allCount: number
  issuedCount: number
  paidCount: number
  shippedCount: number
  cancelledCount: number
}

type BillLineDraft = {
  productId: string | null
  sku: string
  title: string
  unit: string
  quantity: string
  price: string
}

const STATUS_META: Record<BillStatus, { label: string; tone: 'document' | 'success' | 'product' | 'danger' }> = {
  issued: { label: 'Виставлено', tone: 'document' },
  paid: { label: 'Оплачено', tone: 'success' },
  shipped: { label: 'Відвантажено', tone: 'product' },
  cancelled: { label: 'Скасовано', tone: 'danger' },
}

const kyivDateFmt = new Intl.DateTimeFormat('sv-SE', { timeZone: 'Europe/Kyiv' })

function todayKyiv(): string {
  return kyivDateFmt.format(new Date())
}

function addDays(isoDate: string, days: number): string {
  const m = /^(\d{4})-(\d{2})-(\d{2})$/.exec(isoDate)
  if (!m) return isoDate
  const dt = new Date(Date.UTC(Number(m[1]), Number(m[2]) - 1, Number(m[3]) + days))
  return dt.toISOString().slice(0, 10)
}

function lineKopecks(line: BillLineDraft): bigint | null {
  const qty = Number(line.quantity)
  const price = Number(line.price)
  const thousandths = Math.round(qty * 1000)
  const kopecks = Math.round(price * 100)
  if (
    !line.price.trim() ||
    !Number.isFinite(qty) ||
    !Number.isFinite(price) ||
    qty <= 0 ||
    qty > 1_000_000 ||
    price < 0 ||
    price > 100_000_000 ||
    thousandths / 1000 !== qty ||
    kopecks / 100 !== price
  ) {
    return null
  }
  return (BigInt(thousandths) * BigInt(kopecks) + 500n) / 1000n
}

export function PaymentBillsPage() {
  const [params, setParams] = useSearchParams()
  const { can } = usePermissions()
  const canEdit = can(PermissionKeys.Accounting.Edit)
  const [creating, setCreating] = useState(false)
  const [editingDetail, setEditingDetail] = useState<PaymentBillDetail | null>(null)
  const [openedId, setOpenedId] = useState<string | null>(null)
  const [printingId, setPrintingId] = useState<string | null>(null)

  const statusFilter = params.get('status') ?? ''
  const dateRange = normalizeDateRange(params.get('from'), params.get('to'))
  const page = Math.max(1, Number(params.get('page')) || 1)

  const filter = new URLSearchParams()
  if (params.get('q')) filter.set('q', params.get('q')!)
  if (statusFilter) filter.set('status', statusFilter)
  if (dateRange.from) filter.set('from', dateRange.from)
  if (dateRange.to) filter.set('to', dateRange.to)
  if (page > 1) filter.set('page', String(page))
  filter.set('pageSize', '50')

  const query = useRegister<PaymentBillListResponse>('payment-bills?' + filter.toString())
  const reqs = useRegister<OrganizationRequisitesRow[]>('organizations/requisites')

  const updateParams = useCallback(
    (patch: Record<string, string | null>, resetPage = true) => {
      setParams(
        (prev) => {
          const next = new URLSearchParams(prev)
          if (resetPage) next.delete('page')
          for (const [k, v] of Object.entries(patch)) {
            if (v) next.set(k, v)
            else next.delete(k)
          }
          return next
        },
        { replace: true },
      )
    },
    [setParams],
  )

  const commitSearch = useCallback((nextQ: string) => updateParams({ q: nextQ.trim() || null }), [updateParams])
  const searchInput = useDebouncedSearch(params.get('q') ?? '', commitSearch, 300)

  const orgRequisitesIndex = useMemo(() => {
    const byId = new Map<string, OrganizationRequisitesRow>()
    const byTitle = new Map<string, OrganizationRequisitesRow>()
    for (const o of reqs.data ?? []) {
      byId.set(o.orgId, o)
      if (!byTitle.has(o.title)) byTitle.set(o.title, o)
    }
    return { byId, byTitle }
  }, [reqs.data])

  const findOrgRequisites = useCallback(
    (orgId: string, orgTitle: string) =>
      orgRequisitesIndex.byId.get(orgId) ?? orgRequisitesIndex.byTitle.get(orgTitle) ?? null,
    [orgRequisitesIndex],
  )

  async function quickPrint(row: PaymentBillRow) {
    if (printingId) return
    setPrintingId(row.id)
    try {
      const [res, { printPaymentBill }] = await Promise.all([
        read<PaymentBillDetail>('payment-bills/' + row.id),
        import('./printDocuments'),
      ])
      if (!res.response.ok || !res.data) {
        notifyError(problemMessage(res.error, 'Не вдалося завантажити рахунок для друку.'))
        return
      }
      await printPaymentBill(
        { ...res.data.bill, lines: res.data.lines },
        findOrgRequisites(res.data.bill.organizationId, res.data.bill.organization),
      )
    } catch {
      notifyError('Не вдалося сформувати рахунок для друку.')
    } finally {
      setPrintingId(null)
    }
  }

  const data = query.data
  const hasFilters = Boolean(searchInput.text.trim() || params.get('q') || statusFilter || dateRange.from || dateRange.to)
  const pager = (
    <Paginator
      page={page}
      pageSize={50}
      totalPages={data ? Math.ceil(data.total / 50) : undefined}
      isLoading={query.isFetching}
      onPageChange={(p) => updateParams({ page: p > 1 ? String(p) : null }, false)}
      onRefresh={query.reload}
    />
  )

  return (
    <Stack gap="sm" className="ledger-workspace doc-register">
      <PageHeader
        title="Рахунки на оплату"
        actions={
          canEdit ? (
            <Button radius="xl" leftSection={<IconPlus size={16} />} onClick={() => setCreating(true)}>
              Виписати рахунок
            </Button>
          ) : undefined
        }
      />

      <section className="ledger-card payment-bills-card" aria-label="Рахунки на оплату">
        <FilterBar
          label="Фільтри рахунків"
          search={
            <>
              <Select
                className="app-status-select"
                aria-label="Статус рахунку"
                allowDeselect={false}
                value={statusFilter}
                data={[
                  { value: '', label: data?.allCount != null ? `Усі (${data.allCount.toLocaleString('uk-UA')})` : 'Усі' },
                  { value: 'issued', label: data?.issuedCount != null ? `Виставлено (${data.issuedCount.toLocaleString('uk-UA')})` : 'Виставлено' },
                  { value: 'paid', label: data?.paidCount != null ? `Оплачено (${data.paidCount.toLocaleString('uk-UA')})` : 'Оплачено' },
                  { value: 'shipped', label: data?.shippedCount != null ? `Відвантажено (${data.shippedCount.toLocaleString('uk-UA')})` : 'Відвантажено' },
                  { value: 'cancelled', label: data?.cancelledCount != null ? `Скасовано (${data.cancelledCount.toLocaleString('uk-UA')})` : 'Скасовано' },
                ]}
                onChange={(v) => updateParams({ status: v || null })}
                renderOption={({ option }) => {
                  const map: Record<string, { label: string; count?: number }> = {
                    '': { label: 'Усі', count: data?.allCount },
                    issued: { label: 'Виставлено', count: data?.issuedCount },
                    paid: { label: 'Оплачено', count: data?.paidCount },
                    shipped: { label: 'Відвантажено', count: data?.shippedCount },
                    cancelled: { label: 'Скасовано', count: data?.cancelledCount },
                  }
                  const item = map[option.value]
                  return (
                    <div className="app-status-option">
                      <span>{item?.label ?? option.label}</span>
                      {item?.count != null ? <span className="app-status-option-count">{item.count.toLocaleString('uk-UA')}</span> : null}
                    </div>
                  )
                }}
              />
              <TextInput
                aria-label="Пошук рахунків"
                maxLength={160}
                className="app-filter-wide"
                leftSection={<IconSearch size={16} />}
                rightSection={searchInput.text ? <CloseButton size="sm" aria-label="Очистити пошук" onClick={searchInput.clear} /> : undefined}
                placeholder="Номер рахунку, платник, ЄДРПОУ, телефон…"
                value={searchInput.text}
                onChange={(e) => searchInput.changeText(e.currentTarget.value)}
                onKeyDown={(e) => {
                  if (e.key === 'Enter') searchInput.flush()
                }}
              />
              <DateRangeFilter
                hideLabel
                className="doc-filter-range"
                from={dateRange.from}
                to={dateRange.to}
                onChange={({ from: nextFrom, to: nextTo }) => {
                  searchInput.flush()
                  updateParams({ from: nextFrom || null, to: nextTo || null })
                }}
              />
            </>
          }
          actions={
            <>
              {hasFilters && (
                <Button
                  variant="subtle"
                  size="xs"
                  leftSection={<IconFilterOff size={15} />}
                  onClick={() => {
                    searchInput.clear()
                    updateParams({ q: null, status: null, from: null, to: null, page: null }, false)
                  }}
                >
                  Скинути
                </Button>
              )}
              {data && <span className="app-filter-summary">Рахунків · {data.total.toLocaleString('uk-UA')}</span>}
              {pager}
            </>
          }
        />

        {data ? (
          data.items.length > 0 ? (
            <>
              <Grid columns={['Номер', 'Дата', 'Сума', 'Платник', 'ЄДРПОУ', 'Телефон', 'Організація (ФОП)', 'Позицій', 'Статус', '']}>
                {data.items.map((row) => {
                  const st = STATUS_META[row.status] ?? { label: row.status, tone: 'neutral' as const }
                  return (
                    <Table.Tr
                      key={row.id}
                      className="app-row-clickable"
                      onClick={(e) => {
                        if (isInteractiveClick(e)) return
                        setOpenedId(row.id)
                      }}
                    >
                      <Table.Td data-label="Номер" fw={600}>
                        {row.number}
                      </Table.Td>
                      <Table.Td data-label="Дата" className="ledger-number">{row.day}</Table.Td>
                      <Table.Td data-label="Сума" className="register-money">
                        {money(row.total.toFixed(2), 'UAH')}
                      </Table.Td>
                      <Table.Td data-label="Платник">
                        <strong>{row.buyerName}</strong>
                      </Table.Td>
                      <Table.Td data-label="ЄДРПОУ" className="ledger-number">
                        {row.buyerTaxId || '—'}
                      </Table.Td>
                      <Table.Td data-label="Телефон" className="ledger-number">
                        {row.buyerPhone || '—'}
                      </Table.Td>
                      <Table.Td data-label="Організація (ФОП)">{row.organization}</Table.Td>
                      <Table.Td data-label="Позицій" className="ledger-number">
                        {row.lineCount}
                      </Table.Td>
                      <Table.Td data-label="Статус">
                        <TableChip dot tone={st.tone} value={st.label} />
                      </Table.Td>
                      <Table.Td onClick={(e) => e.stopPropagation()}>
                        <Tooltip label="Друк рахунку з QR НБУ">
                          <ActionIcon
                            variant="default"
                            size="sm"
                            loading={printingId === row.id}
                            aria-label={`Друкувати рахунок ${row.number}`}
                            onClick={() => void quickPrint(row)}
                          >
                            <IconQrcode size={15} />
                          </ActionIcon>
                        </Tooltip>
                      </Table.Td>
                    </Table.Tr>
                  )
                })}
              </Grid>
              <div className="app-table-bottom-pager">{pager}</div>
            </>
          ) : (
            <PageState
              kind="empty"
              title="Рахунків на оплату ще немає"
              description="Виписуйте рахунки з реквізитами ФОП та QR НБУ без списання товару зі складу, а після оплати одразу створюйте видаткову накладну."
            />
          )
        ) : (
          <PageState kind={query.status === 'ready' ? 'empty' : query.status} onRetry={query.reload} />
        )}
      </section>

      {(creating || editingDetail) && (
        <PaymentBillEditorModal
          initial={editingDetail}
          onClose={() => {
            setCreating(false)
            setEditingDetail(null)
          }}
          onSaved={(saved) => {
            setCreating(false)
            setEditingDetail(null)
            query.reload()
            setOpenedId(saved.bill.id)
          }}
        />
      )}

      {openedId && (
        <PaymentBillDetailModal
          id={openedId}
          canEdit={canEdit}
          findOrgRequisites={findOrgRequisites}
          onClose={() => setOpenedId(null)}
          onEdit={(detail) => {
            setOpenedId(null)
            setEditingDetail(detail)
          }}
          onChanged={() => query.reload()}
          onDeleted={() => {
            setOpenedId(null)
            query.reload()
          }}
        />
      )}
    </Stack>
  )
}

function PaymentBillDetailModal({
  id,
  canEdit,
  findOrgRequisites,
  onClose,
  onEdit,
  onChanged,
  onDeleted,
}: {
  id: string
  canEdit: boolean
  findOrgRequisites: (orgId: string, orgTitle: string) => OrganizationRequisitesRow | null
  onClose: () => void
  onEdit: (detail: PaymentBillDetail) => void
  onChanged: () => void
  onDeleted: () => void
}) {
  const navigate = useNavigate()
  const location = useLocation()
  const query = useRegister<PaymentBillDetail>('payment-bills/' + id)
  const detail = query.data
  const [busy, setBusy] = useState(false)
  const [convertOpen, setConvertOpen] = useState(false)
  const [deleteOpen, setDeleteOpen] = useState(false)

  async function changeStatus(nextStatus: 'issued' | 'paid' | 'cancelled') {
    if (busy) return
    setBusy(true)
    try {
      const res = await save<PaymentBillDetail>('payment-bills/' + id + '/status', { status: nextStatus })
      if (!res.response.ok) {
        notifyError(problemMessage(res.error, 'Не вдалося змінити статус рахунку.'))
        return
      }
      notifySuccess(`Статус змінено на «${STATUS_META[nextStatus].label}».`)
      query.reload()
      onChanged()
    } catch {
      notifyError('Немає зв’язку із сервером.')
    } finally {
      setBusy(false)
    }
  }

  async function confirmDelete() {
    if (busy) return
    setBusy(true)
    try {
      const res = await remove('payment-bills/' + id)
      if (!res.response.ok) {
        notifyError(problemMessage(res.error, 'Не вдалося видалити рахунок.'))
        return
      }
      notifySuccess('Рахунок видалено.')
      setDeleteOpen(false)
      onDeleted()
    } catch {
      notifyError('Немає зв’язку із сервером.')
    } finally {
      setBusy(false)
    }
  }

  const bill = detail?.bill
  const st = bill ? STATUS_META[bill.status] ?? { label: bill.status, tone: 'neutral' as const } : null
  const hasNonCatalogLines = Boolean(detail?.lines.some((l) => !l.productId))

  return (
    <AppEditorModal
      opened
      onClose={onClose}
      size="wide"
      className="ledger-editor document-modal"
      closeOnEscape={!convertOpen && !deleteOpen}
      closeOnClickOutside={!convertOpen && !deleteOpen}
      title={<MetricLabel icon={IconFileInvoice}>{bill ? `Рахунок на оплату № ${bill.number}` : 'Рахунок на оплату'}</MetricLabel>}
    >
      {detail && bill ? (
        <Stack gap="sm" className="ledger-workspace">
          <section className="ledger-card doc-summary">
            <div className="doc-heading">
              <div className="doc-amount">
                <span>Сума до сплати</span>
                <div className="doc-value">
                  <strong>{money(bill.total.toFixed(2), 'UAH')}</strong>
                  {st && <TableChip dot tone={st.tone} value={st.label} />}
                </div>
              </div>
              <Group gap="xs" wrap="wrap">
                <Button
                  size="xs"
                  radius="xl"
                  leftSection={<IconPrinter size={14} />}
                  onClick={() => {
                    void import('./printDocuments').then(({ printPaymentBill }) =>
                      printPaymentBill({ ...bill, lines: detail.lines }, findOrgRequisites(bill.organizationId, bill.organization)),
                    )
                  }}
                >
                  Друк / PDF (QR НБУ)
                </Button>
                {canEdit && bill.status === 'issued' && (
                  <Button size="xs" radius="xl" variant="light" color="green" leftSection={<IconCheck size={14} />} loading={busy} onClick={() => void changeStatus('paid')}>
                    Позначити оплаченим
                  </Button>
                )}
                {canEdit && bill.status === 'paid' && (
                  <Button size="xs" radius="xl" variant="default" loading={busy} onClick={() => void changeStatus('issued')}>
                    Повернути у виставлені
                  </Button>
                )}
                {canEdit && (bill.status === 'issued' || bill.status === 'paid') && !bill.convertedDocumentId && (
                  <Button
                    size="xs"
                    radius="xl"
                    variant="default"
                    leftSection={<IconPackageExport size={14} />}
                    onClick={() => setConvertOpen(true)}
                  >
                    Створити видаткову накладну
                  </Button>
                )}
                {canEdit && (bill.status === 'issued' || bill.status === 'paid') && (
                  <Button size="xs" radius="xl" variant="default" leftSection={<IconPencil size={14} />} onClick={() => onEdit(detail)}>
                    Редагувати
                  </Button>
                )}
                {canEdit && (bill.status === 'issued' || bill.status === 'paid') && (
                  <Button size="xs" radius="xl" variant="subtle" color="orange" leftSection={<IconX size={14} />} loading={busy} onClick={() => void changeStatus('cancelled')}>
                    Скасувати
                  </Button>
                )}
                {canEdit && bill.status !== 'shipped' && !bill.convertedDocumentId && (
                  <Button size="xs" radius="xl" variant="subtle" color="red" leftSection={<IconTrash size={14} />} onClick={() => setDeleteOpen(true)}>
                    Видалити
                  </Button>
                )}
              </Group>
            </div>

            <dl className="doc-facts">
              <div>
                <dt>Дата рахунку</dt>
                <dd>{bill.day}</dd>
              </div>
              {bill.validUntil && (
                <div>
                  <dt>Дійсний до</dt>
                  <dd>{bill.validUntil}</dd>
                </div>
              )}
              <div>
                <dt>Платник</dt>
                <dd>{bill.buyerName}</dd>
              </div>
              {bill.buyerTaxId && (
                <div>
                  <dt>Код ЄДРПОУ / РНОКПП</dt>
                  <dd>{bill.buyerTaxId}</dd>
                </div>
              )}
              {bill.buyerPhone && (
                <div>
                  <dt>Телефон</dt>
                  <dd>{bill.buyerPhone}</dd>
                </div>
              )}
              <div>
                <dt>Організація (ФОП)</dt>
                <dd>{bill.organization}</dd>
              </div>
              {bill.store && (
                <div>
                  <dt>Склад</dt>
                  <dd>{bill.store}</dd>
                </div>
              )}
              {bill.convertedDocumentId && (
                <div>
                  <dt>Видаткова накладна</dt>
                  <dd>
                    <Link to={`/finance/documents/${bill.convertedDocumentId}`} state={{ documentBackground: location }}>
                      Видаткова № {bill.convertedDocumentNumber || bill.convertedDocumentId.slice(0, 8)}
                    </Link>
                  </dd>
                </div>
              )}
            </dl>
            {bill.note && (
              <Text size="sm" c="dimmed" mt="xs">
                Примітка: {bill.note}
              </Text>
            )}
          </section>

          <section className="ledger-card doc-lines">
            <header className="ledger-card-head">
              <h2>Позиції рахунку</h2>
              <TableChip value={detail.lines.length} />
            </header>
            <Grid columns={['№', 'Артикул', 'Найменування', 'Од.', 'Кількість', 'Ціна', 'Сума']}>
              {detail.lines.map((l) => (
                <Table.Tr key={l.position}>
                  <Table.Td className="ledger-number">{l.position}</Table.Td>
                  <Table.Td className="ledger-number"><ProductCode id={l.productId} />{l.sku || '—'}</Table.Td>
                  <Table.Td>{l.title}</Table.Td>
                  <Table.Td>{l.unit}</Table.Td>
                  <Table.Td className="ledger-number">{l.quantity.toLocaleString('uk-UA', { maximumFractionDigits: 3 })}</Table.Td>
                  <Table.Td className="ledger-number">{money(l.price.toFixed(2))}</Table.Td>
                  <Table.Td className="ledger-number" fw={600}>
                    {money(l.total.toFixed(2), 'UAH')}
                  </Table.Td>
                </Table.Tr>
              ))}
            </Grid>
          </section>

          {convertOpen && (
            <ConvertToWaybillModal
              detail={detail}
              hasNonCatalogLines={hasNonCatalogLines}
              onClose={() => setConvertOpen(false)}
              onConverted={(docId) => {
                setConvertOpen(false)
                onChanged()
                onClose()
                navigate('/finance/documents/' + docId, { state: { documentBackground: location } })
              }}
            />
          )}

          <Modal opened={deleteOpen} onClose={() => !busy && setDeleteOpen(false)} title="Видалити рахунок?" size="sm">
            <Stack>
              <Text size="sm">Рахунок на оплату № {bill.number} буде видалено без можливості відновлення.</Text>
              <Group justify="end">
                <Button variant="default" disabled={busy} onClick={() => setDeleteOpen(false)}>
                  Скасувати
                </Button>
                <Button color="red" loading={busy} onClick={() => void confirmDelete()}>
                  Видалити
                </Button>
              </Group>
            </Stack>
          </Modal>
        </Stack>
      ) : (
        <PageState kind={query.status === 'ready' ? 'empty' : query.status} onRetry={query.reload} />
      )}
    </AppEditorModal>
  )
}

function ConvertToWaybillModal({
  detail,
  hasNonCatalogLines,
  onClose,
  onConverted,
}: {
  detail: PaymentBillDetail
  hasNonCatalogLines: boolean
  onClose: () => void
  onConverted: (documentId: string) => void
}) {
  const { bill } = detail
  const refs = useRegister<{ organizations: Ref[]; stores: Ref[] }>('references')
  const stores = refs.data?.stores ?? []
  const [storeId, setStoreId] = useState<string | null>(bill.storeId ?? (stores.length === 1 ? stores[0].id : null))
  const [partner, setPartner] = useState<Ref | null>(bill.partnerId ? { id: bill.partnerId, title: bill.buyerName } : null)
  const [day, setDay] = useState(todayKyiv())
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')

  const effectiveStoreId = storeId ?? (stores.length === 1 ? stores[0].id : null)

  const searchPartners = useCallback(async (q: string, signal: AbortSignal) => {
    const res = await read<Page<Partner>>('partners?q=' + encodeURIComponent(q), { signal })
    return res.response.ok && res.data ? res.data.items : []
  }, [])
  const partnerSearch = useAccountingAsyncSelect<Partner>({
    search: searchPartners,
    minLength: 1,
    debounceMs: 250,
    enabled: true,
    initialLabel: bill.partnerId ? bill.buyerName : '',
    fetchWhenEmpty: true,
  })
  const partnerOptions = useMemo(() => {
    const list = partnerSearch.items.map((p) => ({ value: p.id, label: p.title }))
    if (partner && !list.some((p) => p.value === partner.id)) list.unshift({ value: partner.id, label: partner.title })
    return list
  }, [partner, partnerSearch.items])

  async function convert() {
    if (busy) return
    if (!partner || !effectiveStoreId) {
      setError('Оберіть контрагента та склад відвантаження.')
      return
    }
    setBusy(true)
    setError('')
    try {
      const res = await save<{ documentId: string; documentNumber: string }>(`payment-bills/${bill.id}/convert`, {
        partnerId: partner.id,
        storeId: effectiveStoreId,
        day,
      })
      if (!res.response.ok || !res.data) {
        setError(problemMessage(res.error, 'Не вдалося створити видаткову накладну.'))
        return
      }
      notifySuccess(`Створено чернетку видаткової накладної № ${res.data.documentNumber}.`)
      onConverted(res.data.documentId)
    } catch {
      setError('Немає зв’язку із сервером.')
    } finally {
      setBusy(false)
    }
  }

  return (
    <Modal opened onClose={() => !busy && onClose()} title="Створити видаткову накладну" size="md">
      <Stack gap="sm">
        <Text size="sm">
          Буде створено чернетку видаткової накладної з усіма позиціями рахунку № <strong>{bill.number}</strong>. Товари спишуться зі складу лише після проведення
          накладної.
        </Text>
        {hasNonCatalogLines && (
          <Alert color="orange">
            У рахунку є довільні рядки без прив’язки до товару каталогу — їх не можна перенести у складську видаткову накладну. Відредагуйте рахунок або оформіть
            видаткову окремо.
          </Alert>
        )}
        <AppDateInput label="Дата відвантаження" value={day} onChange={setDay} />
        <Select
          searchable
          required
          filter={serverPassthroughFilter}
          rightSection={partnerSearch.loading ? <Loader size={14} /> : undefined}
          label="Контрагент (покупець)"
          placeholder="Оберіть контрагента з довідника"
          searchValue={partnerSearch.searchValue}
          onSearchChange={partnerSearch.onSearchChange}
          data={partnerOptions}
          value={partner?.id ?? null}
          onChange={(value, item) => {
            setPartner(value && item ? { id: value, title: item.label } : null)
            partnerSearch.markSelectedLabel(item?.label ?? null)
          }}
        />
        <Select
          required
          searchable
          filter={smartOptionsFilter}
          label="Склад відвантаження"
          placeholder="Оберіть склад"
          data={stores.map((s) => ({ value: s.id, label: s.title }))}
          value={effectiveStoreId}
          onChange={setStoreId}
        />
        {error && <Alert color="red">{error}</Alert>}
        <Group justify="end">
          <Button variant="default" disabled={busy} onClick={onClose}>
            Скасувати
          </Button>
          <Button loading={busy} disabled={hasNonCatalogLines || !partner || !effectiveStoreId} onClick={() => void convert()}>
            Створити видаткову
          </Button>
        </Group>
      </Stack>
    </Modal>
  )
}

export function resolveBuyerPhoneOnPartnerChange(params: {
  currentPhone: string
  autoFilledPhone: string | null
  previousPartnerId: string | null
  nextPartnerId: string | null
  nextPartnerPhone: string | null | undefined
}): { buyerPhone: string; autoFilledPhone: string | null } {
  const { currentPhone, autoFilledPhone, previousPartnerId, nextPartnerId, nextPartnerPhone } = params
  const trimmedCurrent = currentPhone.trim()
  const nextPhone = nextPartnerPhone?.trim() ?? ''
  const wasAutoFilled = autoFilledPhone !== null && trimmedCurrent === autoFilledPhone.trim()

  if (!nextPartnerId) {
    return wasAutoFilled
      ? { buyerPhone: '', autoFilledPhone: null }
      : { buyerPhone: currentPhone, autoFilledPhone: null }
  }

  if (previousPartnerId && previousPartnerId !== nextPartnerId) {
    if (wasAutoFilled || !trimmedCurrent) {
      return { buyerPhone: nextPhone, autoFilledPhone: nextPhone || null }
    }
    return nextPhone
      ? { buyerPhone: nextPhone, autoFilledPhone: nextPhone }
      : { buyerPhone: currentPhone, autoFilledPhone: null }
  }

  if (!trimmedCurrent || wasAutoFilled) {
    return { buyerPhone: nextPhone, autoFilledPhone: nextPhone || null }
  }

  return { buyerPhone: currentPhone, autoFilledPhone: null }
}

function PaymentBillEditorModal({
  initial,
  onClose,
  onSaved,
}: {
  initial: PaymentBillDetail | null
  onClose: () => void
  onSaved: (detail: PaymentBillDetail) => void
}) {
  const bill = initial?.bill
  const [number, setNumber] = useState(bill?.number ?? '')
  const [day, setDay] = useState(bill?.day ?? todayKyiv())
  const [validUntil, setValidUntil] = useState(bill?.validUntil ?? addDays(bill?.day ?? todayKyiv(), 3))
  const [orgId, setOrgId] = useState<string | null>(bill?.organizationId ?? null)
  const [storeId, setStoreId] = useState<string | null>(bill?.storeId ?? null)
  const [storeTouched, setStoreTouched] = useState(Boolean(bill))
  const [partner, setPartner] = useState<Ref | null>(bill?.partnerId ? { id: bill.partnerId, title: bill.buyerName } : null)
  const [buyerName, setBuyerName] = useState(bill?.buyerName ?? '')
  const [buyerTaxId, setBuyerTaxId] = useState(bill?.buyerTaxId ?? '')
  const [buyerPhone, setBuyerPhone] = useState(bill?.buyerPhone ?? '')
  const [autoFilledPhone, setAutoFilledPhone] = useState<string | null>(
    bill?.partnerId && bill.buyerPhone ? bill.buyerPhone : null,
  )
  const [note, setNote] = useState(bill?.note ?? '')
  const [lines, setLines] = useState<BillLineDraft[]>(
    initial?.lines.map((l) => ({
      productId: l.productId,
      sku: l.sku ?? '',
      title: l.title,
      unit: l.unit || 'шт',
      quantity: String(l.quantity),
      price: l.price.toFixed(2),
    })) ?? [],
  )
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')

  const refs = useRegister<{ organizations: Ref[]; stores: Ref[] }>('references')
  const organizations = useMemo(() => refs.data?.organizations ?? [], [refs.data?.organizations])
  const stores = useMemo(() => refs.data?.stores ?? [], [refs.data?.stores])
  const orgOptions = useMemo(() => organizations.map((o) => ({ value: o.id, label: o.title })), [organizations])
  const storeOptions = useMemo(() => stores.map((s) => ({ value: s.id, label: s.title })), [stores])
  const effectiveOrgId = orgId ?? (organizations.length === 1 ? organizations[0].id : null)
  const effectiveStoreId = storeTouched ? storeId : (storeId ?? (stores.length === 1 ? stores[0].id : null))

  const searchPartners = useCallback(async (q: string, signal: AbortSignal) => {
    const res = await read<Page<Partner>>('partners?q=' + encodeURIComponent(q), { signal })
    return res.response.ok && res.data ? res.data.items : []
  }, [])
  const partnerSearch = useAccountingAsyncSelect<Partner>({
    search: searchPartners,
    minLength: 1,
    debounceMs: 250,
    enabled: true,
    initialLabel: bill?.partnerId ? bill.buyerName : '',
    fetchWhenEmpty: true,
  })
  const partnerOptions = useMemo(() => {
    const list = partnerSearch.items.map((p) => ({ value: p.id, label: p.title }))
    if (partner && !list.some((p) => p.value === partner.id)) list.unshift({ value: partner.id, label: partner.title })
    return list
  }, [partner, partnerSearch.items])

  const searchProducts = useCallback(async (q: string, signal: AbortSignal) => {
    const res = await searchAccountingProducts(q, signal)
    return res.response.ok && res.data ? res.data : []
  }, [])
  const productSearch = useAccountingAsyncSelect<AccountingProductLookup>({
    search: searchProducts,
    minLength: 2,
    debounceMs: 250,
    enabled: true,
    clearInputOnSelect: true,
  })

  const { amounts, total } = useMemo(() => {
    const nextAmounts = lines.map(lineKopecks)
    const nextTotal = nextAmounts.reduce<bigint | null>((sum, val) => (sum === null || val === null ? null : sum + val), 0n)
    return { amounts: nextAmounts, total: nextTotal }
  }, [lines])

  function handleScanned(product: AccountingProductLookup): ScanOutcome {
    const idx = lines.findIndex((l) => l.productId === product.id)
    if (idx >= 0) {
      const nextQty = incrementLineQuantity(lines[idx].quantity)
      setLines((prev) => prev.map((row, i) => (i === idx ? { ...row, quantity: nextQty } : row)))
      return { summary: `+1 · ${product.name} (×${nextQty})` }
    }
    setLines((prev) => [
      ...prev,
      {
        productId: product.id,
        sku: product.sku,
        title: product.name,
        unit: product.unit || 'шт',
        quantity: '1',
        price: formatPriceInput(product.retailPrice),
      },
    ])
    return { summary: `Додано: ${product.name}` }
  }

  function addCustomLine() {
    setLines((prev) => [...prev, { productId: null, sku: '', title: '', unit: 'посл.', quantity: '1', price: '0.00' }])
  }

  function updateLine(index: number, patch: Partial<BillLineDraft>) {
    setLines((prev) => prev.map((row, i) => (i === index ? { ...row, ...patch } : row)))
  }

  async function submit(event: FormEvent) {
    event.preventDefault()
    if (busy) return
    if (!effectiveOrgId) {
      setError('Оберіть організацію (ФОП).')
      return
    }
    if (!buyerName.trim()) {
      setError('Вкажіть платника (покупця).')
      return
    }
    if (lines.length === 0) {
      setError('Додайте хоча б одну позицію до рахунку.')
      return
    }
    setBusy(true)
    setError('')
    try {
      const body = {
        id: bill?.id ?? null,
        number: number.trim() || null,
        day,
        validUntil: validUntil || null,
        organizationId: effectiveOrgId,
        storeId: effectiveStoreId || null,
        partnerId: partner?.id ?? null,
        buyerName: buyerName.trim(),
        buyerTaxId: buyerTaxId.trim() || null,
        buyerPhone: buyerPhone.trim() || null,
        note: note.trim() || null,
        lines: lines.map((l) => ({
          productId: l.productId,
          sku: l.sku.trim() || null,
          title: l.title.trim(),
          unit: l.unit.trim() || 'шт',
          quantity: Number(l.quantity),
          price: Number(l.price),
        })),
      }
      const res = bill
        ? await save<PaymentBillDetail>('payment-bills/' + bill.id, body, 'PUT')
        : await save<PaymentBillDetail>('payment-bills', body, 'POST')
      if (!res.response.ok || !res.data) {
        setError(problemMessage(res.error, 'Не вдалося зберегти рахунок.'))
        return
      }
      notifySuccess(bill ? `Рахунок № ${res.data.bill.number} оновлено.` : `Виписано рахунок № ${res.data.bill.number}.`)
      onSaved(res.data)
    } catch {
      setError('Немає зв’язку із сервером.')
    } finally {
      setBusy(false)
    }
  }

  return (
    <AppEditorModal
      opened
      onClose={() => !busy && onClose()}
      size="standard"
      className="ledger-editor invoice-editor"
      title={<MetricLabel icon={IconFileInvoice}>{bill ? `Редагування рахунку № ${bill.number}` : 'Новий рахунок на оплату'}</MetricLabel>}
      footer={
        <>
          <div className="draft-total">
            <span>Разом до сплати</span>
            <strong>{formatKopecks(total)}</strong>
          </div>
          <Group gap="xs">
            <Button variant="default" disabled={busy} onClick={onClose}>
              Скасувати
            </Button>
            <Button type="submit" form="payment-bill-form" loading={busy}>
              {bill ? 'Зберегти зміни' : 'Виписати рахунок'}
            </Button>
          </Group>
        </>
      }
    >
      <form id="payment-bill-form" onSubmit={submit}>
        <Stack gap="sm">
          <section className="ledger-form-block draft-details">
            <h3>Реквізити рахунку</h3>
            <TextInput
              label="Номер рахунку"
              placeholder="Автоматично (РХ-РРРР-XXXXXX), якщо порожньо"
              maxLength={80}
              value={number}
              onChange={(e) => setNumber(e.currentTarget.value)}
            />
            <AppDateInput
              required
              clearable={false}
              label="Дата рахунку"
              value={day}
              onChange={(next) => {
                setDay(next)
                if (!bill) setValidUntil(addDays(next, 3))
              }}
            />
            <AppDateInput label="Дійсний до" value={validUntil} min={day || undefined} onChange={setValidUntil} />
            <Select
              required
              searchable
              filter={smartOptionsFilter}
              label="Організація (ФОП)"
              placeholder="Оберіть ФОП"
              data={orgOptions}
              value={effectiveOrgId}
              onChange={setOrgId}
            />
            <Select
              searchable
              clearable
              filter={smartOptionsFilter}
              label="Склад (для подальшого відвантаження)"
              placeholder="Оберіть склад"
              data={storeOptions}
              value={effectiveStoreId}
              onChange={(val) => {
                setStoreTouched(true)
                setStoreId(val)
              }}
            />
            <Select
              searchable
              clearable
              filter={serverPassthroughFilter}
              rightSection={partnerSearch.loading ? <Loader size={14} /> : undefined}
              label="Контрагент з довідника (необов’язково)"
              placeholder="Оберіть контрагента або введіть платника вручну нижче"
              searchValue={partnerSearch.searchValue}
              onSearchChange={partnerSearch.onSearchChange}
              data={partnerOptions}
              value={partner?.id ?? null}
              onChange={(value, item) => {
                const found = partnerSearch.items.find((p) => p.id === value)
                const prevPartnerId = partner?.id ?? null
                setPartner(value && item ? { id: value, title: item.label } : null)
                partnerSearch.markSelectedLabel(item?.label ?? null)
                if (item?.label) setBuyerName(item.label)
                const nextPhone = resolveBuyerPhoneOnPartnerChange({
                  currentPhone: buyerPhone,
                  autoFilledPhone,
                  previousPartnerId: prevPartnerId,
                  nextPartnerId: value,
                  nextPartnerPhone: found?.phone,
                })
                setBuyerPhone(nextPhone.buyerPhone)
                setAutoFilledPhone(nextPhone.autoFilledPhone)
              }}
            />
            <TextInput
              required
              label="Платник (у друкованому рахунку)"
              placeholder="Назва компанії або ПІБ покупця"
              maxLength={300}
              value={buyerName}
              onChange={(e) => setBuyerName(e.currentTarget.value)}
            />
            <TextInput label="Код ЄДРПОУ / РНОКПП платника" placeholder="Необов’язково" maxLength={32} value={buyerTaxId} onChange={(e) => setBuyerTaxId(e.currentTarget.value)} />
            <TextInput
              label="Телефон платника"
              placeholder="+380…"
              maxLength={40}
              value={buyerPhone}
              onChange={(e) => {
                setBuyerPhone(e.currentTarget.value)
                setAutoFilledPhone(null)
              }}
            />
            <TextInput label="Примітка" placeholder="Умови доставки, коментар…" maxLength={500} value={note} onChange={(e) => setNote(e.currentTarget.value)} />
          </section>

          <section className="ledger-form-block draft-products">
            <header>
              <h3>Позиції рахунку</h3>
              <Group gap="xs">
                <Button type="button" size="compact-xs" variant="default" leftSection={<IconPlus size={13} />} onClick={addCustomLine}>
                  Довільний рядок (послуга / доставка)
                </Button>
                <span>{lines.length}</span>
              </Group>
            </header>
            <BarcodeScannerBar disabled={busy} onScanned={handleScanned} />
            <Select
              label="Додати товар із каталогу"
              placeholder="Назва, артикул або штрихкод від двох символів"
              leftSection={<IconSearch size={16} />}
              rightSection={productSearch.loading ? <Loader size={14} /> : undefined}
              searchable
              filter={serverPassthroughFilter}
              value={null}
              searchValue={productSearch.searchValue}
              onSearchChange={productSearch.onSearchChange}
              nothingFoundMessage={productSearch.loading ? 'Пошук…' : productSearch.searchValue.trim().length < 2 ? 'Введіть щонайменше 2 символи' : 'Нічого не знайдено'}
              data={productSearch.items.map((p) => ({ value: p.id, label: `${p.name} · ${p.sku}` }))}
              onChange={(value) => {
                if (!value) return
                const picked = productSearch.items.find((p) => p.id === value)
                if (!picked) return
                setLines((prev) => {
                  const idx = prev.findIndex((row) => row.productId === picked.id)
                  if (idx >= 0) {
                    return prev.map((row, i) => (i === idx ? { ...row, quantity: incrementLineQuantity(row.quantity) } : row))
                  }
                  return [
                    ...prev,
                    {
                      productId: picked.id,
                      sku: picked.sku,
                      title: picked.name,
                      unit: picked.unit || 'шт',
                      quantity: '1',
                      price: formatPriceInput(picked.retailPrice),
                    },
                  ]
                })
                productSearch.markSelectedLabel(null)
              }}
            />

            {lines.length > 0 && (
              <ol className="draft-line-list">
                {lines.map((line, index) => (
                  <li key={index}>
                    <div className="draft-product-name">
                      {line.productId ? (
                        <>
                          <strong>{line.title}</strong>
                          <Text size="xs" c="dimmed">
                            <ProductCode id={line.productId} />Арт.: {line.sku || '—'} · {line.unit}
                          </Text>
                        </>
                      ) : (
                        <Group gap={6} wrap="nowrap">
                          <TextInput
                            placeholder="Найменування послуги / доставки"
                            value={line.title}
                            maxLength={300}
                            style={{ flex: 1 }}
                            onChange={(e) => updateLine(index, { title: e.currentTarget.value })}
                          />
                          <TextInput
                            placeholder="Од."
                            value={line.unit}
                            maxLength={20}
                            w={68}
                            onChange={(e) => updateLine(index, { unit: e.currentTarget.value })}
                          />
                        </Group>
                      )}
                    </div>
                    <TextInput
                      label="Кількість"
                      type="number"
                      required
                      min="0.001"
                      max="1000000"
                      step="0.001"
                      value={line.quantity}
                      onChange={(e) => updateLine(index, { quantity: e.currentTarget.value })}
                    />
                    <TextInput
                      label="Ціна, грн"
                      type="number"
                      required
                      min="0"
                      max="100000000"
                      step="0.01"
                      value={line.price}
                      onChange={(e) => updateLine(index, { price: e.currentTarget.value })}
                    />
                    <div className="draft-line-sum">
                      <span>Сума</span>
                      <strong>{formatKopecks(amounts[index])}</strong>
                    </div>
                    <ActionIcon
                      className="draft-remove"
                      variant="subtle"
                      color="gray"
                      aria-label="Прибрати рядок"
                      onClick={() => setLines((prev) => prev.filter((_, i) => i !== index))}
                    >
                      <IconTrash size={16} />
                    </ActionIcon>
                  </li>
                ))}
              </ol>
            )}
          </section>
          {error && <Alert color="red">{error}</Alert>}
        </Stack>
      </form>
    </AppEditorModal>
  )
}
