import { ProductCode } from '@/shared/ui/ProductCode'
import { IconBoxMultiple, IconPackage, IconPencil, IconTruckDelivery } from '@tabler/icons-react'
import { Alert, Badge, Button, Group, Stack, Table, Text } from '@mantine/core'
import { useMemo, useState } from 'react'
import { formatMoney } from '@polivalko/shared/lib/format'
import { thumb } from '@polivalko/shared/lib/images'
import { usePermissions } from '@/features/auth'
import { useRegister } from '@/shared/api/accounting'
import { withCsrf } from '@/shared/api/csrf'
import { NETWORK_ERROR, problemMessage } from '@/shared/api/problem'
import { PermissionKeys } from '@/shared/auth/permissionKeys'
import { siteUrl } from '@/shared/lib/siteUrl'
import { DocumentLink } from '@/shared/ui/DocumentLink'
import { notifyError, notifyInfo, notifySuccess } from '@/shared/ui/notify'
import { allocateOrderShortage, type ConsoleOrder } from '../api/orderDetailApi'
import {
  CrossdockPurchaseModal,
  type OrderProductSupplierStock,
} from './CrossdockPurchaseModal'
import { EditOrderItemsModal } from './EditOrderItemsModal'
import { OrderCard } from './OrderCard'

type LinkedCrossdockDoc = {
  id: string
  number: string
  day: string | null
  status: string
  supplierPartnerId: string | null
  supplierTitle: string | null
  total: number | null
}

const priceFmt = new Intl.NumberFormat('uk-UA', { minimumFractionDigits: 2, maximumFractionDigits: 2 })
const qtyFmt = new Intl.NumberFormat('uk-UA', { maximumFractionDigits: 3 })

const DOC_STATUS_LABELS: Record<string, { label: string; color: string }> = {
  draft: { label: 'Чернетка', color: 'blue' },
  posted: { label: 'Проведено', color: 'teal' },
  cancelled: { label: 'Скасовано', color: 'gray' },
}

export function OrderItemsCard({ order, onChange }: { order: ConsoleOrder; onChange?: (order: ConsoleOrder) => void }) {
  const { can } = usePermissions()
  const [editing, setEditing] = useState(false)
  const [creatingCrossdock, setCreatingCrossdock] = useState(false)
  const [allocating, setAllocating] = useState(false)

  const pieces = order.items.reduce((sum, item) => sum + item.quantity, 0)
  const refunded = Number(order.refundedAmount.value) > 0
  const canEdit = Boolean(onChange && order.canEditItems && can(PermissionKeys.Orders.ChangeStatus))
  const canChangeOrder = can(PermissionKeys.Orders.ChangeStatus)
  const canViewAccounting = can(PermissionKeys.Accounting.View)
  const canEditAccounting = can(PermissionKeys.Accounting.Edit)

  const activeOrder = order.status !== 'cancelled' && order.status !== 'shipped' && order.status !== 'completed'
  const totalShortage = order.shortageQuantity ?? order.items.reduce((sum, i) => sum + (i.shortageQuantity ?? 0), 0)
  const hasShortage = Boolean((order.hasShortage || totalShortage > 0) && activeOrder)

  const shortageProductIds = useMemo(
    () =>
      Array.from(
        new Set(
          order.items
            .filter((i) => (i.shortageQuantity ?? 0) > 0)
            .map((i) => i.productId),
        ),
      )
        .sort()
        .join(','),
    [order.items],
  )

  const supplierStockQuery = useRegister<OrderProductSupplierStock[]>(
    `products/supplier-stock?ids=${shortageProductIds}`,
    canViewAccounting && shortageProductIds.length > 0,
  )

  const linkedDocsQuery = useRegister<LinkedCrossdockDoc[]>(
    `crossdock/orders/${encodeURIComponent(order.number)}/documents`,
    canViewAccounting,
  )

  const supplierStockByProduct = useMemo(
    () => Object.fromEntries((supplierStockQuery.data ?? []).map((s) => [s.productId, s])),
    [supplierStockQuery.data],
  )

  async function handleAllocateShortage() {
    if (allocating || !canChangeOrder) return
    setAllocating(true)
    try {
      const res = await withCsrf((headers) => allocateOrderShortage(headers, order.number))
      if (!res.response.ok || !res.data) {
        notifyError(problemMessage(res.error, 'Не вдалося розподілити складський залишок.'))
        return
      }
      const nextShortage = res.data.shortageQuantity ?? res.data.items.reduce((s, i) => s + (i.shortageQuantity ?? 0), 0)
      onChange?.(res.data)
      if (nextShortage === 0) {
        notifySuccess('Увесь дефіцит покрито зі складу! Замовлення повністю зарезервоване.')
      } else if (nextShortage < totalShortage) {
        notifySuccess(`Частково покрито зі складу. Залишилось дозакупити: ${nextShortage} шт.`)
      } else {
        notifyInfo('Вільного залишку на складі поки немає — спочатку проведіть прибуткову накладну.')
      }
    } catch {
      notifyError(NETWORK_ERROR)
    } finally {
      setAllocating(false)
    }
  }

  const linkedDocs = linkedDocsQuery.data ?? []

  return (
    <>
      <OrderCard
        icon={IconPackage}
        className="order-area-items"
        title="Склад"
        aside={
          <Group gap={6} wrap="wrap">
            <span className="order-card-meta">
              {pieces} шт. · {order.items.length} поз.
            </span>
            {canEdit && (
              <Button size="compact-xs" variant="default" leftSection={<IconPencil size={13} />} onClick={() => setEditing(true)}>
                Редагувати склад
              </Button>
            )}
          </Group>
        }
      >
        {(hasShortage || linkedDocs.length > 0) && (
          <div className="order-no-print" style={{ padding: '10px 14px 4px' }}>
            <Alert color={hasShortage ? 'orange' : 'teal'} variant="light">
              <Stack gap={6}>
                <Group justify="space-between" align="center" wrap="wrap" gap="xs">
                  <Text size="xs" fw={500}>
                    {hasShortage
                      ? `Для цього замовлення потрібна дозакупівля в постачальника (${totalShortage} шт.). Відвантаження заблоковано до повного оприбуткування на склад.`
                      : 'Пов’язані закупівлі (дозакупівля) за цим замовленням:'}
                  </Text>
                  {hasShortage && (
                    <Group gap={6} wrap="wrap">
                      {canEditAccounting && (
                        <Button
                          size="compact-xs"
                          color="orange"
                          variant="filled"
                          leftSection={<IconTruckDelivery size={13} />}
                          onClick={() => setCreatingCrossdock(true)}
                        >
                          Створити прибуткову накладну на дозакупівлю
                        </Button>
                      )}
                      {canChangeOrder && (
                        <Button
                          size="compact-xs"
                          variant="default"
                          leftSection={<IconBoxMultiple size={13} />}
                          loading={allocating}
                          onClick={() => void handleAllocateShortage()}
                        >
                          Закрити дефіцит зі складу
                        </Button>
                      )}
                    </Group>
                  )}
                </Group>

                {linkedDocs.length > 0 && (
                  <Group gap="xs" wrap="wrap">
                    {linkedDocs.map((doc) => {
                      const st = DOC_STATUS_LABELS[doc.status] ?? { label: doc.status, color: 'gray' }
                      return (
                        <Group key={doc.id} gap={4} align="center" wrap="nowrap">
                          {canViewAccounting ? (
                            <DocumentLink id={doc.id}>
                              <Text span size="xs" fw={600}>
                                № {doc.number}
                              </Text>
                            </DocumentLink>
                          ) : (
                            <Text span size="xs" fw={600}>
                              № {doc.number}
                            </Text>
                          )}
                          {doc.supplierTitle && (
                            <Text span size="xs" c="dimmed">
                              ({doc.supplierTitle})
                            </Text>
                          )}
                          <Badge size="xs" variant="light" color={st.color}>
                            {st.label}
                          </Badge>
                        </Group>
                      )
                    })}
                  </Group>
                )}
              </Stack>
            </Alert>
          </div>
        )}

        <Table className="order-table order-items-table" verticalSpacing={8} horizontalSpacing={14}>
          <Table.Thead>
            <Table.Tr>
              <Table.Th scope="col">Товар</Table.Th>
              <Table.Th scope="col" className="is-num order-items-price">
                Ціна
              </Table.Th>
              <Table.Th scope="col" className="is-num">
                Кількість
              </Table.Th>
              <Table.Th scope="col" className="is-num">
                Сума
              </Table.Th>
            </Table.Tr>
          </Table.Thead>
          <Table.Tbody>
            {order.items.map((item) => {
              const reservedQty = item.reservedQuantity ?? 0
              const shortageQty = item.shortageQuantity ?? 0
              const showReservationSplit = activeOrder && (reservedQty > 0 || shortageQty > 0)
              const supplierOffers = shortageQty > 0
                ? (supplierStockByProduct[item.productId]?.offers ?? []).filter((o) => !o.isDisabled)
                : []
              const retailNum = Number(String(item.unitPrice.value).replace(',', '.'))

              return (
                <Table.Tr key={item.productId}>
                  <Table.Td className="order-items-product">
                    <span className="order-product">
                      {item.imageUrl ? (
                        <img className="order-thumb" src={thumb(item.imageUrl, 120)} alt="" loading="lazy" />
                      ) : (
                        <span className="order-thumb" aria-hidden="true" />
                      )}
                      <span className="order-product-text">
                        <a className="order-product-name" href={siteUrl(`/product/${item.slug}`)} target="_blank" rel="noopener noreferrer">
                          {item.name}
                        </a>
                        <ProductCode id={item.productId} /><span className="order-product-sku">{item.sku}</span>
                        {showReservationSplit && (
                          <Group className="order-no-print" gap={4} mt={3} wrap="wrap">
                            <Badge size="xs" variant="light" color={reservedQty > 0 ? 'teal' : 'gray'}>
                              В резерві: {reservedQty} шт.
                            </Badge>
                            {shortageQty > 0 && (
                              <Badge size="xs" variant="light" color="orange">
                                Дозакупівля: {shortageQty} шт.
                              </Badge>
                            )}
                          </Group>
                        )}
                        {shortageQty > 0 && supplierOffers.length > 0 && (
                          <Text className="order-no-print" size="xs" c="dimmed" mt={2}>
                            Постачальники:{' '}
                            {supplierOffers.slice(0, 3).map((o, idx) => {
                              const margin = Number.isFinite(retailNum) && retailNum > 0 && o.purchasePrice > 0
                                ? Math.round(((retailNum - o.purchasePrice) / retailNum) * 100)
                                : null
                              return (
                                <span key={o.offerId}>
                                  {idx > 0 ? ' · ' : ''}
                                  <strong>{o.partnerTitle}</strong> ({priceFmt.format(o.purchasePrice)} ₴
                                  {margin != null ? `, ${margin >= 0 ? '+' : ''}${margin}%` : ''}, зал. {qtyFmt.format(o.stockQuantity)}
                                  {o.isStale ? ', застарів' : ''})
                                </span>
                              )
                            })}
                          </Text>
                        )}
                      </span>
                    </span>
                  </Table.Td>
                  <Table.Td className="is-num order-items-price"><span className="money">{formatMoney(item.unitPrice)}</span></Table.Td>
                  <Table.Td className="is-num order-items-qty">
                    <span className="order-items-unit"><span className="money">{formatMoney(item.unitPrice)}</span> </span>× {item.quantity}
                  </Table.Td>
                  <Table.Td className="is-num is-strong order-items-sum"><span className="money">{formatMoney(item.lineTotal)}</span></Table.Td>
                </Table.Tr>
              )
            })}
          </Table.Tbody>
          <Table.Tfoot>
            <Table.Tr className="order-table-total">
              <Table.Th scope="row" colSpan={3}>
                Разом до сплати
              </Table.Th>
              <Table.Td className="is-num"><span className="money">{formatMoney(order.total)}</span></Table.Td>
            </Table.Tr>
            {refunded ? (
              <Table.Tr>
                <Table.Th scope="row" colSpan={3}>
                  Повернено
                </Table.Th>
                <Table.Td className="is-num"><span className="money">−{formatMoney(order.refundedAmount)}</span></Table.Td>
              </Table.Tr>
            ) : null}
          </Table.Tfoot>
        </Table>
      </OrderCard>

      {editing && onChange && (
        <EditOrderItemsModal
          order={order}
          close={() => setEditing(false)}
          onSaved={(next) => {
            onChange(next)
            setEditing(false)
          }}
        />
      )}

      {creatingCrossdock && (
        <CrossdockPurchaseModal
          order={order}
          supplierStockByProduct={supplierStockByProduct}
          onClose={() => setCreatingCrossdock(false)}
          onCreated={() => {
            linkedDocsQuery.reload()
          }}
        />
      )}
    </>
  )
}
