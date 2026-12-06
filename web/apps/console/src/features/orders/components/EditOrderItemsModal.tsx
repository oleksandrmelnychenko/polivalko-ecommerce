import { ActionIcon, Alert, Button, Group, NumberInput, Select, Stack, Table, Text, TextInput } from '@mantine/core'
import { IconPackage, IconPlus, IconTrash } from '@tabler/icons-react'
import { useEffect, useMemo, useState, type FormEvent } from 'react'
import { formatMoney } from '@polivalko/shared/lib/format'
import { api } from '@/shared/api/client'
import { withCsrf } from '@/shared/api/csrf'
import { problemMessage } from '@/shared/api/problem'
import { AppEditorModal } from '@/shared/ui/AppEditorModal'
import { MetricLabel } from '@/shared/ui/MetricCard'
import { notifySuccess } from '@/shared/ui/notify'
import { updateOrderItems, type ConsoleOrder } from '../api/orderDetailApi'

type EditLine = {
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

const uah = (value: number) => formatMoney({ value: value.toFixed(2), currency: 'UAH' })

export function EditOrderItemsModal({
  order,
  close,
  onSaved,
}: {
  order: ConsoleOrder
  close: () => void
  onSaved: (next: ConsoleOrder) => void
}) {
  const [opened, setOpened] = useState(true)
  const [lines, setLines] = useState<EditLine[]>(() =>
    order.items.map((i) => ({
      productId: i.productId,
      sku: i.sku,
      name: i.name,
      unitPrice: Number(i.unitPrice.value),
      quantity: i.quantity,
    })),
  )
  const [reason, setReason] = useState('')
  const [search, setSearch] = useState('')
  const [hits, setHits] = useState<SearchHit[]>([])
  const [pickedId, setPickedId] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')

  useEffect(() => {
    const q = search.trim()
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
              available: Math.floor(p.availableQuantity) + (order.items.find((item) => item.productId === p.id)?.quantity ?? 0),
            })),
          )
        })
        .catch(() => {})
    }, 250)
    return () => {
      active = false
      window.clearTimeout(timer)
    }
  }, [search, order.items])

  const existingIds = useMemo(() => new Set(lines.map((l) => l.productId)), [lines])
  const selectableHits = useMemo(
    () => hits.filter((h) => !existingIds.has(h.id) && h.price > 0),
    [hits, existingIds],
  )
  const newTotal = useMemo(() => lines.reduce((sum, l) => sum + l.unitPrice * l.quantity, 0), [lines])

  function addPicked() {
    const hit = hits.find((h) => h.id === pickedId)
    if (!hit || existingIds.has(hit.id)) return
    setLines((prev) => [...prev, { productId: hit.id, sku: hit.sku, name: hit.name, unitPrice: hit.price, quantity: 1 }])
    setPickedId(null)
    setSearch('')
  }

  async function onSubmit(e: FormEvent) {
    e.preventDefault()
    if (busy || lines.length === 0) return
    setBusy(true)
    setError('')
    try {
      const result = await withCsrf((headers) =>
        updateOrderItems(
          headers,
          order.number,
          lines.map((l) => ({ productId: l.productId, quantity: l.quantity })),
          reason.trim() || null,
        ),
      )
      if (!result.data) {
        setError(problemMessage(result.error, 'Не вдалося оновити склад замовлення.'))
        return
      }
      notifySuccess('Склад замовлення оновлено, резерви перераховано.')
      onSaved(result.data)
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
      title={<MetricLabel icon={IconPackage}>Редагування складу замовлення № {order.number}</MetricLabel>}
    >
      <form onSubmit={onSubmit}>
        <Stack gap="sm">
          <Group align="end" wrap="nowrap">
            <Select
              style={{ flex: 1 }}
              label="Додати товар із каталогу"
              placeholder="Введіть щонайменше 2 символи назви або артикулу…"
              searchable
              filter={({ options }) => options}
              clearable
              searchValue={search}
              onSearchChange={setSearch}
              value={pickedId}
              onChange={setPickedId}
              nothingFoundMessage={search.trim().length < 2 ? 'Введіть назву або артикул' : 'Нічого не знайдено'}
              data={selectableHits.map((h) => ({
                value: h.id,
                label: `${h.name} (${h.sku}) · ${uah(h.price)} · доступно ${h.available}`,
                disabled: h.available < 1,
              }))}
            />
            <Button variant="default" leftSection={<IconPlus size={15} />} disabled={!pickedId || busy} onClick={addPicked}>
              Додати
            </Button>
          </Group>

          <Table verticalSpacing={8} horizontalSpacing={10}>
            <Table.Thead>
              <Table.Tr>
                <Table.Th>Товар</Table.Th>
                <Table.Th style={{ textAlign: 'right' }}>Ціна</Table.Th>
                <Table.Th style={{ width: 120 }}>Кількість</Table.Th>
                <Table.Th style={{ textAlign: 'right' }}>Сума</Table.Th>
                <Table.Th style={{ width: 42 }} />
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
                      aria-label={`Прибрати ${line.name}`}
                      disabled={busy || lines.length <= 1}
                      onClick={() => setLines((prev) => prev.filter((item) => item.productId !== line.productId))}
                    >
                      <IconTrash size={15} />
                    </ActionIcon>
                  </Table.Td>
                </Table.Tr>
              ))}
            </Table.Tbody>
          </Table>

          <Group justify="space-between" wrap="wrap">
            <Text size="sm" c="dimmed">
              Було: <strong>{formatMoney(order.total)}</strong>
            </Text>
            <Text size="sm">
              Нова сума: <strong>{uah(newTotal)}</strong>
            </Text>
          </Group>

          <TextInput
            label="Причина зміни (необов’язково)"
            placeholder="Наприклад, клієнт попросив замінити насадку або збільшити кількість"
            maxLength={500}
            value={reason}
            onChange={(e) => setReason(e.currentTarget.value)}
          />

          {error && <Alert color="red" role="alert">{error}</Alert>}

          <Group justify="end">
            <Button variant="default" disabled={busy} onClick={() => setOpened(false)}>Скасувати</Button>
            <Button type="submit" loading={busy} disabled={lines.length === 0}>
              Зберегти склад
            </Button>
          </Group>
        </Stack>
      </form>
    </AppEditorModal>
  )
}
