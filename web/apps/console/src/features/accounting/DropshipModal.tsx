import { ProductCode } from '@/shared/ui/ProductCode'
import {
  Alert,
  Badge,
  Button,
  Group,
  Loader,
  Modal,
  NumberInput,
  SegmentedControl,
  Select,
  Stack,
  Table,
  Text,
  TextInput,
} from '@mantine/core'
import { searchRecords, ukCompare } from '@polivalko/shared/lib/searchEngine'
import { IconTruckDelivery } from '@tabler/icons-react'
import { useCallback, useMemo, useState } from 'react'
import { problemMessage } from '@/shared/api/problem'
import { serverPassthroughFilter } from '@/shared/lib/smartSelect'
import { MetricLabel } from '@/shared/ui/MetricCard'
import { notifySuccess } from '@/shared/ui/notify'
import { PageState } from '@/shared/ui/PageState'
import { useAccountingAsyncSelect } from './lib/accountingSearch'
import { money, read, save, useRegister, type Page, type Partner } from './api'

type DropshipSupplierOption = {
  partnerId: string
  partnerTitle: string
  purchasePrice: number
  stockQuantity: number
  leadTimeDays: number | null
  hasPricelist: boolean
  updatedAt: string | null
}

type DropshipPreviewLine = {
  productId: string
  title: string
  sku: string
  unit: string
  requestedQty: number
  salePrice: number
  warehouseAvailable: number
  shortageQty: number
  suggestedSupplierId: string | null
  suggestedPurchasePrice: number | null
  suppliers: DropshipSupplierOption[]
}

type DropshipPreviewDto = {
  documentId: string
  number: string
  day: string
  revision: string
  orgId: string
  organization: string
  storeId: string
  store: string
  partnerId: string
  partnerTitle: string
  lines: DropshipPreviewLine[]
}

type PostDropshipResultDto = {
  outgoingDocumentId: string
  outgoingNumber: string
  trackingNumber: string | null
  totalDropshipCost: number
  incomingDocuments: Array<{
    id: string
    number: string
    supplierPartnerId: string
    supplierTitle: string
    total: number
  }>
}

type LineDraft = {
  supplierPartnerId: string | null
  dropshipQty: number
  purchasePrice: number
}

const qtyFmt = new Intl.NumberFormat('uk-UA', { maximumFractionDigits: 3 })

export function DropshipModal({
  documentId,
  onClose,
  onPosted,
}: {
  documentId: string
  onClose: () => void
  onPosted: () => void
}) {
  const preview = useRegister<DropshipPreviewDto>(`documents/${documentId}/dropship-preview`)
  const suppliersQuery = useRegister<Page<Partner>>('partners?role=supplier&pageSize=100')
  const [busy, setBusy] = useState(false)
  const data = preview.data

  return (
    <Modal
      opened
      onClose={busy ? () => {} : onClose}
      title={<MetricLabel icon={IconTruckDelivery}>Пряма поставка / дозакупівля у постачальника</MetricLabel>}
      size="xl"
    >
      {!data ? (
        <PageState kind={preview.status === 'ready' ? 'empty' : preview.status} onRetry={preview.reload} />
      ) : (
        <DropshipModalForm
          key={data.revision}
          documentId={documentId}
          data={data}
          initialSuppliers={(suppliersQuery.data?.items ?? []).filter((p) => !p.mergedInto)}
          busy={busy}
          setBusy={setBusy}
          onReloadPreview={preview.reload}
          onClose={onClose}
          onPosted={onPosted}
        />
      )}
    </Modal>
  )
}

function DropshipSupplierSelect({
  line,
  value,
  initialSuppliers,
  onSelect,
}: {
  line: DropshipPreviewLine
  value: string | null
  initialSuppliers: Partner[]
  onSelect: (partnerId: string | null) => void
}) {
  const [dropdownOpened, setDropdownOpened] = useState(false)
  const [selectedCache, setSelectedCache] = useState<{ value: string; label: string } | null>(null)

  const pricelistOptions = useMemo(
    () =>
      line.suppliers.map((s) => ({
        value: s.partnerId,
        label: s.hasPricelist
          ? `${s.partnerTitle} · ${qtyFmt.format(s.stockQuantity)} ${line.unit} · ${money(s.purchasePrice.toFixed(2), 'UAH')}`
          : `${s.partnerTitle} (остання закупівля ${money(s.purchasePrice.toFixed(2), 'UAH')})`,
        partnerTitle: s.partnerTitle,
      })),
    [line.suppliers, line.unit],
  )
  const pricelistIds = useMemo(() => new Set(line.suppliers.map((s) => s.partnerId)), [line.suppliers])

  const initialLabel = useMemo(() => {
    if (!value) return ''
    const fromPricelist = pricelistOptions.find((o) => o.value === value)
    if (fromPricelist) return fromPricelist.label
    const fromInitial = initialSuppliers.find((p) => p.id === value)
    return fromInitial?.title ?? ''
  }, [initialSuppliers, pricelistOptions, value])

  const searchSuppliers = useCallback(async (q: string, signal: AbortSignal) => {
    const qs = new URLSearchParams({ role: 'supplier', pageSize: '100' })
    if (q) qs.set('q', q)
    const res = await read<Page<Partner>>('partners?' + qs.toString(), { signal })
    return res.response.ok && res.data ? res.data.items.filter((p) => !p.mergedInto) : []
  }, [])

  const supplierSearch = useAccountingAsyncSelect<Partner>({
    search: searchSuppliers,
    minLength: 1,
    debounceMs: 250,
    enabled: dropdownOpened,
    initialLabel,
    fetchWhenEmpty: true,
  })

  const activeQuery = supplierSearch.query.trim()

  const supplierOptions = useMemo(() => {
    const filteredPricelist = activeQuery
      ? searchRecords(pricelistOptions, activeQuery, {
          fields: [
            { name: 'title', weight: 10, value: (o) => o.partnerTitle },
            { name: 'label', weight: 6, value: (o) => o.label },
          ],
        }).map((m) => ({ value: m.item.value, label: m.item.label }))
      : pricelistOptions.map((o) => ({ value: o.value, label: o.label }))

    const remotePool = dropdownOpened && (supplierSearch.items.length > 0 || activeQuery)
      ? supplierSearch.items
      : initialSuppliers

    const otherPartners = [...remotePool]
      .filter((p) => !pricelistIds.has(p.id))
      .sort((a, b) => {
        if (activeQuery) return 0
        const aSup = a.category === 'Постачальники' ? 0 : 1
        const bSup = b.category === 'Постачальники' ? 0 : 1
        return aSup - bSup || ukCompare(a.title, b.title)
      })
      .map((p) => ({ value: p.id, label: p.title }))

    if (
      value &&
      !filteredPricelist.some((o) => o.value === value) &&
      !otherPartners.some((o) => o.value === value)
    ) {
      const preserved =
        selectedCache?.value === value
          ? selectedCache
          : pricelistOptions.find((o) => o.value === value)
            ? { value, label: pricelistOptions.find((o) => o.value === value)!.label }
            : initialSuppliers.find((p) => p.id === value)
              ? { value, label: initialSuppliers.find((p) => p.id === value)!.title }
              : null
      if (preserved) {
        otherPartners.unshift({ value: preserved.value, label: preserved.label })
      }
    }

    return [
      ...(filteredPricelist.length > 0
        ? [{ group: 'Є в прайсі / історії закупівель', items: filteredPricelist }]
        : []),
      ...(otherPartners.length > 0
        ? [{ group: 'Інші постачальники', items: otherPartners }]
        : []),
    ]
  }, [activeQuery, dropdownOpened, initialSuppliers, pricelistIds, pricelistOptions, selectedCache, supplierSearch.items, value])

  return (
    <Select
      size="xs"
      searchable
      clearable
      filter={serverPassthroughFilter}
      rightSection={supplierSearch.loading ? <Loader size={12} /> : undefined}
      placeholder="Оберіть постачальника…"
      value={value}
      searchValue={supplierSearch.searchValue}
      onSearchChange={supplierSearch.onSearchChange}
      onDropdownOpen={() => setDropdownOpened(true)}
      onDropdownClose={() => setDropdownOpened(false)}
      nothingFoundMessage={supplierSearch.loading ? 'Пошук…' : 'Постачальників не знайдено'}
      data={supplierOptions}
      onChange={(val, item) => {
        setSelectedCache(val && item ? { value: val, label: item.label } : null)
        supplierSearch.markSelectedLabel(item?.label ?? null)
        onSelect(val)
      }}
    />
  )
}

function DropshipModalForm({
  documentId,
  data,
  initialSuppliers,
  busy,
  setBusy,
  onReloadPreview,
  onClose,
  onPosted,
}: {
  documentId: string
  data: DropshipPreviewDto
  initialSuppliers: Partner[]
  busy: boolean
  setBusy: (v: boolean) => void
  onReloadPreview: () => void
  onClose: () => void
  onPosted: () => void
}) {
  const hasAnyShortage = useMemo(() => data.lines.some((l) => l.shortageQty > 0), [data.lines])
  const [mode, setMode] = useState<'shortage' | 'full'>(() => (hasAnyShortage ? 'shortage' : 'full'))
  const [drafts, setDrafts] = useState<Record<string, LineDraft>>(() => {
    const initialMode: 'shortage' | 'full' = hasAnyShortage ? 'shortage' : 'full'
    const next: Record<string, LineDraft> = {}
    for (const line of data.lines) {
      next[line.productId] = {
        supplierPartnerId: line.suggestedSupplierId,
        dropshipQty: initialMode === 'shortage' ? line.shortageQty : line.requestedQty,
        purchasePrice: line.suggestedPurchasePrice ?? 0,
      }
    }
    return next
  })
  const [trackingNumber, setTrackingNumber] = useState('')
  const [comment, setComment] = useState('')
  const [error, setError] = useState('')

  function applyMode(nextMode: 'shortage' | 'full') {
    setMode(nextMode)
    setDrafts((prev) => {
      const updated = { ...prev }
      for (const line of data.lines) {
        const current = updated[line.productId] ?? {
          supplierPartnerId: line.suggestedSupplierId,
          dropshipQty: 0,
          purchasePrice: line.suggestedPurchasePrice ?? 0,
        }
        updated[line.productId] = {
          ...current,
          dropshipQty: nextMode === 'shortage' ? line.shortageQty : line.requestedQty,
        }
      }
      return updated
    })
  }

  const summary = useMemo(() => {
    let activeCount = 0
    let dropshipCost = 0
    let saleTotal = 0
    let shortageUnfilled = false
    for (const line of data.lines) {
      const d = drafts[line.productId]
      const qty = d?.dropshipQty ?? 0
      const price = d?.purchasePrice ?? 0
      if (qty > 0) {
        activeCount++
        dropshipCost += qty * price
        saleTotal += qty * line.salePrice
      }
      if (line.warehouseAvailable + qty < line.requestedQty - 0.0005) {
        shortageUnfilled = true
      }
    }
    return { activeCount, dropshipCost, saleTotal, shortageUnfilled }
  }, [data.lines, drafts])

  async function handleSubmit() {
    if (busy) return
    const lines = data.lines
      .map((line) => {
        const d = drafts[line.productId]
        return {
          line,
          supplierPartnerId: d?.supplierPartnerId ?? null,
          dropshipQty: d?.dropshipQty ?? 0,
          purchasePrice: d?.purchasePrice ?? 0,
        }
      })
      .filter((x) => x.dropshipQty > 0)

    if (lines.length === 0) {
      setError('Вкажіть кількість від постачальника хоча б для одного товару.')
      return
    }
    const missingSupplier = lines.find((x) => !x.supplierPartnerId)
    if (missingSupplier) {
      setError(`Оберіть постачальника для товару «${missingSupplier.line.title}».`)
      return
    }

    setBusy(true)
    setError('')
    try {
      const res = await save<PostDropshipResultDto>(`documents/${documentId}/dropship-post`, {
        revision: data.revision,
        trackingNumber: trackingNumber.trim() || null,
        comment: comment.trim() || null,
        lines: lines.map((x) => ({
          productId: x.line.productId,
          supplierPartnerId: x.supplierPartnerId,
          dropshipQty: Math.round(x.dropshipQty * 1000) / 1000,
          purchasePrice: Math.round(x.purchasePrice * 100) / 100,
        })),
      })
      if (!res.response.ok || !res.data) {
        setError(problemMessage(res.error, 'Не вдалося оформити пряму поставку.'))
        if (res.response.status === 409) onReloadPreview()
        return
      }
      const nums = res.data.incomingDocuments.map((d) => `№ ${d.number}`).join(', ')
      notifySuccess(`Пряму поставку оформлено! Створено прибуткову ${nums} і проведено видаткову № ${res.data.outgoingNumber}.`)
      onPosted()
    } catch {
      setError('Немає зв’язку із сервером.')
    } finally {
      setBusy(false)
    }
  }

  return (
    <Stack gap="md">
          <Group justify="space-between" align="center" wrap="wrap">
            <div>
              <Text fw={600}>
                Видаткова № {data.number} · {data.partnerTitle}
              </Text>
              <Text size="xs" c="dimmed">
                {data.organization} · Склад: {data.store}
              </Text>
            </div>
            <SegmentedControl
              size="xs"
              value={mode}
              onChange={(v) => applyMode(v as 'shortage' | 'full')}
              data={[
                { value: 'shortage', label: hasAnyShortage ? 'Дозакупити нестачу' : 'Вручну (від 0)' },
                { value: 'full', label: 'Повна пряма поставка (без списання зі складу)' },
              ]}
            />
          </Group>

          <Alert color="blue" variant="light">
            В одній операції система створить і проведе <strong>Прибуткову накладну (пряма поставка)</strong> від обраного постачальника (зафіксує борг постачальнику та спише залишок із його прайсу) і одразу проведе цю <strong>Видаткову накладну</strong> клієнту.
          </Alert>

          <Table.ScrollContainer minWidth={720}>
          <Table striped verticalSpacing="xs">
            <Table.Thead>
              <Table.Tr>
                <Table.Th>Товар</Table.Th>
                <Table.Th style={{ textAlign: 'right' }}>Склад / Треба</Table.Th>
                <Table.Th style={{ minWidth: 230 }}>Постачальник</Table.Th>
                <Table.Th style={{ width: 115 }}>К-сть від пост.</Table.Th>
                <Table.Th style={{ width: 120 }}>Закупівля, ₴</Table.Th>
              </Table.Tr>
            </Table.Thead>
            <Table.Tbody>
              {data.lines.map((line) => {
                const draft = drafts[line.productId] ?? {
                  supplierPartnerId: line.suggestedSupplierId,
                  dropshipQty: 0,
                  purchasePrice: line.suggestedPurchasePrice ?? 0,
                }
                const fromWarehouse = Math.max(0, line.requestedQty - draft.dropshipQty)
                const afterStock = line.warehouseAvailable + draft.dropshipQty - line.requestedQty

                return (
                  <Table.Tr key={line.productId}>
                    <Table.Td>
                      <Text size="sm" fw={500}>{line.title}</Text>
                      <Text size="xs" c="dimmed">
                        <ProductCode id={line.productId} />Арт.: {line.sku} · Продаж: {money(line.salePrice.toFixed(2), 'UAH')}
                      </Text>
                      {draft.dropshipQty > 0 && (
                        <Text size="xs" c="teal">
                          Зі складу ({data.store}): {qtyFmt.format(fromWarehouse)} {line.unit} · Від пост.: {qtyFmt.format(draft.dropshipQty)} {line.unit}
                        </Text>
                      )}
                    </Table.Td>
                    <Table.Td style={{ textAlign: 'right', whiteSpace: 'nowrap' }}>
                      <Text size="xs">
                        Склад: <strong>{qtyFmt.format(line.warehouseAvailable)}</strong>
                      </Text>
                      <Text size="xs">
                        Треба: <strong>{qtyFmt.format(line.requestedQty)}</strong>
                      </Text>
                      {line.shortageQty > 0 && (
                        <Badge size="xs" color={afterStock < 0 ? 'red' : 'teal'} variant="light" mt={2}>
                          {afterStock < 0 ? `Нестача: ${qtyFmt.format(-afterStock)}` : `Нестача ${qtyFmt.format(line.shortageQty)} закрита`}
                        </Badge>
                      )}
                    </Table.Td>
                    <Table.Td>
                      <DropshipSupplierSelect
                        line={line}
                        value={draft.supplierPartnerId}
                        initialSuppliers={initialSuppliers}
                        onSelect={(val) => {
                          const picked = line.suppliers.find((s) => s.partnerId === val)
                          setDrafts((prev) => {
                            const cur = prev[line.productId] ?? draft
                            return {
                              ...prev,
                              [line.productId]: {
                                ...cur,
                                supplierPartnerId: val,
                                purchasePrice: picked ? picked.purchasePrice : 0,
                              },
                            }
                          })
                        }}
                      />
                    </Table.Td>
                    <Table.Td>
                      <NumberInput
                        size="xs"
                        min={0}
                        max={line.requestedQty}
                        decimalScale={3}
                        value={draft.dropshipQty}
                        onChange={(v) =>
                          setDrafts((prev) => {
                            const cur = prev[line.productId] ?? draft
                            return {
                              ...prev,
                              [line.productId]: { ...cur, dropshipQty: typeof v === 'number' ? v : 0 },
                            }
                          })
                        }
                      />
                    </Table.Td>
                    <Table.Td>
                      <NumberInput
                        size="xs"
                        min={0}
                        decimalScale={2}
                        disabled={draft.dropshipQty <= 0}
                        value={draft.purchasePrice}
                        error={draft.dropshipQty > 0 && draft.purchasePrice <= 0 ? 'Вкажіть ціну' : undefined}
                        onChange={(v) =>
                          setDrafts((prev) => {
                            const cur = prev[line.productId] ?? draft
                            return {
                              ...prev,
                              [line.productId]: { ...cur, purchasePrice: typeof v === 'number' ? v : 0 },
                            }
                          })
                        }
                      />
                    </Table.Td>
                  </Table.Tr>
                )
              })}
            </Table.Tbody>
          </Table>
          </Table.ScrollContainer>

          <Group grow>
            <TextInput
              size="xs"
              label="ТТН від постачальника (необов’язково)"
              placeholder="Напр. 20450123456789"
              maxLength={80}
              value={trackingNumber}
              onChange={(e) => setTrackingNumber(e.currentTarget.value)}
            />
            <TextInput
              size="xs"
              label="Коментар"
              placeholder="Напр. пряма відправка на відділення клієнта"
              maxLength={500}
              value={comment}
              onChange={(e) => setComment(e.currentTarget.value)}
            />
          </Group>

          {summary.activeCount > 0 && (
            <Group justify="space-between" p="xs" style={{ background: 'var(--app-ground)', borderRadius: 10 }}>
              <Text size="sm">
                Закупівля у постачальника: <strong>{money(summary.dropshipCost.toFixed(2), 'UAH')}</strong>
              </Text>
              <Text size="sm" c={summary.saleTotal - summary.dropshipCost >= 0 ? 'teal' : 'red'}>
                Маржа за позиціями постачальника:{' '}
                <strong>{money((summary.saleTotal - summary.dropshipCost).toFixed(2), 'UAH')}</strong>
                {summary.saleTotal > 0 && (
                  <> ({Math.round(((summary.saleTotal - summary.dropshipCost) / summary.saleTotal) * 100)}%)</>
                )}
              </Text>
            </Group>
          )}

          {summary.shortageUnfilled && (
            <Alert color="orange">
              Для частини позицій залишку на складі ({data.store}) разом із прямою поставкою все ще не вистачає для проведення видаткової. Збільште кількість від постачальника.
            </Alert>
          )}

          {error && <Alert color="red">{error}</Alert>}

          <Group justify="flex-end">
            <Button variant="default" disabled={busy} onClick={onClose}>
              Скасувати
            </Button>
            <Button
              leftSection={<IconTruckDelivery size={16} />}
              disabled={summary.activeCount === 0 || summary.shortageUnfilled}
              loading={busy}
              onClick={() => void handleSubmit()}
            >
              Оформити пряму поставку й провести
            </Button>
      </Group>
    </Stack>
  )
}
