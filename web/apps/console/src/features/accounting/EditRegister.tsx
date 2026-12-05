import { ActionIcon, Alert, Button, Checkbox, Group, SegmentedControl, Select, Stack, Text, TextInput, Tooltip } from '@mantine/core'
import { useEffect, useRef, useState, type FormEvent } from 'react'
import { useLocation, useNavigate } from 'react-router-dom'
import { problemMessage } from '@/shared/api/problem'
import { useApiQuery } from '@/shared/api/useApiQuery'
import { IconArrowBackUp, IconFileInvoice, IconPackage, IconPackageExport, IconSearch, IconTrash, IconUser } from '@tabler/icons-react'
import { AppEditorModal } from '@/shared/ui/AppEditorModal'
import { MetricLabel } from '@/shared/ui/MetricCard'
import { formatKopecks, save, useRegister, type Page, type Partner, type Ref } from './api'
import {
  BarcodeScannerBar,
  computePriceDelta,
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
type Props = { kind: 'partner' | string; initial?: EditableDraft; provisional?: boolean; onClose: () => void; onSaved: () => void }
const option = (r: Ref) => ({ value: r.id, label: r.title })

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

export function EditRegister({ kind, initial, provisional = false, onClose, onSaved }: Props) {
  const navigate = useNavigate()
  const location = useLocation()
  const person = kind === 'partner'
  const outgoing = kind === 'out'
  const customerReturn = kind === 'customerReturn'
  const [id] = useState(() => initial?.id ?? crypto.randomUUID())
  const [title, setTitle] = useState(initial?.number ?? '')
  const [awaiting, setAwaiting] = useState(initial?.provisional ?? provisional)
  const [partnerKind, setPartnerKind] = useState('juridical')
  const [partnerRole, setPartnerRole] = useState<PartnerRoleOption>(() => initialPartnerRole(location.search))
  const [day, setDay] = useState(
    () => initial?.day ?? new Intl.DateTimeFormat('sv-SE', { timeZone: 'Europe/Kyiv' }).format(new Date()),
  )
  const [org, setOrg] = useState<string | null>(initial?.org ?? null)
  const [store, setStore] = useState<string | null>(initial?.store ?? null)
  const [partner, setPartner] = useState<Ref | null>(initial?.partner ?? null)
  const [term, setTerm] = useState(initial?.partner.title ?? '')
  const [productTerm, setProductTerm] = useState('')
  const [lines, setLines] = useState<LineInput[]>(initial?.lines ?? [])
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
  const [error, setError] = useState('')
  const partners = useRegister<Page<Partner>>('partners?q=' + encodeURIComponent(term), !person)
  const refs = useRegister<{ organizations: Ref[]; stores: Ref[] }>('references', !person)
  const organizations = refs.data?.organizations ?? []
  const stores = refs.data?.stores ?? []
  const effectiveOrg = org ?? (organizations.length === 1 ? organizations[0].id : null)
  const effectiveStore = store ?? (stores.length === 1 ? stores[0].id : null)
  const products = useApiQuery(
    'register-products:' + productTerm,
    () => searchAccountingProducts(productTerm),
    { enabled: !person && productTerm.trim().length >= 2 },
  )
  const candidates = partners.data?.items.map(option) ?? []
  if (partner && !candidates.some((p) => p.value === partner.id)) candidates.unshift(option(partner))

  useEffect(() => {
    linesRef.current = lines
  }, [lines])

  const initialProductIdsKey = initial?.lines.map((l) => l.productId).join(',') ?? ''

  useEffect(() => {
    if (person || kind !== 'in' || !initialProductIdsKey) return
    const controller = new AbortController()
    void fetchAccountingProductsByIds(initialProductIdsKey.split(','), controller.signal)
      .then((res) => {
        if (controller.signal.aborted || !res.response.ok || !res.data) return
        setProductMeta((prev) => {
          const next = { ...prev }
          for (const item of res.data!) {
            next[item.id] = { lastPurchasePrice: item.lastPurchasePrice, retailPrice: item.retailPrice }
          }
          return next
        })
      })
      .catch(() => {})
    return () => controller.abort()
  }, [person, kind, initialProductIdsKey])

  function defaultPriceFor(product: AccountingProductLookup): string {
    return kind === 'in' ? formatPriceInput(product.lastPurchasePrice) : formatPriceInput(product.retailPrice)
  }

  function rememberMeta(product: AccountingProductLookup) {
    setProductMeta((prev) => ({
      ...prev,
      [product.id]: { lastPurchasePrice: product.lastPurchasePrice, retailPrice: product.retailPrice },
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
  async function submit(event: FormEvent) {
    event.preventDefault()
    if (busy) return
    if (!person && (!partner || !effectiveOrg || !effectiveStore || !lines.length)) {
      setError('Виберіть контрагента, організацію, склад і товари.')
      return
    }
    setBusy(true)
    setError('')
    try {
      const body = person
        ? { id, title, kind: partnerKind, category: PARTNER_ROLE_CATEGORY[partnerRole] }
        : {
            id,
            partnerId: partner?.id,
            number: title.trim() || (awaiting ? 'АКТ-' + id : ''),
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
    }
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
        <Button type="submit" form={'register-' + id} loading={busy}>{person ? 'Зберегти' : 'Зберегти чернетку'}</Button>
      </Group></>}
    >
      <form id={'register-' + id} onSubmit={submit}>
        <Stack gap="sm">
          <section className={person ? 'ledger-form-block' : 'ledger-form-block draft-details'}>
            {!person && <h3><MetricLabel icon={customerReturn ? IconArrowBackUp : IconFileInvoice}>{customerReturn ? 'Реквізити повернення' : 'Реквізити накладної'}</MetricLabel></h3>}
            {kind === 'in' && <Checkbox label="Накладну постачальник надасть пізніше" checked={awaiting}
              onChange={e => setAwaiting(e.currentTarget.checked)} />}
            <TextInput
              required={!awaiting}
              placeholder={awaiting ? 'Автоматично, якщо залишити порожнім' : undefined}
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
                    { value: 'juridical', label: 'Юридична особа' },
                    { value: 'individual', label: 'Фізична особа' },
                  ]}
                />
              </>
            ) : (
              <>
                  <TextInput
                    required
                    type="date"
                    label="Дата"
                    value={day}
                    onChange={(e) => setDay(e.currentTarget.value)}
                  />
                  <Select
                    searchable
                    required
                    label={outgoing || customerReturn ? 'Покупець' : 'Постачальник'}
                    className="draft-partner"
                    disabled={initial?.agreed}
                    placeholder={kind === 'in' ? 'Оберіть постачальника' : 'Оберіть покупця'}
                    searchValue={term}
                    onSearchChange={setTerm}
                    data={candidates}
                    value={partner?.id ?? null}
                    onChange={(value, item) => setPartner(value && item ? { id: value, title: item.label } : null)}
                  />
                  <Select
                    required
                    label="Організація"
                    placeholder="Оберіть організацію"
                    searchable
                    data={organizations.map(option)}
                    value={effectiveOrg}
                    onChange={setOrg}
                  />
                  <Select
                    required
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
                onScanned={handleScannedProduct}
              />
              <Select
                label="Додати товар"
                placeholder="Назва, артикул або штрихкод від двох символів"
                leftSection={<IconSearch size={16} />}
                disabled={initial?.agreed || lines.length >= 250}
                searchable
                filter={({ options }) => options}
                value={null}
                searchValue={productTerm}
                onSearchChange={setProductTerm}
                data={products.data?.map((p) => ({ value: p.id, label: p.name + ' · ' + p.sku })) ?? []}
                onChange={(value, item) => {
                  if (value && item) {
                    const picked = products.data?.find((p) => p.id === value)
                    if (picked) rememberMeta(picked)
                    setLines((l) => [
                      ...l,
                      {
                        productId: value,
                        title: item.label,
                        price: picked ? defaultPriceFor(picked) : '',
                        quantity: '1',
                      },
                    ])
                    setProductTerm('')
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
                      : null
                  const flashMode =
                    scanFlash?.productId === line.productId
                      ? scanFlash.seq % 2 === 0
                        ? 'a'
                        : 'b'
                      : undefined
                  return (
                    <li key={index} data-scan-flash={flashMode}>
                      <div className="draft-product-name">
                        <strong>{line.title}</strong>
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
