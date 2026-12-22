import { ProductCode } from '@/shared/ui/ProductCode'
import { DocTable, DocumentStatus, PartnerLink, documentIcon } from './DocumentTable'
import { TableChip } from '@/shared/ui/TableChip'
import { DateRangeFilter } from '@/shared/ui/DateRangeFilter'
import { AppEditorModal } from '@/shared/ui/AppEditorModal'
import { Button, CloseButton, Group, Menu, Select, Stack, Table, Text, TextInput } from '@mantine/core'
import { IconArrowsSort, IconBarcode, IconBox, IconChevronDown, IconFileInvoice, IconFilePencil, IconFilterOff, IconLink, IconPlus, IconPrinter, IconQrcode, IconSearch } from '@tabler/icons-react'
import { FilterBar } from '@/shared/ui/FilterBar'
import { Paginator } from '@/shared/ui/paginator/Paginator'
import { MetricLabel } from '@/shared/ui/MetricCard'
import { Link, useLocation, useNavigate, useParams, useSearchParams } from 'react-router-dom'
import { lazy, Suspense, useCallback, useContext, useMemo, useState } from 'react'
import { isCashierOnlyUser, useAuth, usePermissions } from '@/features/auth'
import { PermissionKeys } from '@/shared/auth/permissionKeys'
import { useDebouncedSearch } from '@/shared/lib/useDebouncedSearch'
import { useOverlayDocumentTitle } from '@/shared/lib/useDocumentTitle'
import { useRouteModal } from '@/shared/lib/useRouteModal'
import { PageHeader } from '@/shared/ui/PageHeader'
import { PageState } from '@/shared/ui/PageState'
import { normalizeDateRange } from './lib/accountingSearch'
import { isInteractiveClick } from './lib/rowNav'
import { Grid } from './RegisterTable'
import { DOCUMENTS_PATH, OverlayRouteContext } from '@/shared/ui/DocumentLink'
import type { OrganizationRequisitesRow } from './OrganizationsPage'
import type { LabelPrintItem } from '@/shared/ui/LabelPrintModal'
import {
  ACCOUNTING_DOCUMENT_CHANGED,
  kindName,
  money,
  paymentNames,
  quantityText,
  statusNames,
  useRegister,
  type Card,
  type Doc,
  type Page,
} from './api'
import './registers.css'

const EditRegister = lazy(() => import('./EditRegister').then((m) => ({ default: m.EditRegister })))
const Balances = lazy(() => import('./Balances').then((m) => ({ default: m.Balances })))
const ProductHistory = lazy(() => import('./ProductHistory').then((m) => ({ default: m.ProductHistory })))
const InventoryPage = lazy(() => import('./Workplace').then((m) => ({ default: m.InventoryPage })))
const Workplace = lazy(() => import('./Workplace').then((m) => ({ default: m.Workplace })))
const WarehouseBalances = lazy(() => import('./Workplace').then((m) => ({ default: m.WarehouseBalances })))
const InvoiceActions = lazy(() => import('./InvoiceActions').then((m) => ({ default: m.InvoiceActions })))
const SupplierReceiptPicker = lazy(() =>
  import('./SupplierReturnEditor').then((m) => ({ default: m.SupplierReceiptPicker })),
)
const SupplierReturnEditor = lazy(() =>
  import('./SupplierReturnEditor').then((m) => ({ default: m.SupplierReturnEditor })),
)
const MoneyAccountsPage = lazy(() => import('./MoneyAccounts').then((m) => ({ default: m.MoneyAccountsPage })))
const ExpensesPage = lazy(() => import('./ExpensesPage').then((m) => ({ default: m.ExpensesPage })))
const OrganizationsPage = lazy(() => import('./OrganizationsPage').then((m) => ({ default: m.OrganizationsPage })))
const PaymentBillsPage = lazy(() => import('./PaymentBillsPage').then((m) => ({ default: m.PaymentBillsPage })))
const LabelPrintModal = lazy(() =>
  import('@/shared/ui/LabelPrintModal').then((m) => ({ default: m.LabelPrintModal })),
)
const StockOperationActions = lazy(() =>
  import('./StockOperations').then((m) => ({ default: m.StockOperationActions })),
)
const StockOperationRegister = lazy(() =>
  import('./StockOperations').then((m) => ({ default: m.StockOperationRegister })),
)
const PartnersDirectory = lazy(() => import('./Partners').then((m) => ({ default: m.PartnersDirectory })))

async function triggerDocumentPrint(
  card: Card,
  kind: 'waybill' | 'bill' | 'default',
  matchedOrg: OrganizationRequisitesRow | null,
) {
  const { printAccountingDocument, resolveDefaultPrintKind } = await import('./printDocuments')
  await printAccountingDocument(card, kind === 'default' ? resolveDefaultPrintKind(card.document) : kind, matchedOrg)
}

function Document({ id, overlayState }: { id: string; overlayState?: unknown }) {
  const location = useLocation()
  const navState = (overlayState ?? location.state) as { documentBackground?: unknown } | null
  const navigate = useNavigate()
  const { can } = usePermissions()
  const registerPath = can(PermissionKeys.Finance.ViewAccounts) ? DOCUMENTS_PATH : '/warehouse/stock'
  const leaveDocument = useCallback(() => {
    if (navState?.documentBackground) navigate(-1)
    else navigate(registerPath, { replace: true })
  }, [navState?.documentBackground, navigate, registerPath])
  const { opened, close: closeModal, onExitTransitionEnd } = useRouteModal(leaveDocument)
  const [operationOpen, setOperationOpen] = useState(false)
  const result = useRegister<Card>('documents/' + id)
  const card = result.data
  const title = card ? (kindName(card.document) || 'Документ') + ' № ' + (card.document.number || card.document.sourceId) : 'Картка документа'
  useOverlayDocumentTitle(title)
  return (
    <AppEditorModal opened={opened} onClose={closeModal} size="wide" className="ledger-editor document-modal"
      closeOnEscape={!operationOpen} closeOnClickOutside={!operationOpen} trapFocus={!operationOpen}
      onExitTransitionEnd={onExitTransitionEnd}
      title={<MetricLabel icon={card ? documentIcon(card.document) : IconFileInvoice}>{title}</MetricLabel>}>
      {card ? <DocumentDetails card={card} documentBackground={navState?.documentBackground} onDialogChange={setOperationOpen} onDeleted={() => {
        window.dispatchEvent(new Event(ACCOUNTING_DOCUMENT_CHANGED))
        closeModal()
      }} reload={() => {
        result.reload()
        window.dispatchEvent(new Event(ACCOUNTING_DOCUMENT_CHANGED))
      }} /> :
        <PageState kind={result.status === 'ready' ? 'empty' : result.status} onRetry={result.reload} />}
    </AppEditorModal>
  )
}

function DocumentDetails({
  card,
  documentBackground,
  reload,
  onDeleted,
  onDialogChange,
}: {
  card: Card
  documentBackground?: unknown
  reload: () => void
  onDeleted: () => void
  onDialogChange: (opened: boolean) => void
}) {
  const { me, permissions } = useAuth()
  const { can } = usePermissions()
  const navigate = useNavigate()
  const cashierOnly = isCashierOnlyUser(me, permissions)
  const canOpenPartner = !cashierOnly && can(PermissionKeys.Finance.ViewAccounts)
  const canOpenProductHistory = !cashierOnly && can(PermissionKeys.Catalog.ViewHistory) && can(PermissionKeys.Catalog.ViewProducts)
  const canOpenCatalogProduct = !cashierOnly && can(PermissionKeys.Catalog.ViewProducts)
  const { document: d, lines, parents, related } = card
  const reqs = useRegister<OrganizationRequisitesRow[]>('organizations/requisites')
  const [labelsOpen, setLabelsOpen] = useState(false)
  const partnerLabel = (d.entityType === 'invoice' && d.kind === 'in') || d.entityType === 'supplierReturn' ? 'Постачальник'
    : (d.entityType === 'invoice' && d.kind === 'out') || d.entityType === 'customerReturn' ? 'Покупець' : 'Контрагент'
  const isNativeInvoice = d.sourceAccount === 'polivalko-native' && ['invoice', 'customerReturn', 'supplierReturn'].includes(d.entityType ?? '')
  const matchedOrg = useMemo(
    () =>
      (reqs.data ?? []).find(
        (o) => (d.organizationId && o.orgId === d.organizationId) || (d.organization && o.title === d.organization),
      ) ?? null,
    [d.organization, d.organizationId, reqs.data],
  )
  const isOutgoing = d.entityType === 'invoice' && d.kind === 'out'
  const isIncoming = d.entityType === 'invoice' && d.kind === 'in'
  const supportsLabels = lines.length > 0 && (isIncoming || isOutgoing || (d.entityType === 'stockOperation' && (d.kind === 'income' || d.kind === 'inventory')))
  const labelItems: LabelPrintItem[] = useMemo(() => {
    if (!labelsOpen) return []
    return lines.map((l) => {
      const ext = l as typeof l & { barcode?: string | null; unit?: string | null; retailPrice?: string | null }
      const retailNum = ext.retailPrice ? Number(String(ext.retailPrice).replace(',', '.')) : null
      const lineNum = l.price ? Number(String(l.price).replace(',', '.')) : null
      // For incoming supplier invoices, ALWAYS prefer retail catalog price so purchase cost is never printed on customer labels.
      const price = isIncoming ? (Number.isFinite(retailNum) ? retailNum : null) : (Number.isFinite(retailNum) ? retailNum : Number.isFinite(lineNum) ? lineNum : null)
      const qty = Number(String(l.quantity ?? '1').replace(',', '.'))
      return {
        id: `${l.position}-${l.sku ?? l.productRef ?? ''}`,
        name: l.product || l.productRef || 'Товар',
        sku: l.sku || l.productRef || '',
        productId: l.catalogId,
        internalCode: l.catalogId ? null : l.productRef,
        article: l.sku ?? null,
        barcode: ext.barcode ?? null,
        price,
        unit: ext.unit ?? 'шт',
        quantity: Number.isFinite(qty) && qty > 0 ? qty : 1,
      }
    })
  }, [isIncoming, labelsOpen, lines])

  function openLabels() {
    setLabelsOpen(true)
    onDialogChange(true)
  }
  function closeLabels() {
    setLabelsOpen(false)
    onDialogChange(false)
  }

  return (
    <Stack gap="sm" className="ledger-workspace ledger-document">
      <section className="ledger-card doc-summary doc-hero">
        <div className="doc-hero-main">
          <div className="doc-hero-meta">
            <DocumentStatus doc={d} />
            <time className="doc-hero-date" dateTime={d.day ?? undefined}>{d.day ?? '—'}</time>
          </div>
          <dl className="doc-hero-facts">
            {d.entityType !== 'stockOperation' && (
              <div>
                <dt>{partnerLabel}</dt>
                <dd>
                  {canOpenPartner ? (
                    <PartnerLink doc={d} chip />
                  ) : d.partnerTitle ? (
                    <TableChip tone="document" value={d.partnerTitle} />
                  ) : d.partnerId ? (
                    <TableChip tone="document" value="Контрагент" />
                  ) : (
                    '—'
                  )}
                </dd>
              </div>
            )}
            <div><dt>Організація</dt><dd>{d.organization || '—'}</dd></div>
            {d.entityType === 'stockOperation' && lines[0]?.store && <div><dt>Склад</dt><dd>{lines[0].store}</dd></div>}
            {d.entityType !== 'stockOperation' && <>
              {d.agreement && <div><dt>Договір</dt><dd>{d.agreement}</dd></div>}
              <div><dt>Оплата</dt><dd>{paymentNames[d.paymentStatus ?? ''] ?? d.paymentStatus ?? '—'}</dd></div>
            </>}
            {d.sourceAccount !== 'polivalko-native' && d.sourceId && d.sourceId !== d.number && (
              <div><dt>Код документа</dt><dd className="doc-code">{d.sourceId}</dd></div>
            )}
          </dl>
        </div>
        <div className="doc-hero-side">
          {!(d.entityType === 'stockOperation' && !d.amount) && (
            <div className="doc-metric">
              <span className="doc-metric-label">Сума документа</span>
              <strong className="doc-metric-value">{money(d.amount, d.currency)}</strong>
            </div>
          )}
          {isOutgoing ? (
            <Menu withinPortal position="bottom-end" shadow="md">
              <Menu.Target>
                <Button size="xs" radius="xl" variant="default" leftSection={<IconPrinter size={14} />} rightSection={<IconChevronDown size={13} />}>
                  Друк
                </Button>
              </Menu.Target>
              <Menu.Dropdown>
                <Menu.Item leftSection={<IconFileInvoice size={14} />} onClick={() => void triggerDocumentPrint(card, 'waybill', matchedOrg)}>
                  Видаткова накладна (A4)
                </Menu.Item>
                <Menu.Item leftSection={<IconQrcode size={14} />} onClick={() => void triggerDocumentPrint(card, 'bill', matchedOrg)}>
                  Рахунок на оплату (з QR НБУ)
                </Menu.Item>
                {supportsLabels ? (
                  <Menu.Item leftSection={<IconBarcode size={14} />} onClick={openLabels}>
                    Етикетки зі штрихкодами
                  </Menu.Item>
                ) : null}
              </Menu.Dropdown>
            </Menu>
          ) : isIncoming || supportsLabels ? (
            <Menu withinPortal position="bottom-end" shadow="md">
              <Menu.Target>
                <Button size="xs" radius="xl" variant="default" leftSection={<IconPrinter size={14} />} rightSection={<IconChevronDown size={13} />}>
                  Друк
                </Button>
              </Menu.Target>
              <Menu.Dropdown>
                <Menu.Item leftSection={<IconFileInvoice size={14} />} onClick={() => void triggerDocumentPrint(card, 'default', matchedOrg)}>
                  {isIncoming ? 'Прибуткова накладна (A4)' : 'Друкувати документ (A4)'}
                </Menu.Item>
                {supportsLabels ? (
                  <Menu.Item leftSection={<IconBarcode size={14} />} onClick={openLabels}>
                    {isIncoming ? 'Етикетки зі штрихкодами за надходженням' : 'Етикетки зі штрихкодами'}
                  </Menu.Item>
                ) : null}
              </Menu.Dropdown>
            </Menu>
          ) : (
            <Button
              size="xs"
              radius="xl"
              variant="default"
              leftSection={<IconPrinter size={14} />}
              onClick={() => void triggerDocumentPrint(card, 'default', matchedOrg)}
            >
              Друкувати
            </Button>
          )}
        </div>
        {labelsOpen ? (
          <Suspense fallback={null}>
            <LabelPrintModal
              opened
              title={isIncoming ? `Етикетки за надходженням № ${d.number || d.sourceId}` : `Етикетки за документом № ${d.number || d.sourceId}`}
              items={labelItems}
              onClose={closeLabels}
            />
          </Suspense>
        ) : null}
      </section>
      {isNativeInvoice && (
        <Suspense fallback={null}>
          <InvoiceActions key={d.id} doc={d} lines={lines} refresh={reload} onDeleted={onDeleted} onDialogChange={onDialogChange} />
        </Suspense>
      )}
      {d.sourceAccount === 'polivalko-native' && d.entityType === 'stockOperation' && (
        <Suspense fallback={null}>
          <StockOperationActions key={d.id} doc={d} refresh={reload} onDeleted={onDeleted} onDialogChange={onDialogChange} />
        </Suspense>
      )}
      {d.partnerRef && !d.partnerId && (
        <Text c="orange">Контрагента з кодом {d.partnerRef} потрібно звірити з довідником.</Text>
      )}
      {lines.length > 0 && (
        <section className="ledger-card doc-lines">
          <header className="ledger-card-head"><h2><MetricLabel icon={IconBox}>Товари</MetricLabel></h2><TableChip value={lines.length} /></header>
          <Grid columns={['№', 'Товар', 'Артикул', 'Склад', 'Кількість', 'Ціна', 'Сума']}>
            {lines.map((l) => {
              const historyUrl =
                l.productRef && canOpenProductHistory
                  ? '/warehouse/product-history?' +
                    new URLSearchParams({ account: d.sourceAccount, productRef: l.productRef })
                  : null
              const historyState = {
                backTo: `${DOCUMENTS_PATH}/${d.id}`,
                backLabel: (kindName(d) || 'Документ') + (d.number ? ` № ${d.number}` : ''),
                ...(documentBackground ? { documentBackground } : {}),
              }
              return (
              <Table.Tr
                key={l.position}
                className={historyUrl ? 'app-row-clickable' : undefined}
                onClick={
                  historyUrl
                    ? (e) => {
                        if (isInteractiveClick(e)) return
                        navigate(historyUrl, { state: historyState })
                      }
                    : undefined
                }
              >
                <Table.Td data-label="№" className="ledger-number">{l.position}</Table.Td>
                <Table.Td>
                  {historyUrl ? (
                    <Link to={historyUrl} state={historyState}>
                      {l.product || l.productRef}
                    </Link>
                  ) : (
                    l.product || l.productRef || '—'
                  )}
                  <ProductCode id={l.catalogId} code={l.catalogId ? null : l.productRef} /><Text c="dimmed" size="xs" className="doc-line-catalog">
                    {l.catalogId ? (
                      canOpenCatalogProduct ? (
                        <Link to={'/catalog/products/' + l.catalogId}>Картка в каталозі</Link>
                      ) : (
                        'Товар каталогу'
                      )
                    ) : (
                      'Історичний товар'
                    )}
                  </Text>
                </Table.Td>
                <Table.Td data-label="Артикул" className="ledger-number">{l.sku || '—'}</Table.Td>
                <Table.Td data-label="Склад">{l.store || '—'}</Table.Td>
                <Table.Td data-label="Кількість" className="ledger-number">{quantityText(l.quantity)}</Table.Td>
                <Table.Td data-label="Ціна" className="ledger-number">{money(l.price)}</Table.Td>
                <Table.Td data-label="Сума" className="ledger-number">{money(l.total, d.currency)}</Table.Td>
              </Table.Tr>
              )
            })}
          </Grid>
        </section>
      )}
      {d.parentRef && (
        <details className="ledger-card doc-disclosure">
          <summary><MetricLabel icon={IconFileInvoice}>Документ-підстава</MetricLabel>
            {parents.length !== 1 && <TableChip tone="warning" value="Потребує звірки" />}<IconChevronDown size={16} /></summary>
          {parents.length === 1 ? <DocTable rows={parents} separateNumber /> : <Text className="ledger-note">Код документа-підстави · {d.parentRef}</Text>}
        </details>
      )}
      <details className="ledger-card doc-disclosure">
        <summary><MetricLabel icon={IconLink}>Пов’язані документи й оплати</MetricLabel><TableChip value={related.length} /><IconChevronDown size={16} /></summary>
        {related.length ? (
          <DocTable rows={related} separateNumber />
        ) : (
          <Text className="ledger-note" c="dimmed">Документів із посиланням на цей запис немає.</Text>
        )}
      </details>
    </Stack>
  )
}

const registerSortOptions = [
  { value: 'day_desc', label: 'Дата: новіші спочатку' },
  { value: 'day_asc', label: 'Дата: старіші спочатку' },
  { value: 'number_asc', label: 'Номер (А → Я)' },
  { value: 'number_desc', label: 'Номер (Я → А)' },
  { value: 'partner_asc', label: 'Контрагент (А → Я)' },
  { value: 'partner_desc', label: 'Контрагент (Я → А)' },
  { value: 'total_desc', label: 'Сума: більші спочатку' },
  { value: 'total_asc', label: 'Сума: менші спочатку' },
]

const validRegisterSorts = new Set(registerSortOptions.map((o) => o.value))

const documentTypeOptions = [
  { value: 'invoice', label: 'Накладна' },
  { value: 'receipt', label: 'Чек' },
  { value: 'customerReturn', label: 'Повернення покупця' },
  { value: 'supplierReturn', label: 'Повернення постачальнику' },
  { value: 'stockOperation', label: 'Складська операція' },
  { value: 'bankPayment', label: 'Банківський платіж' },
  { value: 'cashOrder', label: 'Касовий ордер' },
  { value: 'order', label: 'Замовлення' },
  { value: 'debtAdjustment', label: 'Коригування боргу' },
]
const validDocumentTypes = new Set(documentTypeOptions.map((o) => o.value))
const allDocumentStatusOptions = Object.entries(statusNames).map(([value, label]) => ({ value, label }))

function Register({ section }: { section: string }) {
  const [params, setParams] = useSearchParams()
  const [edit, setEdit] = useState(false)
  const [receiptId, setReceiptId] = useState<string | null>(null)
  const { can } = usePermissions()
  const direction = section === 'incoming' ? 'in' : section === 'outgoing' ? 'out' : null
  const returns = section === 'returns'
  const supplier = section === 'supplier-returns'
  const editableKind = supplier ? 'supplierReturn' : returns ? 'customerReturn' : direction
  const title = supplier ? 'Повернення постачальникам' : returns ? 'Повернення' : direction === 'in' ? 'Прибуткові накладні' : direction === 'out' ? 'Видаткові накладні' : 'Документи'
  const dateRange = normalizeDateRange(params.get('from'), params.get('to'))
  const rawSort = params.get('sort') ?? ''
  const sortValue = validRegisterSorts.has(rawSort) ? rawSort : 'day_desc'
  const rawType = section === 'documents' ? (params.get('type') ?? '') : ''
  const typeValue = validDocumentTypes.has(rawType) ? rawType : ''
  const filter = new URLSearchParams(params)
  filter.delete('source')
  if (dateRange.from) filter.set('from', dateRange.from)
  else filter.delete('from')
  if (dateRange.to) filter.set('to', dateRange.to)
  else filter.delete('to')
  if (sortValue !== 'day_desc') filter.set('sort', sortValue)
  else filter.delete('sort')
  if (typeValue) filter.set('type', typeValue)
  else filter.delete('type')
  if (supplier) filter.set('register', 'supplierReturn')
  else if (returns) filter.set('register', 'customerReturn')
  else if (direction) filter.set('register', direction)
  else filter.delete('register')
  const query = useRegister<Page<Doc>>('documents?' + filter)
  // Drafts waiting to be posted are part of the invoice journal, not a separate workplace queue.
  const drafts = useRegister<Page<Doc>>(
    'documents?' + new URLSearchParams({ register: editableKind ?? 'in', status: 'draft' }),
    !!editableKind,
    { staleTime: 15_000 },
  )
  const draftsOnly = params.get('status') === 'draft'
  const page = Math.max(1, Number(params.get('page')) || 1)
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
  const commitSearch = useCallback(
    (nextQuery: string) => {
      updateParams({ q: nextQuery.trim() || null })
    },
    [updateParams],
  )
  const searchInput = useDebouncedSearch(params.get('q') ?? '', commitSearch, 300)
  function change(key: string, value: string) {
    if (key !== 'page') searchInput.flush()
    updateParams({ [key]: value || null }, key !== 'page')
  }
  const hasFilters = Boolean(searchInput.text.trim() || params.get('q') || dateRange.from || dateRange.to || params.get('status') || typeValue || sortValue !== 'day_desc')
  const createLabel = supplier ? 'Повернення постачальнику' : returns ? 'Оформити повернення' : direction === 'in' ? 'Прийняти товар' : 'Оформити продаж'
  const pager = (
    <Paginator
      page={page}
      pageSize={50}
      totalPages={query.data && Math.ceil(query.data.total / 50)}
      isLoading={query.isFetching}
      onPageChange={(p) => change('page', p > 1 ? String(p) : '')}
      onRefresh={query.reload}
    />
  )
  return (
    <Stack gap="sm" className="ledger-workspace doc-register" data-invoice={direction ?? (supplier ? 'in' : undefined)}>
      <PageHeader title={title} actions={editableKind ? (
        <Group gap="xs" wrap="wrap">
          {(draftsOnly || !!drafts.data?.total) && (
            <Button radius="xl" variant={draftsOnly ? 'filled' : 'default'} leftSection={<IconFilePencil size={16} />}
              aria-pressed={draftsOnly} onClick={() => change('status', draftsOnly ? '' : 'draft')}>
              Чернетки · {drafts.data?.total.toLocaleString('uk-UA') ?? '—'}
            </Button>
          )}
          {can(PermissionKeys.Accounting.Edit) && (
            <Button radius="xl" leftSection={<IconPlus size={16} />} onClick={() => setEdit(true)}>
              {createLabel}
            </Button>
          )}
        </Group>
      ) : undefined} />
      <section className={section === 'documents' ? 'ledger-card document-register-list' : 'ledger-card'} aria-label={title}>
        <FilterBar label="Фільтри документів"
          actions={
            <>
              {hasFilters && (
                <Button
                  variant="subtle"
                  size="xs"
                  aria-label="Скинути фільтри"
                  leftSection={<IconFilterOff size={15} />}
                  onClick={() => {
                    searchInput.clear()
                    updateParams({ q: null, from: null, to: null, status: null, type: null, sort: null, page: null }, false)
                  }}
                >
                  Скинути
                </Button>
              )}
              {query.data && (
                <span className="app-filter-summary">
                  Записів · {query.data.total.toLocaleString('uk-UA')}
                </span>
              )}
              {pager}
            </>
          }
          search={
            <>
              <TextInput
                aria-label="Пошук"
                maxLength={160}
                className="app-filter-wide"
                leftSection={<IconSearch size={16} />}
                rightSection={
                  searchInput.text ? (
                    <CloseButton size="sm" aria-label="Очистити пошук" onClick={searchInput.clear} />
                  ) : undefined
                }
                placeholder={direction === 'in' || supplier ? 'Номер, постачальник, організація' : direction === 'out' ? 'Номер, покупець, організація' : 'Номер, контрагент, організація'}
                value={searchInput.text}
                onChange={(e) => searchInput.changeText(e.currentTarget.value)}
                onKeyDown={(e) => {
                  if (e.key === 'Enter') searchInput.flush()
                }}
              />
              {section === 'documents' && (
                <Select
                  className="doc-filter-select"
                  aria-label="Тип документа"
                  clearable
                  placeholder="Тип документа"
                  data={documentTypeOptions}
                  value={typeValue || null}
                  onChange={(v) => change('type', v ?? '')}
                />
              )}
              <Select
                className="doc-filter-select"
                aria-label="Статус"
                clearable
                placeholder="Статус"
                data={allDocumentStatusOptions}
                value={params.get('status')}
                onChange={(v) => change('status', v ?? '')}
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
              <Select
                className="doc-filter-sort"
                aria-label="Сортування"
                leftSection={<IconArrowsSort size={15} />}
                allowDeselect={false}
                data={registerSortOptions}
                value={sortValue}
                onChange={(v) => change('sort', !v || v === 'day_desc' ? '' : v)}
              />
            </>
          }
        />
        {query.data ? (
          query.data.total
            ? <>
                <DocTable rows={query.data.items} direction={supplier ? 'in' : direction} balanceLabel={supplier ? 'До отримання' : undefined} separateNumber />
                <div className="app-table-bottom-pager">{pager}</div>
              </>
            : <PageState kind="empty" title="Записів за цими умовами немає" />
        ) : (
          <PageState kind={query.status === 'ready' ? 'empty' : query.status} onRetry={query.reload} />
        )}
      </section>
      <Suspense fallback={null}>
        {supplier && edit && !receiptId && <SupplierReceiptPicker onPick={setReceiptId} onClose={() => setEdit(false)} />}
        {supplier && edit && receiptId && <SupplierReturnEditor receiptId={receiptId}
          onClose={() => { setReceiptId(null); setEdit(false) }} onSaved={() => { setReceiptId(null); setEdit(false); query.reload(); drafts.reload() }} />}
        {edit && editableKind && !supplier && (
          <EditRegister
            kind={editableKind}
            onClose={() => setEdit(false)}
            onSaved={() => {
              setEdit(false)
              query.reload()
              drafts.reload()
            }}
          />
        )}
      </Suspense>
    </Stack>
  )
}

export function AccountingReturnsPage({ supplier = false }: { supplier?: boolean } = {}) {
  return <div className="accounting-register"><Register section={supplier ? 'supplier-returns' : 'returns'} /></div>
}

const accountingFallback = <PageState kind="loading" />

export default function AccountingPage() {
  const overlay = useContext(OverlayRouteContext)
  const pathname = useLocation().pathname
  const { id: paramId } = useParams()
  const section = pathname.split('/')[2]

  if (overlay?.section === 'documents') return <Document key={overlay.id} id={overlay.id} overlayState={overlay.state} />
  if (overlay?.section === 'partners') {
    return (
      <Suspense fallback={null}>
        <PartnersDirectory id={overlay.id} overlayState={overlay.state} />
      </Suspense>
    )
  }
  if (section === 'documents' && paramId) return <Document key={paramId} id={paramId} />
  if (section === 'partners' && paramId) {
    return (
      <Suspense fallback={accountingFallback}>
        <PartnersDirectory id={paramId} />
      </Suspense>
    )
  }

  if (section === 'partners') return <Suspense fallback={accountingFallback}><PartnersDirectory /></Suspense>
  if (section === 'invoices') return <div className="accounting-register"><Suspense fallback={accountingFallback}><PaymentBillsPage /></Suspense></div>
  if (section === 'accounts') return <div className="accounting-register"><Suspense fallback={accountingFallback}><MoneyAccountsPage /></Suspense></div>
  if (section === 'expenses') return <div className="accounting-register"><Suspense fallback={accountingFallback}><ExpensesPage /></Suspense></div>
  if (section === 'organizations' || section === 'tax-profiles' || section === 'tax-income')
    return <div className="accounting-register"><Suspense fallback={accountingFallback}><OrganizationsPage /></Suspense></div>
  if (section === 'payments') return <div className="accounting-register"><Suspense fallback={accountingFallback}><Workplace /></Suspense></div>
  if (section === 'stock') return <div className="accounting-register"><Suspense fallback={accountingFallback}><WarehouseBalances /></Suspense></div>
  if (section === 'inventory') return <div className="accounting-register"><Suspense fallback={accountingFallback}><InventoryPage /></Suspense></div>
  if (section === 'income' || section === 'write-offs' || section === 'transfers') {
    const kind = section === 'income' ? 'income' : section === 'write-offs' ? 'writeOff' : 'transfer'
    return <div className="accounting-register"><Suspense fallback={accountingFallback}><StockOperationRegister key={section} kind={kind} /></Suspense></div>
  }
  if (section === 'product-history')
    return (
      <div className="accounting-register">
        <Suspense fallback={accountingFallback}>
          <ProductHistory />
        </Suspense>
      </div>
    )
  if (section === 'balances') return <div className="accounting-register"><Suspense fallback={accountingFallback}><Balances /></Suspense></div>
  return (
    <div className="accounting-register">
      <Register key={section} section={section} />
    </div>
  )
}
