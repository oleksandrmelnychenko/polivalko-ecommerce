import { ProductCode } from '@/shared/ui/ProductCode'
import { ActionIcon, Alert, Button, Checkbox, Group, Loader, NumberInput, SegmentedControl, Select, Stack, Text, TextInput, Tooltip } from '@mantine/core'
import { useCallback, useEffect, useMemo, useRef, useState, type FormEvent } from 'react'
import { useLocation, useNavigate } from 'react-router-dom'
import { usePermissions } from '@/features/auth'
import { PermissionKeys } from '@/shared/auth/permissionKeys'
import { problemMessage } from '@/shared/api/problem'
import { serverPassthroughFilter, smartOptionsFilter } from '@/shared/lib/smartSelect'
import { notifySuccess } from '@/shared/ui/notify'
import { IconArrowBackUp, IconCheck, IconFileInvoice, IconPackage, IconPackageExport, IconSearch, IconTrash, IconUser } from '@tabler/icons-react'
import { AppDateInput } from '@/shared/ui/AppDateInput'
import { AppEditorModal } from '@/shared/ui/AppEditorModal'
import { MetricLabel } from '@/shared/ui/MetricCard'
import { useAccountingAsyncSelect } from './lib/accountingSearch'
import { formatKopecks, read, save, useRegister, type Page, type Partner, type Ref } from './api'
import {
  BarcodeScannerBar,
  computePriceDelta,
  computeSaleMargin,
  fetchAccountingProductsByIds,
  formatPriceInput,
  incrementLineQuantity,
  searchAccountingProducts,
  type AccountingProductLookup,
  type ProductPriceMeta,
  type ScanOutcome,
} from './BarcodeScannerBar'

type LineInput = { productId: string; title: string; quantity: string; price: string }
export type EditableDraft = {
  agreed?: boolean
  provisional?: boolean
  id: string
  revision: string
  number: string
  day: string
  org: string
  store: string
  partner: Ref
  lines: LineInput[]
}
export type DraftTemplate = {
  org: string
  store: string
  partner: Ref
  lines: LineInput[]
}
type Props = { kind: 'partner' | string; initial?: EditableDraft; template?: DraftTemplate; provisional?: boolean; onClose: () => void; onSaved: () => void }
const option = (r: Ref) => ({ value: r.id, label: r.title })
const qtyFmt = new Intl.NumberFormat('uk-UA', { maximumFractionDigits: 3 })

// The register rounds each line to kopecks before adding up the invoice.
function lineKopecks({ quantity, price }: LineInput) {
  const units = Number(quantity)
  const hryvnias = Number(price)
  const thousandths = Math.round(units * 1000)
  const kopecks = Math.round(hryvnias * 100)
  if (!price.trim() || !Number.isFinite(units) || !Number.isFinite(hryvnias) ||
      units <= 0 || units > 1_000_000 || hryvnias < 0 || hryvnias > 100_000_000 ||
      thousandths / 1000 !== units || kopecks / 100 !== hryvnias) return null
  return (BigInt(thousandths) * BigInt(kopecks) + 500n) / 1000n
}

type PartnerRoleOption = 'supplier' | 'client' | 'other'
const PARTNER_ROLE_CATEGORY: Record<PartnerRoleOption, string | null> = {
  supplier: 'Постачальники',
  client: 'Покупці',
  other: null,
}
function initialPartnerRole(search: string): PartnerRoleOption {
  const role = new URLSearchParams(search).get('role')
  if (role === 'supplier' || role === 'client') return role
  return 'other'
}

export function EditRegister({ kind, initial, template, provisional = false, onClose, onSaved }: Props) {
  const navigate = useNavigate()
  const location = useLocation()
  const { can } = usePermissions()
  const canPostAccounting = can(PermissionKeys.Accounting.Post)
  const person = kind === 'partner'
  const outgoing = kind === 'out'
  const customerReturn = kind === 'customerReturn'
  const [id] = useState(() => initial?.id ?? crypto.randomUUID())
  const [title, setTitle] = useState(initial?.number ?? '')
  const [awaiting, setAwaiting] = useState(initial?.provisional ?? provisional)
  const [partnerKind, setPartnerKind] = useState('individual')
  const [partnerRole, setPartnerRole] = useState<PartnerRoleOption>(() => initialPartnerRole(location.search))
  const [partnerPhone, setPartnerPhone] = useState('')
  const [partnerDiscount, setPartnerDiscount] = useState<number | string>(0)
  const [partnerNote, setPartnerNote] = useState('')
  const [day, setDay] = useState(
    () => initial?.day ?? new Intl.DateTimeFormat('sv-SE', { timeZone: 'Europe/Kyiv' }).format(new Date()),
  )
  const [org, setOrg] = useState<string | null>(initial?.org ?? template?.org ?? null)
  const [store, setStore] = useState<string | null>(initial?.store ?? template?.store ?? null)
  const [partner, setPartner] = useState<Ref | null>(initial?.partner ?? template?.partner ?? null)
  const [lines, setLines] = useState<LineInput[]>(initial?.lines ?? template?.lines ?? [])
  const linesRef = useRef<LineInput[]>(lines)
  const [productMeta, setProductMeta] = useState<Record<string, ProductPriceMeta>>({})
  const [scanFlash, setScanFlash] = useState<{ productId: string; seq: number } | null>(null)
  const lineIdsParam = outgoing ? Array.from(new Set(lines.map((l) => l.productId))).sort().join(',') : ''
  const supplierStockQuery = useRegister<Array<{
    productId: string
    totalSupplierStock: number
    offers: Array<{ partnerTitle: string; purchasePrice: number; stockQuantity: number }>
  }>>(`products/supplier-stock?ids=${lineIdsParam}`, outgoing && lineIdsParam.length > 0)
  const supplierStockByProduct = Object.fromEntries((supplierStockQuery.data ?? []).map((x) => [x.productId, x]))
  const amounts = lines.map(lineKopecks)
  const total = amounts.reduce<bigint | null>((sum, value) => sum === null || value === null ? null : sum + value, 0n)
  const [opened, setOpened] = useState(true)
  const [busy, setBusy] = useState(false)
  const [busyAction, setBusyAction] = useState<'save' | 'post' | null>(null)
  const [error, setError] = useState('')
  const searchPartners = useCallback(async (q: string, signal: AbortSignal) => {
    const res = await read<Page<Partner>>('partners?q=' + encodeURIComponent(q), { signal })
    return res.response.ok && res.data ? res.data.items : []
  }, [])
  const partnerSearch = useAccountingAsyncSelect<Partner>({
    search: searchPartners,
    minLength: 1,
    debounceMs: 250,
    enabled: !person,
    initialLabel: initial?.partner.title ?? template?.partner.title ?? '',
    fetchWhenEmpty: true,
  })
  const refs = useRegister<{ organizations: Ref[]; stores: Ref[] }>('references', !person)
  const organizations = refs.data?.organizations ?? []
  const stores = refs.data?.stores ?? []
  const effectiveOrg = org ?? (organizations.length === 1 ? organizations[0].id : null)
  const effectiveStore = store ?? (stores.length === 1 ? stores[0].id : null)
  const stockScope = useMemo(
    () => (outgoing && effectiveOrg && effectiveStore ? { orgId: effectiveOrg, storeId: effectiveStore } : undefined),
    [outgoing, effectiveOrg, effectiveStore],
  )
  const searchProducts = useCallback(
    async (q: string, signal: AbortSignal) => {
      const res = await searchAccountingProducts(q, signal, stockScope)
      return res.response.ok && res.data ? res.data : []
    },
    [stockScope],
  )
  const productSearch = useAccountingAsyncSelect<AccountingProductLookup>({
    search: searchProducts,
    minLength: 2,
    debounceMs: 250,
    enabled: !person,
    clearInputOnSelect: true,
  })
  const candidates = useMemo(() => {
    const list = partnerSearch.items.map(option)
    if (partner && !list.some((p) => p.value === partner.id)) list.unshift(option(partner))
    return list
  }, [partner, partnerSearch.items])

  useEffect(() => {
    linesRef.current = lines
  }, [lines])

  const trackedProductIdsKey = useMemo(
    () => Array.from(new Set(lines.map((l) => l.productId).filter(Boolean))).sort().join(','),
    [lines],
  )

  useEffect(() => {
    if (person || !trackedProductIdsKey) return
    if (kind !== 'in' && !outgoing) return
    const controller = new AbortController()
    void fetchAccountingProductsByIds(trackedProductIdsKey.split(','), controller.signal, stockScope)
      .then((res) => {
        if (controller.signal.aborted || !res.response.ok || !res.data) return
        setProductMeta((prev) => {
          const next = { ...prev }
          for (const item of res.data!) {
            next[item.id] = {
              lastPurchasePrice: item.lastPurchasePrice,
              retailPrice: item.retailPrice,
              warehouseStock: item.warehouseStock,
              reservedStock: item.reservedStock,
              unit: item.unit,
            }
          }
          return next
        })
      })
      .catch(() => {})
    return () => controller.abort()
  }, [person, kind, outgoing, trackedProductIdsKey, stockScope])

  const requestedByProduct = useMemo(() => {
    const totals: Record<string, number> = {}
    for (const line of lines) {
      const q = Number(line.quantity)
      if (Number.isFinite(q) && q > 0) {
        totals[line.productId] = (totals[line.productId] ?? 0) + q
      }
    }
    return totals
  }, [lines])

  const hasOutgoingShortage = useMemo(() => {
    if (!outgoing || !stockScope) return false
    return Object.entries(requestedByProduct).some(([productId, qty]) => {
      const meta = productMeta[productId]
      if (meta?.warehouseStock == null) return false
      const free = meta.warehouseStock - (meta.reservedStock ?? 0)
      return qty > free
    })
  }, [outgoing, stockScope, requestedByProduct, productMeta])

  function defaultPriceFor(product: AccountingProductLookup): string {
    return kind === 'in' ? formatPriceInput(product.lastPurchasePrice) : formatPriceInput(product.retailPrice)
  }

  function rememberMeta(product: AccountingProductLookup) {
    setProductMeta((prev) => ({
      ...prev,
      [product.id]: {
        lastPurchasePrice: product.lastPurchasePrice,
        retailPrice: product.retailPrice,
        warehouseStock: product.warehouseStock,
        reservedStock: product.reservedStock,
        unit: product.unit,
      },
    }))
  }

  function handleScannedProduct(product: AccountingProductLookup): ScanOutcome {
    rememberMeta(product)
    const current = linesRef.current
    const existingIndex = current.findIndex((l) => l.productId === product.id)
    if (existingIndex >= 0) {
      const existing = current[existingIndex]
      const nextQuantity = incrementLineQuantity(existing.quantity)
      const nextPrice = existing.price.trim() ? existing.price : defaultPriceFor(product)
      const nextLines = current.map((item, idx) =>
        idx === existingIndex ? { ...item, quantity: nextQuantity, price: nextPrice } : item,
      )
      linesRef.current = nextLines
      setLines(nextLines)
      setScanFlash((prev) => ({ productId: product.id, seq: (prev?.seq ?? 0) + 1 }))
      return { summary: `+1 · ${product.name} (×${nextQuantity})` }
    }
    if (current.length >= 250) {
      return { error: 'Досягнуто максимум 250 позицій у документі.' }
    }
    const nextLines: LineInput[] = [
      ...current,
      {
        productId: product.id,
        title: product.name + ' · ' + product.sku,
        quantity: '1',
        price: defaultPriceFor(product),
      },
    ]
    linesRef.current = nextLines
    setLines(nextLines)
    setScanFlash((prev) => ({ productId: product.id, seq: (prev?.seq ?? 0) + 1 }))
    return { summary: `Додано: ${product.name} · 1 ${product.unit}` }
  }

  async function saveEntry(andPost: boolean) {
    if (busy) return
    if (!person && (!partner || !effectiveOrg || !effectiveStore || !lines.length)) {
      setError('Виберіть контрагента, організацію, склад і товари.')
      return
    }
    setBusy(true)
    setBusyAction(andPost ? 'post' : 'save')
    setError('')
    try {
      const body = person
        ? {
            id,
            title,
            kind: partnerKind,
            category: PARTNER_ROLE_CATEGORY[partnerRole],
            phone: partnerPhone.trim() || null,
            discountPercent: (() => {
              const num = typeof partnerDiscount === 'number' ? partnerDiscount : Number(String(partnerDiscount).replace(',', '.').replace('%', '').trim())
              return Number.isFinite(num) ? Math.min(50, Math.max(0, Math.round(num * 100) / 100)) : 0
            })(),
            note: partnerNote.trim() || null,
          }
        : {
            id,
            partnerId: partner?.id,
            number: title.trim() || (awaiting ? `АКТ-${day.replaceAll('-', '')}-${id.slice(0, 4).toUpperCase()}` : ''),
            awaitingSupplierInvoice: awaiting,
            kind,
            day,
            organizationId: effectiveOrg,
            storeId: effectiveStore,
            lines: lines.map((l) => ({
              productId: l.productId,
              quantity: Number(l.quantity),
              price: Number(l.price),
            })),
          }
      const result = initial
        ? await save('drafts/' + id, { revision: initial.revision, draft: body }, 'PUT')
        : await save(person ? 'partners' : 'drafts', body)
      if (!result.response.ok) {
        setError(problemMessage(result.error, 'Запис не збережено. Перевірте поля.'))
        return
      }
      if (andPost && outgoing) {
        const ops = await read<{ revision: string }>('documents/' + id + '/operations')
        if (ops.response.ok && ops.data?.revision) {
          const posted = await save('documents/' + id + '/post', { revision: ops.data.revision, linkUnlinkedToShop: false })
          if (posted.response.ok) {
            notifySuccess('Видаткову накладну збережено й проведено.')
          } else {
            notifySuccess('Чернетку збережено. Перевірте залишки й проведіть у картці документа.')
          }
        }
      }
      onSaved()
      if (!initial) {
        navigate(person ? '/finance/partners/' + id : '/finance/documents/' + id, {
          state: { documentBackground: location },
        })
      }
    } catch {
      setError('Не вдалося отримати відповідь сервера. Повторіть збереження.')
    } finally {
      setBusy(false)
      setBusyAction(null)
    }
  }

  function submit(event: FormEvent) {
    event.preventDefault()
    void saveEntry(false)
  }
  function updateLine(i: number, key: 'quantity' | 'price', value: string) {
    setLines((current) => current.map((item, index) => (index === i ? { ...item, [key]: value } : item)))
  }
  return (
    <AppEditorModal
      opened={opened}
      onClose={() => { if (!busy) setOpened(false) }}
      onExitTransitionEnd={onClose}
      size={person ? 'compact' : 'standard'}
      className={person ? 'ledger-editor' : 'ledger-editor invoice-editor'}
      data-outgoing={outgoing || undefined}
      title={<MetricLabel icon={person ? IconUser : customerReturn ? IconArrowBackUp : outgoing ? IconPackageExport : IconFileInvoice}>
        {initial && outgoing
          ? 'Редагування видаткової накладної № ' + initial.number
          : initial && customerReturn
            ? 'Редагування повернення № ' + initial.number
            : initial
              ? 'Редагування чернетки'
              : person
                ? 'Новий контрагент'
                : customerReturn
                  ? 'Нове повернення від покупця'
                  : kind === 'in'
                    ? awaiting ? 'Приймання закупівлі без накладної' : 'Нова прибуткова накладна'
                    : 'Нова видаткова накладна'}
      </MetricLabel>}
      footer={<>
        {!person && <div className="draft-total"><span>{customerReturn ? 'Сума повернення' : outgoing ? 'Сума відвантаження' : 'Сума накладної'}</span><strong>{formatKopecks(total)}</strong></div>}
        <Group gap="xs">
        <Button variant="default" onClick={() => setOpened(false)} disabled={busy}>Скасувати</Button>
        <Button type="submit" form={'register-' + id} variant={outgoing && canPostAccounting && !initial?.agreed ? 'default' : 'filled'} loading={busyAction === 'save'} disabled={busy && busyAction !== 'save'}>
          {person ? 'Зберегти' : 'Зберегти чернетку'}
        </Button>
        {outgoing && canPostAccounting && !initial?.agreed && (
          <Tooltip
            disabled={!hasOutgoingShortage}
            label="Є нестача на складі — збережіть чернетку, щоб оформити пряму поставку або оприбуткувати залишок"
            multiline
            maw={260}
            withArrow
          >
            <Button
              leftSection={<IconCheck size={15} />}
              loading={busyAction === 'post'}
              disabled={(busy && busyAction !== 'post') || hasOutgoingShortage || !partner || !effectiveOrg || !effectiveStore || !lines.length || total === null}
              onClick={() => void saveEntry(true)}
            >
              Зберегти і провести
            </Button>
          </Tooltip>
        )}
      </Group></>}
    >
      <form id={'register-' + id} onSubmit={submit}>
        <Stack gap="sm">
          <section className={person ? 'ledger-form-block' : 'ledger-form-block draft-details'}>
            {!person && <h3><MetricLabel icon={customerReturn ? IconArrowBackUp : IconFileInvoice}>{customerReturn ? 'Реквізити повернення' : 'Реквізити накладної'}</MetricLabel></h3>}
            {kind === 'in' && <Checkbox label="Накладну постачальник надасть пізніше" checked={awaiting}
              onChange={e => setAwaiting(e.currentTarget.checked)} />}
            <TextInput
              required={!awaiting && !(outgoing && !initial)}
              placeholder={
                awaiting
                  ? 'Автоматично, якщо залишити порожнім'
                  : outgoing && !initial
                    ? 'Автоматично (ВН-РРРР-XXXXXX), якщо залишити порожнім'
                    : undefined
              }
              label={person ? 'Назва контрагента' : customerReturn ? 'Номер документа повернення' : awaiting ? 'Номер акта приймання' : 'Номер накладної'}
              value={title}
              maxLength={person ? 300 : 80}
              onChange={(e) => setTitle(e.currentTarget.value)}
            />
            {person ? (
              <>
                <Stack gap={4}>
                  <Text component="label" size="sm" fw={500}>Роль контрагента</Text>
                  <SegmentedControl
                    aria-label="Роль контрагента"
                    fullWidth
                    radius="xl"
                    value={partnerRole}
                    onChange={(v) => setPartnerRole(v as PartnerRoleOption)}
                    data={[
                      { value: 'supplier', label: 'Постачальник' },
                      { value: 'client', label: 'Клієнт' },
                      { value: 'other', label: 'Інше' },
                    ]}
                  />
                </Stack>
                <Select
                  required
                  label="Вид"
                  value={partnerKind}
                  onChange={(v) => v && setPartnerKind(v)}
                  data={[
                    { value: 'individual', label: 'Фізична особа' },
                    { value: 'juridical', label: 'Юридична особа' },
                  ]}
                />
                <TextInput
                  label="Телефон"
                  placeholder="+380 67 123 45 67"
                  description="За цим номером у Касі автоматично підтягнеться клієнт і його знижка"
                  maxLength={32}
                  value={partnerPhone}
                  onChange={(e) => setPartnerPhone(e.currentTarget.value)}
                />
                <Stack gap={4}>
                  <NumberInput
                    label="Фіксована знижка в касі, %"
                    min={0}
                    max={50}
                    allowNegative={false}
                    decimalScale={2}
                    suffix="%"
                    value={partnerDiscount}
                    onChange={setPartnerDiscount}
                  />
                  <Group gap={6}>
                    {[0, 3, 5, 7, 10, 15].map((pct) => (
                      <Button
                        key={pct}
                        type="button"
                        size="compact-xs"
                        variant={Number(String(partnerDiscount).replace(',', '.')) === pct ? 'filled' : 'default'}
                        color={pct === 0 ? 'gray' : 'teal'}
                        onClick={() => setPartnerDiscount(pct)}
                      >
                        {pct}%
                      </Button>
                    ))}
                  </Group>
                </Stack>
                <TextInput
                  label="Примітка (необов’язково)"
                  placeholder="Напр.: постійний клієнт, адреса ділянки…"
                  maxLength={500}
                  value={partnerNote}
                  onChange={(e) => setPartnerNote(e.currentTarget.value)}
                />
              </>
            ) : (
              <>
                  <AppDateInput
                    required
                    clearable={false}
                    label="Дата"
                    value={day}
                    onChange={setDay}
                  />
                  <Select
                    searchable
                    required
                    filter={serverPassthroughFilter}
                    rightSection={partnerSearch.loading ? <Loader size={14} /> : undefined}
                    label={outgoing || customerReturn ? 'Покупець' : 'Постачальник'}
                    className="draft-partner"
                    disabled={initial?.agreed}
                    placeholder={kind === 'in' ? 'Оберіть постачальника' : 'Оберіть покупця'}
                    searchValue={partnerSearch.searchValue}
                    onSearchChange={partnerSearch.onSearchChange}
                    nothingFoundMessage={partnerSearch.loading ? 'Пошук…' : 'Контрагентів не знайдено'}
                    data={candidates}
                    value={partner?.id ?? null}
                    onChange={(value, item) => {
                      setPartner(value && item ? { id: value, title: item.label } : null)
                      partnerSearch.markSelectedLabel(item?.label ?? null)
                    }}
                  />
                  <Select
                    required
                    label="Організація"
                    placeholder="Оберіть організацію"
                    searchable
                    filter={smartOptionsFilter}
                    data={organizations.map(option)}
                    value={effectiveOrg}
                    onChange={setOrg}
                  />
                  <Select
                    required
                    searchable
                    filter={smartOptionsFilter}
                    label={outgoing ? 'Склад відвантаження' : customerReturn ? 'Склад приймання' : 'Склад'}
                    placeholder="Оберіть склад"
                    data={stores.map(option)}
                    value={effectiveStore}
                    onChange={setStore}
                  />
              </>
            )}
          </section>
          {!person && <section className="ledger-form-block draft-products">
              <header><h3><MetricLabel icon={IconPackage}>{customerReturn ? 'Повернені товари' : outgoing ? 'Товари до відвантаження' : 'Товари'}</MetricLabel></h3><span>{lines.length}</span></header>
              <BarcodeScannerBar
                disabled={Boolean(initial?.agreed) || busy}
                stockScope={stockScope}
                onScanned={handleScannedProduct}
              />
              <Select
                label="Додати товар"
                placeholder="Назва, артикул або штрихкод від двох символів"
                leftSection={<IconSearch size={16} />}
                rightSection={productSearch.loading ? <Loader size={14} /> : undefined}
                disabled={initial?.agreed || lines.length >= 250}
                searchable
                filter={serverPassthroughFilter}
                value={null}
                searchValue={productSearch.searchValue}
                onSearchChange={productSearch.onSearchChange}
                nothingFoundMessage={
                  productSearch.loading
                    ? 'Пошук…'
                    : productSearch.searchValue.trim().length < 2
                      ? 'Введіть щонайменше 2 символи'
                      : 'Нічого не знайдено'
                }
                data={productSearch.items.map((p) => {
                  const base = p.name + ' · ' + p.sku
                  if (!outgoing || p.warehouseStock == null) return { value: p.id, label: base }
                  const free = Math.max(0, p.warehouseStock - (p.reservedStock ?? 0))
                  return { value: p.id, label: `${base} · склад: ${qtyFmt.format(free)} ${p.unit}` }
                })}
                onChange={(value, item) => {
                  if (value && item) {
                    const picked = productSearch.items.find((p) => p.id === value)
                    if (picked) rememberMeta(picked)
                    const cleanTitle = picked ? picked.name + ' · ' + picked.sku : item.label
                    setLines((l) => {
                      const existingIdx = l.findIndex((row) => row.productId === value)
                      if (existingIdx >= 0) {
                        return l.map((row, i) =>
                          i === existingIdx
                            ? { ...row, quantity: String(Math.round(((Number(row.quantity) || 0) + 1) * 1000) / 1000) }
                            : row,
                        )
                      }
                      return [
                        ...l,
                        {
                          productId: value,
                          title: cleanTitle,
                          price: picked ? defaultPriceFor(picked) : '',
                          quantity: '1',
                        },
                      ]
                    })
                    setScanFlash((prev) => ({ productId: value, seq: (prev?.seq ?? 0) + 1 }))
                    productSearch.markSelectedLabel(item.label)
                  }
                }}
              />
              {refs.status === 'error' && (
                <Button variant="subtle" onClick={refs.reload}>
                  Повторити завантаження складів і організацій
                </Button>
              )}
              {lines.length > 0 && <ol className="draft-line-list">
                {lines.map((line, index) => {
                  const meta = productMeta[line.productId]
                  const priceDelta =
                    kind === 'in'
                      ? computePriceDelta(line.price, meta?.lastPurchasePrice, meta?.retailPrice)
                      : outgoing
                        ? computeSaleMargin(line.price, meta?.lastPurchasePrice, meta?.retailPrice)
                        : null
                  const whQty = outgoing ? meta?.warehouseStock : undefined
                  const reservedQty = outgoing ? (meta?.reservedStock ?? 0) : 0
                  const freeQty = whQty != null ? whQty - reservedQty : null
                  const requestedQty = requestedByProduct[line.productId] ?? 0
                  const shortageQty = freeQty != null && requestedQty > freeQty ? requestedQty - freeQty : 0
                  const unitLabel = meta?.unit ?? 'шт'
                  const flashMode =
                    scanFlash?.productId === line.productId
                      ? scanFlash.seq % 2 === 0
                        ? 'a'
                        : 'b'
                      : undefined
                  return (
                    <li key={index} data-scan-flash={flashMode}>
                      <div className="draft-product-name">
                        <ProductCode id={line.productId} /><strong>{line.title}</strong>
                        {outgoing && whQty != null && (
                          <Text size="xs" c={shortageQty > 0 ? 'red' : 'dimmed'}>
                            На складі: {qtyFmt.format(whQty)} {unitLabel}
                            {reservedQty > 0 ? ` (резерв: ${qtyFmt.format(reservedQty)}, вільно: ${qtyFmt.format(Math.max(0, freeQty ?? 0))})` : ''}
                            {shortageQty > 0 ? ` · нестача ${qtyFmt.format(shortageQty)} ${unitLabel}` : ''}
                          </Text>
                        )}
                        {outgoing && supplierStockByProduct[line.productId]?.totalSupplierStock > 0 && (
                          <Text size="xs" c="teal">
                            У постачальників: +{supplierStockByProduct[line.productId].totalSupplierStock.toLocaleString('uk-UA')} (
                            {supplierStockByProduct[line.productId].offers
                              .filter((o) => o.stockQuantity > 0)
                              .slice(0, 2)
                              .map((o) => `${o.partnerTitle} · ${o.purchasePrice.toFixed(2)} ₴`)
                              .join(', ')}
                            )
                          </Text>
                        )}
                      </div>
                      <TextInput label="Кількість" aria-label={'Кількість ' + line.title} type="number" required
                        readOnly={initial?.agreed} min="0.001" max="1000000" step="0.001" value={line.quantity}
                        onChange={(e) => updateLine(index, 'quantity', e.currentTarget.value)} />
                      <TextInput
                        label={
                          priceDelta ? (
                            <span className="draft-price-label">
                              <span>Ціна, грн</span>
                              <Tooltip label={priceDelta.tooltip} multiline maw={280} withArrow>
                                <span className="price-delta-badge" data-tone={priceDelta.tone}>
                                  {priceDelta.label}
                                </span>
                              </Tooltip>
                            </span>
                          ) : (
                            'Ціна, грн'
                          )
                        }
                        aria-label={'Ціна ' + line.title}
                        type="number"
                        required
                        readOnly={initial?.agreed}
                        min="0"
                        max="100000000"
                        step="0.01"
                        value={line.price}
                        onChange={(e) => updateLine(index, 'price', e.currentTarget.value)}
                      />
                      <div className="draft-line-sum"><span>Сума</span><strong>{formatKopecks(amounts[index])}</strong></div>
                      <ActionIcon className="draft-remove" disabled={initial?.agreed} variant="subtle" color="gray" aria-label={'Прибрати ' + line.title}
                        onClick={() => setLines((old) => old.filter((_, i) => i !== index))}>
                        <IconTrash size={16} />
                      </ActionIcon>
                    </li>
                  )
                })}
              </ol>}
          </section>}
          {error && <Alert color="red" role="alert">{error}</Alert>}
        </Stack>
      </form>
    </AppEditorModal>
  )
}
