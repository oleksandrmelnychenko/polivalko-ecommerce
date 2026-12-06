import {
  ActionIcon,
  Alert,
  Button,
  Checkbox,
  Group,
  NumberInput,
  SegmentedControl,
  Select,
  Stack,
  Table,
  Text,
  TextInput,
  Textarea,
} from '@mantine/core'
import { IconPlus, IconShoppingBag, IconTrash } from '@tabler/icons-react'
import { useEffect, useMemo, useState, type FormEvent } from 'react'
import { newIdempotencyKey } from '@polivalko/shared/api/browser'
import { formatMoney } from '@polivalko/shared/lib/format'
import { api } from '@/shared/api/client'
import { withCsrf } from '@/shared/api/csrf'
import { fieldErrors, problemMessage } from '@/shared/api/problem'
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

  const [customerName, setCustomerName] = useState('')
  const [customerPhone, setCustomerPhone] = useState('+380')
  const [customerEmail, setCustomerEmail] = useState('')
  const [noCallback, setNoCallback] = useState(false)

  const [deliveryMethod, setDeliveryMethod] = useState<'pickup' | 'nova_poshta' | 'nova_poshta_courier'>('pickup')
  const [settlementQuery, setSettlementQuery] = useState('')
  const [settlements, setSettlements] = useState<DeliveryRef[]>([])
  const [settlementRef, setSettlementRef] = useState<string | null>(null)
  const [warehouses, setWarehouses] = useState<DeliveryRef[]>([])
  const [warehouseRef, setWarehouseRef] = useState<string | null>(null)
  const [street, setStreet] = useState('')
  const [house, setHouse] = useState('')
  const [apartment, setApartment] = useState('')

  const [paymentMethod, setPaymentMethod] = useState<string>('pay_on_pickup')
  const [comment, setComment] = useState('')
  const [internalNote, setInternalNote] = useState('')

  const [lines, setLines] = useState<DraftLine[]>([])
  const [productQuery, setProductQuery] = useState('')
  const [hits, setHits] = useState<SearchHit[]>([])
  const [pickedProduct, setPickedProduct] = useState<string | null>(null)

  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')

  // Search products
  useEffect(() => {
    const q = productQuery.trim()
    if (q.length < 2) return
    let active = true
    const timer = window.setTimeout(() => {
      void api
        .GET('/api/v1/console/catalog/products', { params: { query: { q, pageSize: 20 } } })
        .then((res) => {
          if (!active || !res.data) return
          setHits(
            res.data.items.map((p) => ({
              id: p.id,
              sku: p.sku,
              name: p.name,
              price: Number(p.price?.value ?? 0),
              available: Math.floor(p.availableQuantity),
            })),
          )
        })
        .catch(() => {})
    }, 250)
    return () => {
      active = false
      window.clearTimeout(timer)
    }
  }, [productQuery])

  // Search Nova Poshta settlements
  useEffect(() => {
    if (deliveryMethod === 'pickup') return
    const q = settlementQuery.trim()
    if (q.length < 2) return
    let active = true
    const timer = window.setTimeout(() => {
      void api
        .GET('/api/v1/delivery/np/settlements', { params: { query: { q } } })
        .then((res) => {
          if (!active || !res.data) return
          setSettlements(res.data.map((s) => ({ ref: s.ref, label: s.name })))
        })
        .catch(() => {})
    }, 250)
    return () => {
      active = false
      window.clearTimeout(timer)
    }
  }, [deliveryMethod, settlementQuery])

  // Load warehouses for selected settlement
  useEffect(() => {
    if (deliveryMethod !== 'nova_poshta' || !settlementRef) return
    let active = true
    void api
      .GET('/api/v1/delivery/np/warehouses', { params: { query: { settlementRef } } })
      .then((res) => {
        if (!active || !res.data) return
        setWarehouses(res.data.map((w) => ({ ref: w.ref, label: `${w.name} (${w.address})` })))
      })
      .catch(() => {})
    return () => {
      active = false
    }
  }, [deliveryMethod, settlementRef])

  const existingIds = useMemo(() => new Set(lines.map((l) => l.productId)), [lines])
  const selectableHits = useMemo(() => hits.filter((h) => !existingIds.has(h.id) && h.price > 0), [hits, existingIds])
  const total = useMemo(() => lines.reduce((sum, l) => sum + l.unitPrice * l.quantity, 0), [lines])

  function addProduct() {
    const hit = hits.find((h) => h.id === pickedProduct)
    if (!hit || existingIds.has(hit.id)) return
    setLines((prev) => [...prev, { productId: hit.id, sku: hit.sku, name: hit.name, unitPrice: hit.price, quantity: 1 }])
    setPickedProduct(null)
    setProductQuery('')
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
    setBusy(true)
    setError('')
    try {
      const result = await withCsrf((headers) =>
        createConsoleOrder(headers, idempotencyKey, {
          items: lines.map((l) => ({ productId: l.productId, quantity: l.quantity })),
          customerName,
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
          <Group grow>
            <TextInput
              label="Ім’я та прізвище покупця"
              required
              maxLength={100}
              value={customerName}
              onChange={(e) => setCustomerName(e.currentTarget.value)}
            />
            <TextInput
              label="Телефон (+380...)"
              required
              maxLength={20}
              value={customerPhone}
              onChange={(e) => setCustomerPhone(e.currentTarget.value)}
            />
            <TextInput
              label="Email (необов’язково)"
              type="email"
              maxLength={200}
              value={customerEmail}
              onChange={(e) => setCustomerEmail(e.currentTarget.value)}
            />
          </Group>

          <SegmentedControl
            value={deliveryMethod}
            onChange={changeDelivery}
            data={[
              { value: 'pickup', label: 'Самовивіз' },
              { value: 'nova_poshta', label: 'Нова пошта (відділення)' },
              { value: 'nova_poshta_courier', label: 'Кур’єр Нової пошти' },
            ]}
          />

          {deliveryMethod !== 'pickup' && (
            <Group grow align="start">
              <Select
                label="Населений пункт (Нова пошта)"
                placeholder="Введіть назву міста…"
                searchable
                filter={({ options }) => options}
                required
                searchValue={settlementQuery}
                onSearchChange={setSettlementQuery}
                value={settlementRef}
                onChange={(val) => {
                  setSettlementRef(val)
                  setWarehouseRef(null)
                  setWarehouses([])
                }}
                data={settlements.map((s) => ({ value: s.ref, label: s.label }))}
              />
              {deliveryMethod === 'nova_poshta' ? (
                <Select
                  label="Відділення або поштомат"
                  placeholder={settlementRef ? 'Оберіть відділення…' : 'Спочатку оберіть місто'}
                  searchable
                  required
                  disabled={!settlementRef}
                  value={warehouseRef}
                  onChange={setWarehouseRef}
                  data={warehouses.map((w) => ({ value: w.ref, label: w.label }))}
                />
              ) : null}
            </Group>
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
              placeholder="Пошук за назвою або артикулом (від 2 символів)…"
              searchable
              filter={({ options }) => options}
              clearable
              searchValue={productQuery}
              onSearchChange={setProductQuery}
              value={pickedProduct}
              onChange={setPickedProduct}
              nothingFoundMessage={productQuery.trim().length < 2 ? 'Введіть назву або артикул' : 'Нічого не знайдено'}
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
                      <Text size="xs" c="dimmed">{line.sku}</Text>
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
            <Button type="submit" loading={busy} disabled={lines.length === 0 || !customerName.trim() || !customerPhone.trim()}>
              Створити замовлення
            </Button>
          </Group>
        </Stack>
      </form>
    </AppEditorModal>
  )
}
