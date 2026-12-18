import { ProductCode } from '@/shared/ui/ProductCode'
import {
  ActionIcon,
  Alert,
  Button,
  Checkbox,
  Group,
  Loader,
  NumberInput,
  SegmentedControl,
  Select,
  SimpleGrid,
  Stack,
  Table,
  Text,
  TextInput,
  Textarea,
} from '@mantine/core'
import { IconPlus, IconShoppingBag, IconTrash } from '@tabler/icons-react'
import { useCallback, useEffect, useMemo, useState, type FormEvent } from 'react'
import { newIdempotencyKey } from '@polivalko/shared/api/browser'
import { formatMoney } from '@polivalko/shared/lib/format'
import { contactErrors, orderName } from '@polivalko/shared/lib/orderContact'
import { api } from '@/shared/api/client'
import { withCsrf } from '@/shared/api/csrf'
import { fieldErrors, problemMessage } from '@/shared/api/problem'
import { serverPassthroughFilter, smartOptionsFilter, useAsyncSelectSearch } from '@/shared/lib/smartSelect'
import { AppEditorModal } from '@/shared/ui/AppEditorModal'
import { MetricLabel } from '@/shared/ui/MetricCard'
import { notifySuccess } from '@/shared/ui/notify'
import type { ConsoleOrder } from '../api/orderDetailApi'
import { createConsoleOrder } from '../api/ordersApi'

type DraftLine = {
  productId: string
  sku: string
  name: string
  unitPrice: number
  quantity: number
}

type SearchHit = {
  id: string
  sku: string
  name: string
  price: number
  available: number
}

type DeliveryRef = { ref: string; label: string }

const uah = (value: number) => formatMoney({ value: value.toFixed(2), currency: 'UAH' })

export function CreateOrderModal({
  close,
  onCreated,
}: {
  close: () => void
  onCreated: (order: ConsoleOrder) => void
}) {
  const [opened, setOpened] = useState(true)
  const [idempotencyKey] = useState(() => newIdempotencyKey())

  const [name, setName] = useState({ lastName: '', firstName: '', middleName: '' })
  const [customerPhone, setCustomerPhone] = useState('')
  const [checked, setChecked] = useState(false)
  const issues = contactErrors(name, customerPhone)
  const [customerEmail, setCustomerEmail] = useState('')
  const [invoiceRequested, setInvoiceRequested] = useState(false)
  const [noCallback, setNoCallback] = useState(false)

  const [deliveryMethod, setDeliveryMethod] = useState<'pickup' | 'nova_poshta' | 'nova_poshta_courier'>('pickup')
  const [selectedSettlement, setSelectedSettlement] = useState<DeliveryRef | null>(null)
  const settlementRef = selectedSettlement?.ref ?? null
  const [warehouses, setWarehouses] = useState<DeliveryRef[]>([])
  const [warehousesLoading, setWarehousesLoading] = useState(false)
  const [warehouseError, setWarehouseError] = useState(false)
  const [retry, setRetry] = useState(0)
  const [warehouseRef, setWarehouseRef] = useState<string | null>(null)
  const [street, setStreet] = useState('')
  const [house, setHouse] = useState('')
  const [apartment, setApartment] = useState('')

  const [paymentMethod, setPaymentMethod] = useState<string>('pay_on_pickup')
  const [comment, setComment] = useState('')
  const [internalNote, setInternalNote] = useState('')

  const [lines, setLines] = useState<DraftLine[]>([])
  const [pickedHit, setPickedHit] = useState<SearchHit | null>(null)
  const [pickedProduct, setPickedProduct] = useState<string | null>(null)

  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')

  const searchProducts = useCallback(async (q: string, signal: AbortSignal): Promise<SearchHit[]> => {
    const res = await api.GET('/api/v1/console/catalog/products', {
      params: { query: { q, archived: false, pageSize: 30 } },
      signal,
    })
    if (!res.data) throw new Error('Не вдалося знайти товари.')
    return res.data.items.map((p) => ({
      id: p.id,
      sku: p.sku,
      name: p.displayName?.trim() || p.name,
      price: Number(p.price?.value ?? 0),
      available: Math.floor(p.availableQuantity),
    }))
  }, [])

  const productSearch = useAsyncSelectSearch({
    search: searchProducts,
    minLength: 2,
    debounceMs: 250,
  })

  const searchSettlements = useCallback(async (q: string, signal: AbortSignal): Promise<DeliveryRef[]> => {
    const res = await api.GET('/api/v1/delivery/np/settlements', { params: { query: { q } }, signal })
    if (!res.data) throw new Error('Не вдалося знайти населений пункт.')
    return res.data.map((s) => ({ ref: s.ref, label: [s.name, s.area].filter(Boolean).join(' · ') }))
  }, [])

  const settlementSearch = useAsyncSelectSearch({
    search: searchSettlements,
    minLength: 2,
    debounceMs: 250,
    enabled: deliveryMethod !== 'pickup',
    fetchWhenEmpty: true,
  })

  // Load warehouses for selected settlement
  useEffect(() => {
    if (deliveryMethod !== 'nova_poshta' || !settlementRef) {
      return undefined
    }
    const controller = new AbortController()
    const timer = window.setTimeout(() => {
      setWarehousesLoading(true)
      setWarehouseError(false)
      void api
        .GET('/api/v1/delivery/np/warehouses', { params: { query: { settlementRef } }, signal: controller.signal })
        .then((res) => {
          if (controller.signal.aborted) return
          if (!res.data) throw new Error()
          setWarehouses(res.data.map((w) => ({ ref: w.ref, label: `${w.name} (${w.address})` })))
        })
        .catch(() => { if (!controller.signal.aborted) setWarehouseError(true) })
        .finally(() => {
          if (!controller.signal.aborted) setWarehousesLoading(false)
        })
    }, 0)
    return () => {
      window.clearTimeout(timer)
      controller.abort()
    }
  }, [deliveryMethod, settlementRef, retry])

  const existingIds = useMemo(() => new Set(lines.map((l) => l.productId)), [lines])
  const selectableHits = useMemo(() => {
    const map = new Map<string, SearchHit>()
    if (pickedHit && !existingIds.has(pickedHit.id) && pickedHit.price > 0) map.set(pickedHit.id, pickedHit)
    for (const h of productSearch.items) {
      if (!existingIds.has(h.id) && h.price > 0) map.set(h.id, h)
    }
    return Array.from(map.values())
  }, [existingIds, pickedHit, productSearch.items])
  const settlementOptions = useMemo(() => {
    const map = new Map<string, string>()
    if (selectedSettlement && settlementSearch.query === selectedSettlement.label) map.set(selectedSettlement.ref, selectedSettlement.label)
    for (const s of settlementSearch.items) map.set(s.ref, s.label)
    return Array.from(map, ([value, label]) => ({ value, label }))
  }, [selectedSettlement, settlementSearch.items, settlementSearch.query])
  const total = useMemo(() => lines.reduce((sum, l) => sum + l.unitPrice * l.quantity, 0), [lines])

  function addProduct() {
    const hit = selectableHits.find((h) => h.id === pickedProduct)
    if (!hit || existingIds.has(hit.id)) return
    setLines((prev) => [...prev, { productId: hit.id, sku: hit.sku, name: hit.name, unitPrice: hit.price, quantity: 1 }])
    setPickedProduct(null)
    setPickedHit(null)
    productSearch.reset('')
  }

  function changeDelivery(next: string) {
    const method = next as 'pickup' | 'nova_poshta' | 'nova_poshta_courier'
    setDeliveryMethod(method)
    if (method === 'pickup' && paymentMethod === 'cash_on_delivery') setPaymentMethod('pay_on_pickup')
    if (method !== 'pickup' && paymentMethod === 'pay_on_pickup') setPaymentMethod('cash_on_delivery')
  }

  async function onSubmit(e: FormEvent) {
    e.preventDefault()
    if (busy || lines.length === 0) return
    setChecked(true)
    if (Object.keys(issues).length) return
    if (deliveryMethod !== 'pickup' && (!settlementRef || settlementSearch.query !== selectedSettlement?.label)) {
      setError('Оберіть населений пункт зі списку Нової пошти.')
      return
    }
    if (deliveryMethod === 'nova_poshta' && !warehouses.some(w => w.ref === warehouseRef)) {
      setError('Оберіть відділення або поштомат для цього населеного пункту.')
      return
    }
    setBusy(true)
    setError('')
    try {
      const result = await withCsrf((headers) =>
        createConsoleOrder(headers, idempotencyKey, {
          items: lines.map((l) => ({ productId: l.productId, quantity: l.quantity })),
          customerName: orderName(name),
          customerPhone,
          customerEmail: customerEmail.trim() || null,
          delivery: {
            method: deliveryMethod,
            settlementRef: deliveryMethod === 'pickup' ? null : settlementRef,
            warehouseRef: deliveryMethod === 'nova_poshta' ? warehouseRef : null,
            address:
              deliveryMethod === 'nova_poshta_courier'
                ? { street, house, apartment: apartment.trim() || null }
                : null,
          },
          paymentMethod,
          comment: comment.trim() || null,
          internalNote: internalNote.trim() || null,
          noCallback,
          invoiceRequested,
        }),
      )
      if (!result.data) {
        const errs = Object.values(fieldErrors(result.error)).join(' ')
        setError(errs || problemMessage(result.error, 'Не вдалося створити замовлення.'))
        return
      }
      notifySuccess(`Замовлення № ${result.data.number} створено.`)
      onCreated(result.data)
      setOpened(false)
    } catch {
      setError('Немає зв’язку із сервером.')
    } finally {
      setBusy(false)
    }
  }

  return (
    <AppEditorModal
      opened={opened}
      onClose={() => { if (!busy) setOpened(false) }}
      onExitTransitionEnd={close}
      size="wide"
      className="ledger-editor"
      title={<MetricLabel icon={IconShoppingBag}>Нове замовлення (телефон / каса)</MetricLabel>}
    >
      <form onSubmit={onSubmit}>
        <Stack gap="sm">
          <SimpleGrid cols={{ base: 1, sm: 3 }} spacing="sm">
            {([['lastName', 'Прізвище'], ['firstName', 'Ім’я'], ['middleName', 'По батькові (за наявності)']] as const).map(([key, label]) => (
              <TextInput key={key} label={label} required={key !== 'middleName'} autoComplete="off" maxLength={50}
                value={name[key]} error={checked && issues[key]}
                onChange={(event) => setName({ ...name, [key]: event.currentTarget.value })} />
            ))}
          </SimpleGrid>
          <SimpleGrid cols={{ base: 1, sm: 2 }} spacing="sm">
            <TextInput
              label="Номер телефону"
              placeholder="+380 67 123 45 67"
              type="tel"
              error={checked && issues.phone}
              required
              maxLength={20}
              value={customerPhone}
              onChange={(e) => setCustomerPhone(e.currentTarget.value)}
            />
            <TextInput
              label="Ел. пошта (необов’язково)"
              type="email"
              maxLength={200}
              value={customerEmail}
              onChange={(e) => setCustomerEmail(e.currentTarget.value)}
            />
          </SimpleGrid>

          <SegmentedControl
            fullWidth
            value={deliveryMethod}
            onChange={changeDelivery}
            data={[
              { value: 'pickup', label: 'Самовивіз' },
              { value: 'nova_poshta', label: 'Нова пошта (відділення)' },
              { value: 'nova_poshta_courier', label: 'Кур’єр Нової пошти' },
            ]}
          />

          {deliveryMethod !== 'pickup' && (
            <SimpleGrid cols={{ base: 1, sm: 2 }} spacing="sm">
              <Select
                label="Населений пункт (Нова пошта)"
                placeholder="Виберіть місто або село"
                searchable
                clearable
                filter={serverPassthroughFilter}
                required
                searchValue={settlementSearch.query}
                onSearchChange={(text) => {
                  if (selectedSettlement && text !== selectedSettlement.label) setWarehouseRef(null)
                  settlementSearch.onSearchChange(text)
                }}
                value={settlementRef}
                rightSection={settlementSearch.loading ? <Loader size={14} /> : undefined}
                error={settlementSearch.error || undefined}
                nothingFoundMessage={
                  settlementSearch.loading
                    ? 'Пошук…'
                    : settlementSearch.query.trim().length < 2
                      ? 'Введіть щонайменше 2 символи'
                      : 'Нічого не знайдено'
                }
                onChange={(val, opt) => {
                  setSelectedSettlement(val && opt ? { ref: val, label: opt.label } : null)
                  if (opt) settlementSearch.suppressNextLabelSearch(opt.label)
                  setWarehouseRef(null)
                  setWarehouses([])
                  setWarehousesLoading(false)
                  setWarehouseError(false)
                }}
                data={settlementOptions}
              />
              {deliveryMethod === 'nova_poshta' ? (
                <Select
                  label="Відділення або поштомат"
                  placeholder={settlementRef ? (warehousesLoading ? 'Завантаження відділень…' : 'Оберіть відділення…') : 'Спочатку оберіть місто'}
                  searchable
                  filter={smartOptionsFilter}
                  required
                  disabled={!settlementRef || warehousesLoading || settlementSearch.query !== selectedSettlement?.label}
                  error={warehouseError && <>Не вдалося завантажити відділення. <Button size="compact-xs" variant="subtle" type="button" onClick={() => setRetry(n => n + 1)}>Повторити</Button></>}
                  rightSection={warehousesLoading ? <Loader size={14} /> : undefined}
                  nothingFoundMessage={warehousesLoading ? 'Завантаження…' : 'Відділень не знайдено'}
                  value={warehouseRef}
                  onChange={setWarehouseRef}
                  data={warehouses.map((w) => ({ value: w.ref, label: w.label }))}
                />
              ) : null}
            </SimpleGrid>
          )}

          {deliveryMethod === 'nova_poshta_courier' && (
            <Group grow>
              <TextInput label="Вулиця" required maxLength={150} value={street} onChange={(e) => setStreet(e.currentTarget.value)} />
              <TextInput label="Будинок" required maxLength={20} value={house} onChange={(e) => setHouse(e.currentTarget.value)} />
              <TextInput label="Квартира" maxLength={20} value={apartment} onChange={(e) => setApartment(e.currentTarget.value)} />
            </Group>
          )}

          <Select
            label="Спосіб оплати"
            required
            value={paymentMethod}
            onChange={(v) => v && setPaymentMethod(v)}
            data={[
              ...(deliveryMethod === 'pickup'
                ? [{ value: 'pay_on_pickup', label: 'У магазині під час самовивозу' }]
                : [{ value: 'cash_on_delivery', label: 'Післяплата' }]),
              { value: 'bank_transfer', label: 'За реквізитами (IBAN)' },
              { value: 'card', label: 'Карткою онлайн' },
            ]}
          />

          <Group align="end" wrap="nowrap">
            <Select
              style={{ flex: 1 }}
              label="Товари замовлення"
              placeholder="Назва, артикул, бренд або штрихкод (від 2 символів)…"
              searchable
              filter={serverPassthroughFilter}
              clearable
              searchValue={productSearch.query}
              onSearchChange={productSearch.onSearchChange}
              value={pickedProduct}
              rightSection={productSearch.loading ? <Loader size={14} /> : undefined}
              error={productSearch.error || undefined}
              onChange={(val, opt) => {
                setPickedProduct(val)
                setPickedHit(val ? selectableHits.find((h) => h.id === val) ?? null : null)
                if (opt) productSearch.suppressNextLabelSearch(opt.label)
              }}
              nothingFoundMessage={
                productSearch.loading
                  ? 'Пошук…'
                  : productSearch.query.trim().length < 2
                    ? 'Введіть назву, артикул або штрихкод'
                    : 'Нічого не знайдено'
              }
              data={selectableHits.map((h) => ({
                value: h.id,
                label: `${h.name} (${h.sku}) · ${uah(h.price)} · доступно ${h.available}`,
                disabled: h.available < 1,
              }))}
            />
            <Button variant="default" leftSection={<IconPlus size={15} />} disabled={!pickedProduct || busy} onClick={addProduct}>
              Додати
            </Button>
          </Group>

          {lines.length > 0 && (
            <Table verticalSpacing={6} horizontalSpacing={8}>
              <Table.Thead>
                <Table.Tr>
                  <Table.Th>Товар</Table.Th>
                  <Table.Th style={{ textAlign: 'right' }}>Ціна</Table.Th>
                  <Table.Th style={{ width: 110 }}>К-сть</Table.Th>
                  <Table.Th style={{ textAlign: 'right' }}>Сума</Table.Th>
                  <Table.Th style={{ width: 38 }} />
                </Table.Tr>
              </Table.Thead>
              <Table.Tbody>
                {lines.map((line) => (
                  <Table.Tr key={line.productId}>
                    <Table.Td>
                      <Text size="sm" fw={500}>{line.name}</Text>
                      <ProductCode id={line.productId} /><Text size="xs" c="dimmed">{line.sku}</Text>
                    </Table.Td>
                    <Table.Td style={{ textAlign: 'right', whiteSpace: 'nowrap' }}>{uah(line.unitPrice)}</Table.Td>
                    <Table.Td>
                      <NumberInput
                        size="xs"
                        min={1}
                        max={999999}
                        allowDecimal={false}
                        disabled={busy}
                        value={line.quantity}
                        onChange={(val) => {
                          const qty = Math.max(1, Math.floor(Number(val) || 1))
                          setLines((prev) => prev.map((item) => (item.productId === line.productId ? { ...item, quantity: qty } : item)))
                        }}
                      />
                    </Table.Td>
                    <Table.Td style={{ textAlign: 'right', whiteSpace: 'nowrap' }}>
                      <strong>{uah(line.unitPrice * line.quantity)}</strong>
                    </Table.Td>
                    <Table.Td>
                      <ActionIcon
                        variant="subtle"
                        color="red"
                        aria-label={`Видалити ${line.name}`}
                        disabled={busy}
                        onClick={() => setLines((prev) => prev.filter((item) => item.productId !== line.productId))}
                      >
                        <IconTrash size={15} />
                      </ActionIcon>
                    </Table.Td>
                  </Table.Tr>
                ))}
              </Table.Tbody>
            </Table>
          )}

          <Group justify="space-between" wrap="wrap">
            <Checkbox label="Потрібен рахунок на оплату" checked={invoiceRequested} onChange={(e) => setInvoiceRequested(e.currentTarget.checked)} />
            <Checkbox label="Не передзвонювати покупцю" checked={noCallback} onChange={(e) => setNoCallback(e.currentTarget.checked)} />
            <Text size="sm">
              Разом: <strong>{uah(total)}</strong>
            </Text>
          </Group>

          <Group grow>
            <Textarea label="Коментар клієнта" autosize minRows={2} maxLength={1000} value={comment} onChange={(e) => setComment(e.currentTarget.value)} />
            <Textarea label="Службова нотатка" autosize minRows={2} maxLength={1000} value={internalNote} onChange={(e) => setInternalNote(e.currentTarget.value)} />
          </Group>

          {error && <Alert color="red" role="alert">{error}</Alert>}

          <Group justify="end">
            <Button variant="default" disabled={busy} onClick={() => setOpened(false)}>Скасувати</Button>
            <Button type="submit" loading={busy} disabled={lines.length === 0}>
              Створити замовлення
            </Button>
          </Group>
        </Stack>
      </form>
    </AppEditorModal>
  )
}
