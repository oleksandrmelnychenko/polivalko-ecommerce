import { ProductCode, ProductMeta } from '@/shared/ui/ProductCode'
import { Alert, Button, Checkbox, Group, Modal, Select, Stack, Table, Text, TextInput, Title } from '@mantine/core'
import { IconCopy, IconRotateClockwise, IconTrash, IconTruckDelivery } from '@tabler/icons-react'
import { lazy, Suspense, useContext, useMemo, useState, type FormEvent } from 'react'
import { Link, useLocation } from 'react-router-dom'
import type { components } from '@polivalko/shared/api/schema'
import { usePermissions } from '@/features/auth'
import { PermissionKeys } from '@/shared/auth/permissionKeys'
import { problemMessage } from '@/shared/api/problem'
import { smartOptionsFilter } from '@/shared/lib/smartSelect'
import { AppDateInput } from '@/shared/ui/AppDateInput'
import { notifySuccess } from '@/shared/ui/notify'
import { PageState } from '@/shared/ui/PageState'
import { DocumentLink, OverlayRouteContext } from '@/shared/ui/DocumentLink'
import { Grid } from './RegisterTable'
import { formatKopecks, money, remove, save, useRegister, type Doc, type Card } from './api'
import { SupplierReturnEditor, SupplierReturnHistory } from './SupplierReturnEditor'
import { conflictsWithShopReservation } from './lib/stockImpact'
import { changedReturnAmount, supplierSelection, type SupplierReturn, type SupplierReceipt } from './lib/supplierReturn'
import { groupMoneyAccountOptions, sortMoneyAccounts, type MoneyAccountRow } from './MoneyAccounts'

const EditRegister = lazy(() => import('./EditRegister').then((m) => ({ default: m.EditRegister })))
const DropshipModal = lazy(() => import('./DropshipModal').then((m) => ({ default: m.DropshipModal })))
const SupplierPaperForm = lazy(() => import('./SupplierPaperForm').then((m) => ({ default: m.SupplierPaperForm })))

const kyivDateFmt = new Intl.DateTimeFormat('sv-SE', { timeZone: 'Europe/Kyiv' })

const amount = (value: string) => money(value, 'UAH')
const qtyFmt = new Intl.NumberFormat('uk-UA', { maximumFractionDigits: 3 })
const STOCK_SHORTAGE_RE = /недостатньо|бракує|залишк/iu
const OPENING_BALANCE_RE = /початковому залишку/iu
const isStockShortageError = (status: number, message: string) =>
  (status === 409 || /недостатньо/iu.test(message))
  && STOCK_SHORTAGE_RE.test(message)
  && !OPENING_BALANCE_RE.test(message)
type ImpactLine = components['schemas']['InvoiceState']['stock'][number] & {
  reservedQuantity?: number | null
  firstMovement?: boolean
  unlinkedFromShop?: boolean
}
type State = Omit<components['schemas']['InvoiceState'], 'stock'> & {
  stock: ImpactLine[]
  offsetTotal?: string
  automaticOffsetTotal?: string
  pairedDropshipCount?: number
  hasFiscalReceipt?: boolean
  linkedOrderNumber?: string | null
  hasPostedCustomerReturns?: boolean
  pairedDropshipOutgoingNumber?: string | null
}
type PaymentItem = State['payments'][number]
type DuplicateReceipt = { id: string; number: string }
type DuplicateReview = { duplicateToken: string; duplicateInvoices: DuplicateReceipt[] }

export function InvoiceActions({
  doc,
  lines,
  refresh,
  onDeleted,
  onDialogChange,
}: {
  doc: Doc
  lines: Card['lines']
  refresh: () => void
  onDeleted?: () => void
  onDialogChange: (opened: boolean) => void
}) {
  const location = useLocation()
  const overlay = useContext(OverlayRouteContext)
  const navState = (overlay?.state ?? location.state) as { documentBackground?: unknown } | null
  const documentBackground = navState?.documentBackground
  const url = 'documents/' + doc.id
  const query = useRegister<State>(url + '/operations')
  const purchase = doc.kind === 'in'
  const supplier = doc.entityType === 'supplierReturn'
  const operationUrl = supplier ? 'supplier-returns/' + doc.id : url
  const recovery = useRegister<SupplierReturn>(operationUrl, supplier)
  const receiptId = supplier ? recovery.data?.receiptId : purchase && doc.status === 'posted' ? doc.id : undefined
  const source = useRegister<SupplierReceipt>('documents/' + receiptId + '/supplier-returns', Boolean(receiptId))
  const [action, updateAction] = useState<'post' | 'pay' | 'edit' | 'copy' | 'delete' | 'unpost' | 'newSupplierReturn' | 'paper' | 'dropship' | null>(null)
  const [handed, setHanded] = useState(false)
  const [reviewedRevision, setReviewedRevision] = useState('')
  const revision = (supplier ? recovery.data : query.data)?.revision ?? ''
  const [deleteRevision, setDeleteRevision] = useState('')
  const [reversingPayment, setReversingPayment] = useState<PaymentItem | null>(null)
  const [duplicate, setDuplicate] = useState<(DuplicateReview & { revision: string }) | null>(null)
  const [separateDelivery, setSeparateDelivery] = useState(false)
  function setAction(next: typeof action) {
    if (next === 'delete') setDeleteRevision(revision)
    if (next === 'post' && supplier) {
      setReviewedRevision(revision)
      source.reload()
    }
    setHanded(false)
    setDuplicate(null)
    setSeparateDelivery(false)
    updateAction(next)
    onDialogChange(next !== null || reversingPayment !== null)
    setError('')
    setStockShortageError(false)
  }
  function openReversePayment(payment: PaymentItem | null) {
    setReversingPayment(payment)
    onDialogChange(action !== null || payment !== null)
    setError('')
    setStockShortageError(false)
  }
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const [stockShortageError, setStockShortageError] = useState(false)
  const { can } = usePermissions()
  const fullRegister = can(PermissionKeys.Finance.ViewAccounts)
  const canEditAccounting = can(PermissionKeys.Accounting.Edit)
  const canLinkShop = can(PermissionKeys.Catalog.RunImport)
  const [linkUnlinkedToShop, setLinkUnlinkedToShop] = useState(true)
  if (!query.data) return <PageState kind={query.status === 'ready' ? 'empty' : query.status} onRetry={query.reload} />
  const state = query.data
  const isReturn = doc.entityType === 'customerReturn' || doc.kind === 'customerReturn'
  if (supplier && !recovery.data) return <PageState kind={recovery.status === 'ready' ? 'empty' : recovery.status} onRetry={recovery.reload} />
  const negative = state.stock.some((item) => item.after < 0)
  const reservedConflicts = state.stock.filter(conflictsWithShopReservation)
  const reservedConflict = reservedConflicts.length > 0
  const unopened = state.stock.filter((item) => item.firstMovement)
  const unlinked = purchase ? state.stock.filter((item) => item.unlinkedFromShop) : []
  const openingWarning = unopened.length > 0 && (
    <Alert color="orange" title="Спершу введіть початковий залишок">
      {unopened.length === 1
        ? <>Товар «{unopened[0].title}» ще не має руху</>
        : <>Товари {unopened.map((l) => '«' + l.title + '»').join(', ')} ще не мають руху</>} на складі {state.store}. Після
      проведення ввести для {unopened.length === 1 ? 'нього' : 'них'} початковий залишок уже не вийде, і склад покаже лише кількість із цієї операції.
      Якщо товар уже лежав на полиці, спершу введіть початковий залишок у «Склад → Залишки».
    </Alert>
  )
  const reservedWarning = reservedConflict && (
    <Alert color="orange" title="Конфлікт із резервом інтернет-магазину">
      Після проведення залишок стане меншим за зарезервовану кількість для{' '}
      {reservedConflicts.map((l) => `«${l.title}» (залишиться ${qtyFmt.format(l.after)}, у резерві ${qtyFmt.format(l.reservedQuantity ?? 0)})`).join(', ')}.
    </Alert>
  )
  const close = () => {
    if (!busy) {
      setAction(null)
      setReversingPayment(null)
      onDialogChange(false)
      setError('')
      setStockShortageError(false)
    }
  }
  function reloadOperations() {
    query.reload()
    if (supplier) recovery.reload()
    if (receiptId) source.reload()
  }
  async function submit(path: string, body?: unknown) {
    if (busy) return
    setBusy(true)
    setError('')
    setStockShortageError(false)
    try {
      const result = await save((path === 'post' ? operationUrl : url) + '/' + path, body)
      if (!result.response.ok) {
        const conflict = result.error as (DuplicateReview & { code?: string }) | undefined
        setSeparateDelivery(false)
        if (path === 'post' && result.response.status === 409 && conflict?.code === 'accounting.duplicate_purchase_receipt'
          && typeof conflict.duplicateToken === 'string' && Array.isArray(conflict.duplicateInvoices) && conflict.duplicateInvoices.length) {
          setDuplicate({ ...conflict, revision: state.revision })
        } else {
          setDuplicate(null)
          const msg = problemMessage(result.error, 'Не вдалося зберегти операцію.')
          setError(msg)
          setStockShortageError(path === 'post' && !purchase && !isReturn && !supplier && isStockShortageError(result.response.status, msg))
        }
        setHanded(false)
        reloadOperations()
        if (result.response.status === 409 || result.response.status === 404) refresh()
        return
      }
      setAction(null)
      onDialogChange(false)
      reloadOperations()
      refresh()
    } catch {
      setError('Немає зв’язку. Повторіть дію, коли з’єднання відновиться.')
    } finally {
      setBusy(false)
    }
  }
  async function deleteDraft() {
    if (busy) return
    setBusy(true)
    setError('')
    try {
      const result = await remove((supplier ? operationUrl : 'drafts/' + doc.id) + '?expectedRevision=' + encodeURIComponent(deleteRevision))
      if (!result.response.ok) {
        setError(problemMessage(result.error, 'Не вдалося видалити чернетку.'))
        reloadOperations()
        return
      }
      notifySuccess('Чернетку видалено.')
      setAction(null)
      onDialogChange(false)
      onDeleted?.()
    } catch {
      setError('Немає зв’язку. Повторіть дію, коли з’єднання відновиться.')
    } finally {
      setBusy(false)
    }
  }
  async function unpostDocument() {
    if (busy) return
    setBusy(true)
    setError('')
    try {
      const result = await save(operationUrl + '/unpost')
      if (!result.response.ok) {
        setError(problemMessage(result.error, 'Не вдалося скасувати проведення.'))
        reloadOperations()
        if (result.response.status === 409) refresh()
        return
      }
      notifySuccess('Проведення скасовано.')
      setAction(null)
      onDialogChange(false)
      reloadOperations()
      refresh()
    } catch {
      setError('Немає зв’язку. Повторіть дію, коли з’єднання відновиться.')
    } finally {
      setBusy(false)
    }
  }
  async function reversePayment() {
    if (busy || !reversingPayment) return
    setBusy(true)
    setError('')
    try {
      const result = await remove('payments/' + reversingPayment.id)
      if (!result.response.ok) {
        if (result.response.status === 404) {
          openReversePayment(null)
          setError('Цю оплату вже скасовано. Перевірте поточний залишок за документом.')
          refresh()
        } else {
          setError(problemMessage(result.error, 'Не вдалося скасувати оплату.'))
        }
        query.reload()
        return
      }
      notifySuccess('Оплату скасовано.')
      openReversePayment(null)
      query.reload()
      refresh()
    } catch {
      setError('Немає зв’язку. Повторіть дію, коли з’єднання відновиться.')
    } finally {
      setBusy(false)
    }
  }
  const draft = state.status === 'draft'
  const posted = state.status === 'posted'
  // Invoice state serializes both settlement totals with exactly two decimal places.
  const offsetKopecks = BigInt((state.offsetTotal ?? '0.00').replace('.', ''))
  const paymentKopecks = BigInt(state.paid.replace('.', '')) - offsetKopecks
  const autoOffsetKopecks = BigInt((state.automaticOffsetTotal ?? '0.00').replace('.', ''))
  const hasSettlements = state.payments.length > 0 || offsetKopecks > autoOffsetKopecks
  const hasPostedReturns = purchase && source.data?.returns.some(r => r.status === 'posted')
  const returnSelection = supplier && draft && recovery.data && source.data
    ? supplierSelection(source.data.lines, Object.fromEntries(recovery.data.lines.map(l => [l.position, String(l.quantity)]))) : null
  const changedAmount = supplier && draft && recovery.data && source.data
    ? changedReturnAmount(source.data.lines, recovery.data.lines) : null
  const futureHandover = supplier && Boolean(recovery.data && recovery.data.day > kyivDateFmt.format(new Date()))
  const returnBlocked = supplier && (futureHandover || !returnSelection || returnSelection.invalid || Boolean(returnSelection.shortage)
    || changedAmount !== null || !handed || reviewedRevision !== revision
    || source.isFetching || source.status !== 'ready' || source.data?.status !== 'posted')
  const canReversePayment = fullRegister && posted && can(PermissionKeys.Accounting.Post)
  const supplierContext = recovery.data && <div>
    <DocumentLink id={recovery.data.receiptId}>Прибуткова накладна № {recovery.data.receiptNumber}</DocumentLink>
    <Text size="sm">Причина повернення · {recovery.data.reason}</Text>
    <Text size="sm" c="dimmed">Чернетку створив(ла) {recovery.data.createdBy} · {auditDate(recovery.data.createdAt)}</Text>
    {recovery.data.postedAt && <Text size="sm" c="dimmed">Проведення · {recovery.data.postedBy} · {auditDate(recovery.data.postedAt)}</Text>}
    {recovery.data.cancelledAt && <Text size="sm" c="dimmed">Скасування · {recovery.data.cancelledBy} · {auditDate(recovery.data.cancelledAt)}</Text>}
  </div>
  const canCopyOutgoing = !purchase && !isReturn && !supplier && canEditAccounting && Boolean(doc.partnerId) && lines.some((l) => Boolean(l.productRef))
  const copyTemplate = canCopyOutgoing && doc.partnerId ? {
    org: state.orgId,
    store: state.storeId,
    partner: { id: doc.partnerId, title: doc.partnerTitle ?? '' },
    lines: lines
      .filter((l) => Boolean(l.productRef))
      .map((l) => ({
        productId: l.productRef!,
        title: l.product || l.sku || '',
        quantity: l.quantity ?? '1',
        price: l.price ?? '0',
      })),
  } : undefined

  if (state.status === 'cancelled') {
    return (
      <Stack>
        {supplierContext}
        <Group justify="space-between" wrap="wrap">
          <Text c="dimmed">
            {state.offerReservation ? 'Чернетку скасовано після зняття резерву клієнта.' : 'Документ скасовано.'}
          </Text>
          {canCopyOutgoing && (
            <Button variant="default" size="xs" leftSection={<IconCopy size={14} />} onClick={() => setAction('copy')}>
              Створити копію (чернетку)
            </Button>
          )}
        </Group>
        {action === 'copy' && copyTemplate && (
          <Suspense fallback={null}>
            <EditRegister
              kind="out"
              template={copyTemplate}
              onClose={close}
              onSaved={() => {
                setAction(null)
                onDialogChange(false)
                refresh()
              }}
            />
          </Suspense>
        )}
        {((action && action !== 'copy') || reversingPayment) && <Modal opened onClose={close} title="Документ уже скасовано">
          <Stack>
            <Alert color="orange">Облікову дію не виконано. Проведення документа вже скасовано.</Alert>
            <Button variant="default" onClick={close}>Закрити</Button>
          </Stack>
        </Modal>}
      </Stack>
    )
  }
  return (
    <Stack className="invoice-operation" gap="md">
      {supplierContext}
      {error && !action && !reversingPayment && <Alert color="orange">{error}</Alert>}
      {state.provisionalPurchase && <Text size="sm">{state.supplierInvoiceNumber
        ? 'Накладна постачальника № ' + state.supplierInvoiceNumber + ' від ' + state.supplierInvoiceDay
        : 'Очікується накладна постачальника. Вартість приймання попередня.'}</Text>}
      <Suspense fallback={null}>
        {action === 'paper' && <SupplierPaperForm id={doc.id} revision={state.revision} lines={lines} close={close}
          saved={() => { close(); reloadOperations(); refresh() }} />}
        {action === 'dropship' && <DropshipModal documentId={doc.id} onClose={close}
          onPosted={() => { close(); reloadOperations(); refresh() }} />}
      </Suspense>
      <Group justify="space-between" wrap="wrap">
        <div>
          <Text size="sm" c="dimmed">
            {state.store}
          </Text>
          <Title order={3}>
            {draft ? 'Підготовка до проведення' : supplier ? 'Розрахунки з постачальником' : isReturn ? 'Повернення коштів' : 'Оплата накладної'}
          </Title>
        </div>
        <Group gap="xs" wrap="wrap">
          {posted && state.provisionalPurchase && !state.supplierInvoiceNumber && can(PermissionKeys.Accounting.Post) &&
            <Button onClick={() => setAction('paper')}>Зареєструвати накладну постачальника</Button>}
          {posted && purchase && can(PermissionKeys.Accounting.Edit) && (
            <Button variant="light" onClick={() => setAction('newSupplierReturn')}>Повернути постачальнику</Button>
          )}
          {draft && can(PermissionKeys.Accounting.Edit) && (
            <>
              <Button variant="default" onClick={() => setAction('edit')}>
                Редагувати
              </Button>
              {(fullRegister || !supplier) && <Button variant="light" color="red" leftSection={<IconTrash size={15} />} onClick={() => setAction('delete')}>
                Видалити чернетку
              </Button>}
            </>
          )}
          {draft && !purchase && !isReturn && !supplier && can(PermissionKeys.Accounting.Edit) && can(PermissionKeys.Accounting.Post) && !state.offerReservation && (
            <Button
              variant={negative ? 'light' : 'default'}
              color={negative ? 'teal' : undefined}
              leftSection={<IconTruckDelivery size={15} />}
              onClick={() => setAction('dropship')}
            >
              Пряма поставка / дозакупівля
            </Button>
          )}
          {draft && can(PermissionKeys.Accounting.Post) && (
            <Button onClick={() => setAction('post')}>Перевірити й провести</Button>
          )}
          {posted && canCopyOutgoing && (
            <Button variant="default" leftSection={<IconCopy size={15} />} onClick={() => setAction('copy')}>
              Створити копію
            </Button>
          )}
          {fullRegister && posted && can(PermissionKeys.Accounting.Post) && (
            <Button variant="light" color="orange" leftSection={<IconRotateClockwise size={15} />} onClick={() => setAction('unpost')}>
              Скасувати проведення
            </Button>
          )}
          {fullRegister && posted && Number(state.due) > 0 && can(PermissionKeys.Accounting.Pay) && (
            <Button onClick={() => setAction('pay')}>
              {supplier ? 'Зареєструвати надходження' : isReturn ? 'Зареєструвати повернення коштів' : purchase ? 'Зареєструвати виплату' : 'Зареєструвати оплату'}
            </Button>
          )}
          {fullRegister && posted && supplier && Number(state.due) > 0 && doc.partnerId && can(PermissionKeys.Accounting.Pay) && (
            <Button
              component={Link}
              variant="light"
              to={'/finance/partners/' + doc.partnerId + '?section=balances&receivable=' + doc.id}
              state={documentBackground ? { documentBackground } : undefined}
            >
              Взаємозалік із постачальником
            </Button>
          )}
        </Group>
      </Group>
      {purchase && source.data && <SupplierReturnHistory receipt={source.data} />}
      {state.offerReservation && <Text size="sm">
        {draft ? 'Під час проведення буде списано резерв' : 'Списано резерв'} клієнта {doc.partnerTitle} · {state.offerReservation.quantity.toLocaleString('uk-UA')} {state.offerReservation.unit}
      </Text>}
      {draft && openingWarning}
      {draft && reservedWarning}
      {draft && purchase && unlinked.length > 0 && (
        <Alert color="blue" variant="light">
          {unlinked.length === 1
            ? `Товар «${unlinked[0].title}» ще не прив’язаний до жодного складу вітрини.`
            : `${unlinked.length} товари ще не прив’язані до жодного складу вітрини.`}{' '}
          Під час проведення їх можна одразу підключити до складу «{state.store}», щоб залишок оновився на сайті.
        </Alert>
      )}
      <div className="invoice-totals">
        <div>
          <span>{supplier || isReturn ? 'Сума повернення' : 'Сума накладної'}</span>
          <strong>{amount(state.total)}</strong>
        </div>
        <div>
          <span>{supplier ? 'Отримано від постачальника' : isReturn ? 'Повернуто клієнту' : purchase ? 'Сплачено постачальнику' : 'Отримано від клієнта'}</span>
          <strong>{draft ? '—' : formatKopecks(paymentKopecks)}</strong>
        </div>
        {!draft && autoOffsetKopecks > 0n && (
          <div><span>Зараховано за поверненням до закупівлі</span><strong>{formatKopecks(autoOffsetKopecks)}</strong></div>
        )}
        {!draft && offsetKopecks > autoOffsetKopecks && (
          <div>
            <span>Зараховано взаємозаліком</span>
            <strong>{formatKopecks(offsetKopecks - autoOffsetKopecks)}</strong>
          </div>
        )}
        <div>
          <span>{supplier ? 'До отримання від постачальника' : isReturn ? 'До повернення клієнту' : purchase ? 'До сплати' : 'До отримання'}</span>
          <strong>{state.due == null ? 'Після проведення' : amount(state.due)}</strong>
        </div>
      </div>
      {state.payments.length > 0 && (
        <Grid columns={['Дата', 'Спосіб', 'Каса або рахунок', 'Номер платіжного документа', 'Сума', ...(canReversePayment ? ['Дії'] : [])]}>
          {state.payments.map((p) => (
            <Table.Tr key={p.id}>
              <Table.Td>{p.day}</Table.Td>
              <Table.Td>{p.method === 'cash' ? 'Готівка' : 'Банк'}</Table.Td>
              <Table.Td>{p.accountTitle}</Table.Td>
              <Table.Td>{p.reference || '—'}</Table.Td>
              <Table.Td>{amount(p.amount)}</Table.Td>
              {canReversePayment && (
                <Table.Td>
                  <Button
                    size="compact-xs"
                    variant="subtle"
                    color="red"
                    leftSection={<IconRotateClockwise size={13} />}
                    onClick={() => openReversePayment(p)}
                  >
                    Скасувати
                  </Button>
                </Table.Td>
              )}
            </Table.Tr>
          ))}
        </Grid>
      )}
      <details>
        <summary>{draft ? 'Очікуваний рух запасів' : 'Рух запасів під час проведення'}</summary>
        <Impact state={state} />
      </details>
      <Modal
        opened={action === 'post'}
        onClose={close}
        title={supplier ? 'Передача товару постачальнику' : isReturn ? 'Повернення від покупця на склад' : purchase ? 'Приймання на склад' : 'Відвантаження зі складу'}
        size="lg"
      >
        <Stack>
          <Text fw={600}>
            {state.store} · № {doc.number}
          </Text>
          <Impact state={state} />
          <Text>
            {supplier ? 'Вартість товарів до передачі' : (isReturn ? 'До повернення клієнту' : purchase ? 'До сплати постачальнику' : 'До отримання від клієнта') + ' після проведення'} · {amount(state.total)}
          </Text>
          {supplier && <>
            <Text size="sm">Проведення спише товари зі складу. Сума спочатку погасить борг за первинною поставкою. Залишок можна отримати від постачальника або зарахувати проти іншого боргу.</Text>
            {source.data && recovery.data && <Grid columns={['Позиція поставки', 'До передачі', 'Можна повернути за поставкою']}>
              {recovery.data.lines.map(line => {
                const original = source.data?.lines.find(item => item.position === line.position)
                return <Table.Tr key={line.position}><Table.Td>№ {line.position} · {original?.title}<ProductMeta id={original?.productId} sku={original?.sku} /></Table.Td>
                  <Table.Td>{qtyFmt.format(line.quantity)}</Table.Td><Table.Td>{original ? qtyFmt.format(original.remainingQuantity) : '—'}</Table.Td></Table.Tr>
              })}
            </Grid>}
            <Checkbox checked={handed} onChange={e => setHanded(e.currentTarget.checked)} disabled={busy} label="Товар передано постачальнику або перевізнику" />
            {futureHandover && <Alert color="orange">Дата повернення ще не настала за київським часом. Проведіть повернення у день фактичної передачі або виправте дату в чернетці.</Alert>}
            {reviewedRevision !== revision && <Alert color="orange">Чернетку змінили. Закрийте підтвердження й перевірте оновлений документ.</Alert>}
            {changedAmount && <Alert color="orange">
              Сума рядка {changedAmount.position} змінилася з {formatKopecks(changedAmount.previous)} до {formatKopecks(changedAmount.current)}. Перевірте й повторно збережіть чернетку.
            </Alert>}
            {returnSelection?.invalid && <Alert color="orange">Кількість для повернення змінилася. Відредагуйте чернетку за актуальним залишком поставки.</Alert>}
            {returnSelection?.shortage && <Alert color="orange">Вільного залишку товару «{returnSelection.shortage.title}» недостатньо для передачі.</Alert>}
            {source.status === 'error' && <Button variant="subtle" onClick={source.reload}>Повторити завантаження поставки</Button>}
          </>}
          {openingWarning}
          {reservedWarning}
          {purchase && unlinked.length > 0 && (
            canLinkShop ? (
              <Checkbox
                checked={linkUnlinkedToShop}
                disabled={busy}
                onChange={(e) => setLinkUnlinkedToShop(e.currentTarget.checked)}
                label={`Прив’язати непідключені товари (${unlinked.length}) до вітрини складу «${state.store}»`}
                description="Одразу синхронізує новий складський залишок цих товарів із вітриною інтернет-магазину."
              />
            ) : (
              <Alert color="blue" variant="light">
                {unlinked.length} товар(ів) не прив’язано до складу вітрини — їхній залишок на сайті не зміниться, доки склад не підключить адміністратор.
              </Alert>
            )
          )}
          {negative && (
            <Alert color="orange">
              <Stack gap="xs">
                <Text size="sm">На цьому складі бракує товару. Перевірте склад і надходження.</Text>
                {!purchase && !isReturn && !supplier && !stockShortageError && canEditAccounting && can(PermissionKeys.Accounting.Post) && !state.offerReservation && (
                  <Group gap="xs">
                    <Button
                      size="xs"
                      variant="light"
                      color="teal"
                      leftSection={<IconTruckDelivery size={14} />}
                      onClick={() => setAction('dropship')}
                    >
                      Замовити у постачальника
                    </Button>
                  </Group>
                )}
              </Stack>
            </Alert>
          )}
          {duplicate && (
            <Alert color="orange" title="Знайдено попереднє приймання">
              <Stack gap="xs">
                <Text size="sm">Якщо ці товари вже прийняли, відкрийте попередній документ. Для приймання без накладної в ньому є дія «Зареєструвати накладну постачальника».</Text>
                {duplicate.duplicateInvoices.map(invoice => (
                  <DocumentLink key={invoice.id} id={invoice.id} target="_blank" rel="noreferrer">
                    Накладна № {invoice.number} · {invoice.id.slice(0, 8)}
                  </DocumentLink>
                ))}
                <Checkbox checked={separateDelivery} disabled={busy} onChange={e => setSeparateDelivery(e.currentTarget.checked)}
                  label="Підтверджую, що це окрема фактична поставка" />
                {duplicate.revision !== state.revision && <Text size="sm">Чернетку змінили. Закрийте вікно й перегляньте актуальні позиції.</Text>}
              </Stack>
            </Alert>
          )}
          {error && (
            <Alert color="red">
              <Stack gap="xs">
                <Text size="sm">{error}</Text>
                {stockShortageError && canEditAccounting && !purchase && !isReturn && !supplier && can(PermissionKeys.Accounting.Post) && !state.offerReservation && (
                  <Group gap="xs">
                    <Button
                      size="xs"
                      variant="light"
                      color="teal"
                      leftSection={<IconTruckDelivery size={14} />}
                      onClick={() => setAction('dropship')}
                    >
                      Замовити у постачальника
                    </Button>
                  </Group>
                )}
              </Stack>
            </Alert>
          )}
          <Group justify="end">
            <Button variant="default" onClick={close} disabled={busy}>
              Закрити
            </Button>
            <Button
              disabled={negative || reservedConflict || !draft || returnBlocked || Boolean(duplicate && (!separateDelivery || duplicate.revision !== state.revision))}
              loading={busy}
              onClick={() => submit('post', supplier ? { revision: reviewedRevision } : { revision: state.revision, linkUnlinkedToShop: purchase && unlinked.length > 0 && canLinkShop && linkUnlinkedToShop,
                reviewedDuplicateToken: duplicate?.duplicateToken })}
            >
              {duplicate ? 'Провести окрему поставку' : supplier || isReturn ? 'Провести повернення' : 'Провести накладну'}
            </Button>
          </Group>
        </Stack>
      </Modal>
      <Modal opened={action === 'delete'} onClose={close} title="Видалити чернетку?" size="sm">
        <Stack>
          <Text size="sm">
            Чернетку № {doc.number || doc.sourceId} буде видалено без можливості відновлення.
          </Text>
          {(error || deleteRevision !== revision) && <Alert color="red">{error || 'Чернетку змінили. Закрийте підтвердження й перегляньте актуальні позиції.'}</Alert>}
          <Group justify="end">
            <Button variant="default" onClick={close} disabled={busy}>
              Скасувати
            </Button>
            <Button color="red" loading={busy} disabled={deleteRevision !== revision} onClick={deleteDraft}>
              Видалити чернетку
            </Button>
          </Group>
        </Stack>
      </Modal>
      <Modal opened={action === 'unpost'} onClose={close} title="Скасувати проведення?" size="md">
        <Stack>
          <Text size="sm">
            Проведення документа № {doc.number || doc.sourceId} буде скасовано, а складські залишки повернуться до попереднього стану.
          </Text>
          {Boolean(state.pairedDropshipCount && state.pairedDropshipCount > 0) && (
            <Alert color="blue" variant="light">
              Разом із видатковою автоматично скасуються пов’язані прибуткові прямої поставки ({state.pairedDropshipCount} шт.) та відновляться залишки у прайсах постачальників.
            </Alert>
          )}
          {state.pairedDropshipOutgoingNumber && (
            <Alert color="orange">
              Цю прибуткову створено в парі з видатковою прямої поставки № {state.pairedDropshipOutgoingNumber}. Скасуйте проведення видаткової накладної — парна прибуткова скасується автоматично.
            </Alert>
          )}
          {state.hasPostedCustomerReturns && (
            <Alert color="orange">
              За цією накладною є проведені повернення від покупця. Спочатку скасуйте їх проведення.
            </Alert>
          )}
          {state.linkedOrderNumber && (
            <Alert color="orange">
              Цей продаж прив’язано до замовлення № {state.linkedOrderNumber}. Оформіть повернення через «Касу», щоб коректно обробити замовлення.
            </Alert>
          )}
          {state.hasFiscalReceipt && !state.linkedOrderNumber && (
            <Alert color="orange">
              За цим продажем видано фіскальний чек Checkbox. Якщо клієнт повертає товар, оформіть фіскальне повернення в розділі «Каса» замість скасування проведення документа.
            </Alert>
          )}
          {hasSettlements && (
            <Alert color="orange">
              У документа є зареєстровані оплати або взаємозаліки. Спочатку скасуйте їх, інакше проведення документа не можна буде скасувати.
            </Alert>
          )}
          {hasPostedReturns && <Alert color="orange">Спочатку скасуйте проведені повернення постачальнику за цією поставкою.</Alert>}
          {supplier && autoOffsetKopecks > 0n && <Text size="sm">Автоматичний залік за первинною поставкою буде скасовано разом із поверненням.</Text>}
          {error && <Alert color="red">{error}</Alert>}
          <Group justify="end">
            <Button variant="default" onClick={close} disabled={busy}>
              Назад
            </Button>
            <Button
              color="orange"
              loading={busy}
              disabled={
                hasSettlements
                || hasPostedReturns
                || Boolean(state.pairedDropshipOutgoingNumber)
                || Boolean(state.hasPostedCustomerReturns)
                || Boolean(state.linkedOrderNumber)
                || (purchase && autoOffsetKopecks > 0n)
              }
              onClick={unpostDocument}
            >
              Скасувати проведення
            </Button>
          </Group>
        </Stack>
      </Modal>
      <Modal opened={reversingPayment !== null} onClose={close} title="Скасувати оплату?" size="sm">
        <Stack>
          {reversingPayment && (
            <Text size="sm">
              Скасувати платіж на суму <b>{amount(reversingPayment.amount)}</b> від {reversingPayment.day} ({reversingPayment.reference})? Залишок боргу за документом перерахується автоматично.
            </Text>
          )}
          {error && <Alert color="red">{error}</Alert>}
          <Group justify="end">
            <Button variant="default" onClick={close} disabled={busy}>
              Назад
            </Button>
            <Button color="red" loading={busy} onClick={reversePayment}>
              Скасувати оплату
            </Button>
          </Group>
        </Stack>
      </Modal>
      {action === 'pay' && (
        <PaymentForm
          due={state.due ?? '0.00'}
          minDay={doc.day ?? ''}
          orgId={state.orgId}
          purchase={purchase || isReturn}
          titleOverride={supplier ? 'Надходження від постачальника' : isReturn ? 'Повернення коштів клієнту' : undefined}
          submitLabel={supplier ? 'Зареєструвати надходження' : isReturn ? 'Зареєструвати повернення коштів' : undefined}
          balanceLabel={supplier ? 'До отримання від постачальника' : undefined}
          error={error}
          busy={busy}
          close={close}
          submit={(body) => submit('payments', body)}
        />
      )}
      {(action === 'newSupplierReturn' || (action === 'edit' && supplier)) && receiptId &&
        <SupplierReturnEditor receiptId={receiptId} draft={supplier ? recovery.data ?? undefined : undefined}
          onClose={close} onSaved={() => { setAction(null); reloadOperations(); refresh() }} />}
      <Suspense fallback={null}>
        {action === 'copy' && copyTemplate && (
          <EditRegister
            kind="out"
            template={copyTemplate}
            onClose={close}
            onSaved={() => {
              setAction(null)
              onDialogChange(false)
              refresh()
            }}
          />
        )}
        {action === 'edit' && !supplier && doc.partnerId && (
          <EditRegister
            kind={isReturn ? 'customerReturn' : doc.kind!}
            initial={{
              id: doc.id,
              agreed: Boolean(state.offerReservation),
              provisional: state.provisionalPurchase,
              revision: state.revision,
              number: doc.number ?? '',
              day: doc.day ?? '',
              org: state.orgId,
              store: state.storeId,
              partner: { id: doc.partnerId, title: doc.partnerTitle ?? '' },
              lines: lines.map((l) => ({
                productId: l.productRef!,
                title: l.product || l.sku || '',
                quantity: l.quantity!,
                price: l.price!,
              })),
            }}
            onClose={close}
            onSaved={() => {
              setAction(null)
              query.reload()
              refresh()
            }}
          />
        )}
      </Suspense>
    </Stack>
  )
}

const auditDate = (iso: string) => new Date(iso).toLocaleString('uk-UA', { timeZone: 'Europe/Kyiv', dateStyle: 'short', timeStyle: 'short' })

function Impact({ state }: { state: State }) {
  const showReserved = state.stock.some((l) => l.reservedQuantity != null && l.reservedQuantity > 0)
  return (
    <Grid columns={['Товар', 'Було', 'Рух', 'Стане / стало', ...(showReserved ? ['У резерві'] : [])]}>
      {state.stock.map((l) => {
        const belowReserve = conflictsWithShopReservation(l)
        return (
          <Table.Tr key={l.productId}>
            <Table.Td><ProductCode id={l.productId} /><strong>{l.title}</strong></Table.Td>
            <Table.Td className="ledger-number">{qtyFmt.format(l.before)}</Table.Td>
            <Table.Td className="ledger-number">
              {l.change > 0 ? '+' : ''}
              {qtyFmt.format(l.change)}
            </Table.Td>
            <Table.Td className="ledger-number" fw={600} c={l.after < 0 || belowReserve ? 'red' : undefined}>{qtyFmt.format(l.after)}</Table.Td>
            {showReserved && (
              <Table.Td className="ledger-number" c={belowReserve ? 'orange' : undefined}>
                {l.reservedQuantity != null ? qtyFmt.format(l.reservedQuantity) : '—'}
              </Table.Td>
            )}
          </Table.Tr>
        )
      })}
    </Grid>
  )
}

export function PaymentForm({
  due,
  minDay,
  orgId,
  purchase,
  titleOverride,
  submitLabel,
  error,
  busy,
  close,
  submit,
  balanceLabel = 'Залишок за накладною',
}: {
  due: string
  minDay: string
  orgId?: string
  purchase: boolean
  titleOverride?: string
  submitLabel?: string
  error: string
  busy: boolean
  close: () => void
  submit: (body: unknown) => Promise<void>
  balanceLabel?: string
}) {
  const { can } = usePermissions()
  const canViewAccounts = can(PermissionKeys.Finance.ViewAccounts)
  const [id] = useState(() => crypto.randomUUID())
  const [value, setValue] = useState(due)
  const [day, setDay] = useState(
    () => [minDay, kyivDateFmt.format(new Date())].sort()[1],
  )
  const [accountId, setAccountId] = useState<string | null>(null)
  const [reference, setReference] = useState('')

  type AccountOption = Pick<MoneyAccountRow, 'id' | 'orgId' | 'organization' | 'title' | 'kind' | 'currency' | 'openingDay' | 'isArchived'> & {
    balance?: string
  }
  const accountsPath = (canViewAccounts ? 'accounts' : 'accounts/options') + (orgId ? '?org=' + encodeURIComponent(orgId) : '')
  const accountsQuery = useRegister<AccountOption[]>(accountsPath)
  const activeAccounts = useMemo(
    () => sortMoneyAccounts((accountsQuery.data ?? []).filter((a) => !a.isArchived && (!orgId || a.orgId === orgId))),
    [accountsQuery.data, orgId],
  )
  const selectedAccount = useMemo(
    () => activeAccounts.find((a) => a.id === accountId) ?? (activeAccounts.length === 1 ? activeAccounts[0] : null),
    [activeAccounts, accountId],
  )
  const earliestPaymentDay = selectedAccount && selectedAccount.openingDay > minDay ? selectedAccount.openingDay : minDay
  const effectiveDay = day < earliestPaymentDay ? earliestPaymentDay : day

  function onSubmit(e: FormEvent) {
    e.preventDefault()
    const cleanRef = reference.trim()
    if (selectedAccount && Number(due) > 0) {
      void submit({
        id,
        day: effectiveDay,
        amount: value,
        method: selectedAccount.kind,
        accountId: selectedAccount.id,
        accountTitle: selectedAccount.title,
        reference: cleanRef,
      })
      return
    }
  }
  if (Number(due) === 0) {
    return (
      <Modal opened onClose={close} title="Борг уже погашено">
        <Stack>
          <Text>{balanceLabel} · <b>{amount(due)}</b></Text>
          <Text>Перевірте зареєстровані оплати й взаємозаліки в картці.</Text>
          <Button variant="default" onClick={close}>Закрити</Button>
        </Stack>
      </Modal>
    )
  }
  return (
    <Modal opened onClose={() => { if (!busy) close() }} title={titleOverride ?? (purchase ? 'Виплата постачальнику' : 'Оплата від клієнта')}>
      <form onSubmit={onSubmit}>
        <Stack>
          <Text>
            {balanceLabel} · <b>{amount(due)}</b>
          </Text>
          <Group grow>
            <TextInput
              label="Сума, грн"
              type="number"
              required
              min="0.01"
              max={due}
              step="0.01"
              value={value}
              onChange={(e) => setValue(e.currentTarget.value)}
            />
            <AppDateInput
              label="Дата оплати"
              required
              clearable={false}
              min={earliestPaymentDay}
              value={effectiveDay}
              onChange={setDay}
            />
          </Group>
          <Select
            label="Каса або банківський рахунок"
            placeholder="Оберіть касу або рахунок"
            required
            searchable
            filter={smartOptionsFilter}
            value={selectedAccount?.id ?? null}
            onChange={(v) => setAccountId(v)}
            data={groupMoneyAccountOptions(activeAccounts, {
              showBalance: canViewAccounts,
              showOrg: !orgId,
            })}
          />
          {accountsQuery.status === 'ready' && activeAccounts.length === 0 && (
            canViewAccounts
              ? <Text size="sm">Додайте рахунок або касу цієї організації у розділі «Каси й рахунки».</Text>
              : <Text size="sm">Немає активного рахунку чи каси для цієї організації. Зверніться до адміністратора.</Text>
          )}
          {accountsQuery.status === 'error' &&
            <Button variant="subtle" onClick={accountsQuery.reload}>Повторити завантаження рахунків</Button>}
          <TextInput
            label="Підстава / номер платіжного документа"
            placeholder={selectedAccount?.kind === 'cash' ? 'Наприклад: Готівка в касу / квитанція' : 'Наприклад: Платіжне доручення № 12'}
            maxLength={150}
            value={reference}
            onChange={(e) => setReference(e.currentTarget.value)}
          />
          {error && <Alert color="red">{error}</Alert>}
          <Group justify="end">
            <Button variant="default" disabled={busy} onClick={close}>Скасувати</Button>
            <Button type="submit" loading={busy} disabled={!selectedAccount || Number(due) <= 0}>
              {submitLabel ?? `Зареєструвати ${purchase ? 'виплату' : 'оплату'}`}
            </Button>
          </Group>
        </Stack>
      </form>
    </Modal>
  )
}
