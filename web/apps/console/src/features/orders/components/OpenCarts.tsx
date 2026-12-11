import { Accordion, CloseButton, Group, Stack, Text, TextInput } from '@mantine/core'
import { IconSearch, IconShoppingCart } from '@tabler/icons-react'
import { formatDateTime, formatMoney } from '@polivalko/shared/lib/format'
import { useCallback, useMemo, useState } from 'react'
import { Link } from 'react-router-dom'
import { usePermissions } from '@/features/auth'
import { useApiQuery } from '@/shared/api/useApiQuery'
import { PermissionKeys } from '@/shared/auth/permissionKeys'
import { useDebouncedSearch } from '@/shared/lib/useDebouncedSearch'
import { AppEditorModal } from '@/shared/ui/AppEditorModal'
import { MetricLabel } from '@/shared/ui/MetricCard'
import { PageState } from '@/shared/ui/PageState'
import { Paginator } from '@/shared/ui/paginator/Paginator'
import { getOpenCarts } from '../api/activityApi'
import { useSalesRefresh } from '../lib/useSalesRefresh'

export function OpenCartsList({ onNavigate }: { onNavigate?: () => void }) {
  const { can } = usePermissions()
  const canViewCustomers = can(PermissionKeys.Customers.View)
  const canViewProducts = can(PermissionKeys.Catalog.ViewProducts)
  const [page, setPage] = useState(1)
  const [pageSize, setPageSize] = useState(20)
  const [q, setQ] = useState('')
  const commitQ = useCallback((next: string) => {
    setQ(next.trim())
    setPage(1)
  }, [])
  const { text, changeText, clear, flush } = useDebouncedSearch(q, commitQ, 250)
  const query = useMemo(() => ({ page, pageSize, q: q || undefined }), [page, pageSize, q])
  const carts = useApiQuery(
    `open-carts:${JSON.stringify(query)}`,
    (signal) => getOpenCarts(query, signal),
    { keepPrevious: true },
  )
  useSalesRefresh(() => { if (!carts.isFetching) carts.reload() })
  const data = carts.data

  return (
    <Stack gap="sm">
      <Group justify="space-between" wrap="wrap" gap="xs" className="orders-carts-toolbar">
        <Group gap="xs" wrap="wrap" style={{ flex: '1 1 240px' }}>
          <TextInput
            size="xs"
            radius="xl"
            style={{ flex: '1 1 220px', maxWidth: 320 }}
            aria-label="Пошук відкритих кошиків"
            placeholder="Покупець, телефон, гість або товар…"
            leftSection={<IconSearch size={14} />}
            rightSection={text ? <CloseButton size="xs" aria-label="Очистити пошук" onClick={clear} /> : null}
            value={text}
            autoComplete="off"
            spellCheck={false}
            onChange={(e) => changeText(e.currentTarget.value)}
            onKeyDown={(e) => {
              if (e.key === 'Enter') flush()
            }}
          />
          <Text size="sm">{data ? `Кошиків: ${data.totalItems}` : 'Завантаження…'}</Text>
        </Group>
        <Paginator
          page={page}
          pageSize={pageSize}
          totalPages={data?.totalPages}
          isLoading={carts.isFetching}
          onPageChange={setPage}
          onPageSizeChange={(next) => {
            setPageSize(next)
            setPage(1)
          }}
          onRefresh={carts.reload}
        />
      </Group>
      {carts.status !== 'ready' ? <PageState kind={carts.status} onRetry={carts.reload} /> :
        !data?.items.length ? <Text className="orders-carts-empty" size="sm">{q ? 'За цим запитом відкритих кошиків не знайдено.' : page === 1 ? 'Відкритих кошиків поки немає.' : 'На цій сторінці вже немає кошиків.'}</Text> :
        <Accordion variant="separated">
          {data.items.map(cart => {
            const ownerTitle = cart.isGuest
              ? `Гість · #${cart.visitorTag || cart.id.slice(-6).toUpperCase()}`
              : (cart.customerName || 'Зареєстрований покупець')
            const contact = [cart.customerPhone, cart.customerEmail].filter(Boolean).join(' · ')
            return (
              <Accordion.Item key={cart.id} value={cart.id}>
                <Accordion.Control>
                  <Group justify="space-between" mr="xs">
                    <Stack gap={2}>
                      <Text fw={600}>{ownerTitle}</Text>
                      <Text size="sm" c="dimmed">
                        {contact ? `${contact} · ` : ''}Оновлено {formatDateTime(cart.updatedAt)} · Позицій {cart.items.length}
                      </Text>
                    </Stack>
                    <Text fw={600}>{formatMoney(cart.subtotal)}</Text>
                  </Group>
                </Accordion.Control>
                <Accordion.Panel>
                  <Stack gap="xs">
                    {cart.customerId && canViewCustomers && (
                      <Text size="xs">
                        <Link to={`/sales/customers/accounts/${cart.customerId}`} onClick={onNavigate}>
                          Відкрити кабінет покупця →
                        </Link>
                      </Text>
                    )}
                    {cart.items.map(line => {
                      const ext = line as typeof line & { inStock?: boolean; deliveryNote?: string | null }
                      const stockLabel = ext.inStock === false
                        ? 'Немає в наявності'
                        : ext.deliveryNote
                          ? `У наявності (${ext.deliveryNote})`
                          : 'У наявності'
                      return (
                        <Group key={line.productId} justify="space-between" className="orders-cart-product">
                          <Stack gap={0}>
                            <Text size="sm" fw={500}>
                              {canViewProducts ? (
                                <Link to={`/catalog/products/${line.productId}`} onClick={onNavigate}>{line.name}</Link>
                              ) : (
                                line.name
                              )}
                            </Text>
                            <Text size="xs" c="dimmed">{line.sku || line.productId} · {stockLabel}</Text>
                          </Stack>
                          <Text size="sm">{line.quantity} шт. × {formatMoney(line.unitPrice)}</Text>
                        </Group>
                      )
                    })}
                  </Stack>
                </Accordion.Panel>
              </Accordion.Item>
            )
          })}
        </Accordion>}
    </Stack>
  )
}

export function OpenCarts({ onClose }: { onClose: () => void }) {
  return (
    <AppEditorModal opened onClose={onClose} className="orders-carts" title={<MetricLabel icon={IconShoppingCart}>Відкриті кошики покупців</MetricLabel>} size="standard">
      <OpenCartsList onNavigate={onClose} />
    </AppEditorModal>
  )
}
