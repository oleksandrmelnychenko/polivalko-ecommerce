import { ProductCode } from '@/shared/ui/ProductCode'
import {
  Alert,
  Badge,
  Button,
  Checkbox,
  Group,
  Loader,
  Modal,
  NumberInput,
  Select,
  Stack,
  Table,
  Text,
} from '@mantine/core'
import { IconCheck, IconFileInvoice, IconTruckDelivery } from '@tabler/icons-react'
import { searchRecords } from '@polivalko/shared/lib/searchEngine'
import { useCallback, useMemo, useState, type FormEvent } from 'react'
import { read, save, useRegister, type Page, type Partner } from '@/shared/api/accounting'
import { NETWORK_ERROR, problemMessage } from '@/shared/api/problem'
import { serverPassthroughFilter, smartOptionsFilter, useAsyncSelectSearch } from '@/shared/lib/smartSelect'
import { DocumentLink } from '@/shared/ui/DocumentLink'
import { MetricLabel } from '@/shared/ui/MetricCard'
import { notifySuccess } from '@/shared/ui/notify'
import type { ConsoleOrder } from '../api/orderDetailApi'

export type OrderProductSupplierOffer = {
  offerId: string
  partnerId: string
  partnerTitle: string
  supplierSku: string | null
  purchasePrice: number
  stockQuantity: number
  leadTimeDays: number | null
  updatedAt: string
  shopEnabled?: boolean
  isStale?: boolean
  isDisabled?: boolean
}

export type OrderProductSupplierStock = {
  productId: string
  totalSupplierStock: number
  offers: OrderProductSupplierOffer[]
}

export type CrossdockCreatedDraft = {
  id: string
  number: string
  supplierPartnerId: string
  supplierTitle: string
  orgId: string
  storeId: string
  total: number
  orderIds: string[]
  orderNumbers: string[]
}

type Ref = { id: string; title: string }

type LineState = {
  productId: string
  name: string
  sku: string
  shortageQty: number
  unitPrice: number
  included: boolean
  supplierId: string | null
  quantity: number
  purchasePrice: number
}

const priceFmt = new Intl.NumberFormat('uk-UA', { minimumFractionDigits: 2, maximumFractionDigits: 2 })
const qtyFmt = new Intl.NumberFormat('uk-UA', { maximumFractionDigits: 3 })

function pickBestOffer(offers: OrderProductSupplierOffer[], needed: number): OrderProductSupplierOffer | null {
  const active = offers.filter((o) => !o.isDisabled)
  return (
    active.find((o) => !o.isStale && o.stockQuantity >= needed)
    ?? active.find((o) => o.stockQuantity >= needed)
    ?? active.find((o) => o.stockQuantity > 0)
    ?? active[0]
    ?? null
  )
}

function CrossdockSupplierSelect({
  offers,
  value,
  disabled,
  onSelect,
}: {
  offers: OrderProductSupplierOffer[]
  value: string | null
  disabled: boolean
  onSelect: (partnerId: string | null, offer?: OrderProductSupplierOffer) => void
}) {
  const offerMap = useMemo(() => new Map(offers.map((o) => [o.partnerId, o])), [offers])
  const [selectedLabel, setSelectedLabel] = useState<{ value: string; label: string } | null>(null)

  const searchPartners = useCallback(async (q: string, signal: AbortSignal): Promise<Ref[]> => {
    const qs = new URLSearchParams({ role: 'supplier', pageSize: '50' })
    if (q) qs.set('q', q)
    const res = await read<Page<Partner>>(`partners?${qs.toString()}`, { signal })
    if (!res.response.ok || !res.data) {
      throw new Error(problemMessage(res.error, 'Не вдалося завантажити постачальників.'))
    }
    return res.data.items.map((p) => ({ id: p.id, title: p.title }))
  }, [])

  const partnerSearch = useAsyncSelectSearch({
    search: searchPartners,
    fetchWhenEmpty: true,
    debounceMs: 200,
    enabled: !disabled,
  })

  const supplierOptions = useMemo(() => {
    const query = partnerSearch.query.trim()
    const matchedOffers = query
      ? searchRecords(offers, query, {
          fields: [
            { name: 'partner', weight: 10, value: (o) => o.partnerTitle },
            { name: 'sku', weight: 8, isCode: true, value: (o) => o.supplierSku },
          ],
        }).map((hit) => hit.item)
      : offers

    const map = new Map<string, string>()
    for (const o of matchedOffers) {
      map.set(
        o.partnerId,
        `${o.partnerTitle} · ${priceFmt.format(o.purchasePrice)} ₴ (${qtyFmt.format(o.stockQuantity)} шт.${o.isStale ? ', застарів' : ''})`,
      )
    }
    for (const dp of partnerSearch.items) {
      if (!map.has(dp.id)) {
        const existingOffer = offerMap.get(dp.id)
        map.set(
          dp.id,
          existingOffer
            ? `${existingOffer.partnerTitle} · ${priceFmt.format(existingOffer.purchasePrice)} ₴ (${qtyFmt.format(existingOffer.stockQuantity)} шт.${existingOffer.isStale ? ', застарів' : ''})`
            : dp.title,
        )
      }
    }
    if (value && !map.has(value)) {
      const existingOffer = offerMap.get(value)
      if (existingOffer) {
        map.set(
          value,
          `${existingOffer.partnerTitle} · ${priceFmt.format(existingOffer.purchasePrice)} ₴ (${qtyFmt.format(existingOffer.stockQuantity)} шт.${existingOffer.isStale ? ', застарів' : ''})`,
        )
      } else if (selectedLabel && selectedLabel.value === value) {
        map.set(value, selectedLabel.label)
      }
    }
    return Array.from(map, ([val, label]) => ({ value: val, label }))
  }, [offerMap, offers, partnerSearch.items, partnerSearch.query, selectedLabel, value])

  return (
    <Select
      size="xs"
      placeholder="Оберіть постачальника…"
      searchable
      filter={serverPassthroughFilter}
      searchValue={partnerSearch.query}
      onSearchChange={partnerSearch.onSearchChange}
      data={supplierOptions}
      value={value}
      disabled={disabled}
      rightSection={partnerSearch.loading ? <Loader size={12} /> : undefined}
      error={partnerSearch.error || undefined}
      nothingFoundMessage={partnerSearch.loading ? 'Пошук…' : 'Постачальників не знайдено'}
      onChange={(val, opt) => {
        if (val && opt) {
          setSelectedLabel({ value: val, label: opt.label })
          partnerSearch.suppressNextLabelSearch(opt.label)
        } else {
          setSelectedLabel(null)
        }
        onSelect(val, val ? offerMap.get(val) : undefined)
      }}
    />
  )
}

export function CrossdockPurchaseModal({
  order,
  supplierStockByProduct,
  onClose,
  onCreated,
}: {
  order: ConsoleOrder
  supplierStockByProduct: Record<string, OrderProductSupplierStock>
  onClose: () => void
  onCreated: (created: CrossdockCreatedDraft[]) => void
}) {
  const refsQuery = useRegister<{ organizations: Ref[]; stores: Ref[] }>('references')
  const [orgId, setOrgId] = useState<string | null>(null)
  const [storeId, setStoreId] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const [createdDrafts, setCreatedDrafts] = useState<CrossdockCreatedDraft[] | null>(null)

  const [lines, setLines] = useState<LineState[]>(() =>
    order.items
      .filter((item) => (item.shortageQuantity ?? 0) > 0)
      .map((item) => {
        const shortage = item.shortageQuantity ?? 0
        const offers = supplierStockByProduct[item.productId]?.offers ?? []
        const best = pickBestOffer(offers, shortage)
        const unitNum = Number(String(item.unitPrice.value).replace(',', '.'))
        return {
          productId: item.productId,
          name: item.name,
          sku: item.sku,
          shortageQty: shortage,
          unitPrice: Number.isFinite(unitNum) ? unitNum : 0,
          included: true,
          supplierId: best?.partnerId ?? null,
          quantity: shortage,
          purchasePrice: best?.purchasePrice ?? 0,
        }
      }),
  )

  const organizations = refsQuery.data?.organizations ?? []
  const stores = refsQuery.data?.stores ?? []

  const selectedLines = useMemo(() => lines.filter((l) => l.included && l.quantity > 0), [lines])

  function updateLine(productId: string, patch: Partial<LineState>) {
    setLines((prev) => prev.map((l) => (l.productId === productId ? { ...l, ...patch } : l)))
  }

  async function handleSubmit(e: FormEvent) {
    e.preventDefault()
    if (busy) return
    if (selectedLines.length === 0) {
      setError('Оберіть хоча б одну позицію для закупівлі.')
      return
    }
    const missingSupplier = selectedLines.find((l) => !l.supplierId)
    if (missingSupplier) {
      setError(`Оберіть постачальника для «${missingSupplier.name}».`)
      return
    }

    const bySupplier = new Map<string, LineState[]>()
    for (const line of selectedLines) {
      const sid = line.supplierId!
      bySupplier.set(sid, [...(bySupplier.get(sid) ?? []), line])
    }

    setBusy(true)
    setError('')
    try {
      const created: CrossdockCreatedDraft[] = []
      for (const [supplierPartnerId, groupLines] of bySupplier.entries()) {
        const res = await save<CrossdockCreatedDraft>('crossdock/purchase-draft', {
          supplierPartnerId,
          orderNumber: order.number,
          orgId: orgId || null,
          storeId: storeId || null,
          lines: groupLines.map((l) => ({
            productId: l.productId,
            quantity: Math.round(l.quantity * 1000) / 1000,
            purchasePrice: Math.round(l.purchasePrice * 100) / 100,
          })),
        })
        if (!res.response.ok || !res.data) {
          setError(problemMessage(res.error, 'Не вдалося створити чернетку прибуткової накладної.'))
          return
        }
        created.push(res.data)
      }
      setCreatedDrafts(created)
      notifySuccess(
        created.length === 1
          ? `Створено чернетку прибуткової накладної № ${created[0].number}.`
          : `Створено чернеток прибуткових накладних: ${created.length}.`,
      )
      onCreated(created)
    } catch {
      setError(NETWORK_ERROR)
    } finally {
      setBusy(false)
    }
  }

  return (
    <Modal
      opened
      onClose={busy ? () => {} : onClose}
      title={<MetricLabel icon={IconTruckDelivery}>Створити прибуткову накладну на дозакупівлю · {order.number}</MetricLabel>}
      size="xl"
    >
      {createdDrafts ? (
        <Stack gap="sm">
          <Alert color="teal" variant="light" title="Чернетку прибуткової накладної створено">
            <Stack gap={6}>
              <Text size="sm">
                Коли товар прибуде від постачальника на наш склад, відкрийте накладну та натисніть{' '}
                <strong>«Перевірити й провести»</strong> — дефіцит замовлення {order.number} автоматично перейде у складський резерв.
              </Text>
              {createdDrafts.map((doc) => (
                <Group key={doc.id} justify="space-between" align="center" wrap="wrap" gap="xs">
                  <DocumentLink id={doc.id} onClick={onClose}>
                    <strong>Прибуткова накладна № {doc.number}</strong> · {doc.supplierTitle}
                  </DocumentLink>
                  <Badge variant="light" color="blue">
                    {priceFmt.format(doc.total)} ₴ · Чернетка
                  </Badge>
                </Group>
              ))}
            </Stack>
          </Alert>
          <Group justify="flex-end">
            <Button onClick={onClose} leftSection={<IconCheck size={15} />}>
              Готово
            </Button>
          </Group>
        </Stack>
      ) : (
        <form onSubmit={handleSubmit}>
          <Stack gap="sm">
            <Text size="xs" c="dimmed">
              Сформує чернетку прибуткової накладної (<code>РН-…</code>) із прив’язкою до замовлення <strong>{order.number}</strong>. Після фактичного приймання товару та проведення накладної дефіцит автоматично закриється в резерв замовлення.
            </Text>

            {(organizations.length > 1 || stores.length > 1) && (
              <Group grow>
                {organizations.length > 1 && (
                  <Select
                    size="xs"
                    label="Організація (за замовчуванням — склад вітрини)"
                    placeholder="Автоматично"
                    searchable
                    filter={smartOptionsFilter}
                    clearable
                    data={organizations.map((o) => ({ value: o.id, label: o.title }))}
                    value={orgId}
                    onChange={setOrgId}
                  />
                )}
                {stores.length > 1 && (
                  <Select
                    size="xs"
                    label="Склад оприбуткування"
                    placeholder="Автоматично (склад вітрини)"
                    searchable
                    filter={smartOptionsFilter}
                    clearable
                    data={stores.map((s) => ({ value: s.id, label: s.title }))}
                    value={storeId}
                    onChange={setStoreId}
                  />
                )}
              </Group>
            )}

            <div className="register-scroll">
              <Table verticalSpacing="xs" fz="xs">
                <Table.Thead>
                  <Table.Tr>
                    <Table.Th style={{ width: 34 }} />
                    <Table.Th>Товар</Table.Th>
                    <Table.Th>Постачальник</Table.Th>
                    <Table.Th style={{ width: 110 }}>Дозакупівля</Table.Th>
                    <Table.Th style={{ width: 130 }}>Ціна закупівлі, ₴</Table.Th>
                  </Table.Tr>
                </Table.Thead>
                <Table.Tbody>
                  {lines.map((line) => {
                    const offers = (supplierStockByProduct[line.productId]?.offers ?? []).filter((o) => !o.isDisabled)

                    return (
                      <Table.Tr key={line.productId}>
                        <Table.Td>
                          <Checkbox
                            size="xs"
                            checked={line.included}
                            onChange={(e) => updateLine(line.productId, { included: e.currentTarget.checked })}
                            aria-label={`Включити ${line.name}`}
                          />
                        </Table.Td>
                        <Table.Td>
                          <Text size="xs" fw={600}>{line.name}</Text>
                          <Text size="xs" c="dimmed">
                            <ProductCode id={line.productId} />{line.sku} · Дефіцит: <strong>{line.shortageQty} шт.</strong> · Роздріб: {priceFmt.format(line.unitPrice)} ₴
                          </Text>
                        </Table.Td>
                        <Table.Td style={{ minWidth: 220 }}>
                          <CrossdockSupplierSelect
                            offers={offers}
                            value={line.supplierId}
                            disabled={!line.included || busy}
                            onSelect={(val, pickedOffer) => {
                              updateLine(line.productId, {
                                supplierId: val,
                                ...(pickedOffer ? { purchasePrice: pickedOffer.purchasePrice } : {}),
                              })
                            }}
                          />
                        </Table.Td>
                        <Table.Td>
                          <NumberInput
                            size="xs"
                            min={0.001}
                            decimalScale={3}
                            value={line.quantity}
                            disabled={!line.included || busy}
                            onChange={(val) => {
                              const n = typeof val === 'number' ? val : Number(val)
                              if (Number.isFinite(n) && n > 0) updateLine(line.productId, { quantity: n })
                            }}
                          />
                        </Table.Td>
                        <Table.Td>
                          <NumberInput
                            size="xs"
                            min={0}
                            decimalScale={2}
                            value={line.purchasePrice}
                            disabled={!line.included || busy}
                            onChange={(val) => {
                              const n = typeof val === 'number' ? val : Number(val)
                              if (Number.isFinite(n) && n >= 0) updateLine(line.productId, { purchasePrice: n })
                            }}
                          />
                        </Table.Td>
                      </Table.Tr>
                    )
                  })}
                </Table.Tbody>
              </Table>
            </div>

            {error && <Alert color="red">{error}</Alert>}

            <Group justify="flex-end" mt="xs">
              <Button variant="default" disabled={busy} onClick={onClose}>
                Скасувати
              </Button>
              <Button
                type="submit"
                leftSection={<IconFileInvoice size={15} />}
                loading={busy}
                disabled={selectedLines.length === 0}
              >
                Створити чернетку прибуткової накладної
              </Button>
            </Group>
          </Stack>
        </form>
      )}
    </Modal>
  )
}
