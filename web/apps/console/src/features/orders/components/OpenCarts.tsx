import { ProductCode } from '@/shared/ui/ProductCode'
import { CloseButton, Group, Stack, Text, TextInput } from '@mantine/core'
import { IconChevronDown, IconChevronRight, IconSearch, IconShoppingCart } from '@tabler/icons-react'
import { formatDateTime, formatMoney } from '@polivalko/shared/lib/format'
import { Fragment, useCallback, useMemo, useState } from 'react'
import { Link } from 'react-router-dom'
import { usePermissions } from '@/features/auth'
import { useApiQuery } from '@/shared/api/useApiQuery'
import { PermissionKeys } from '@/shared/auth/permissionKeys'
import { useDebouncedSearch } from '@/shared/lib/useDebouncedSearch'
import { AppEditorModal } from '@/shared/ui/AppEditorModal'
import { MetricLabel } from '@/shared/ui/MetricCard'
import { PageState } from '@/shared/ui/PageState'
import { TableChip } from '@/shared/ui/TableChip'
import { Paginator } from '@/shared/ui/paginator/Paginator'
import { getOpenCarts, type OpenCartRow } from '../api/activityApi'
import { useSalesRefresh } from '../lib/useSalesRefresh'
import '../pages/activity.css'

export function OpenCartsTable({ items, onNavigate }: { items: OpenCartRow[]; onNavigate?: () => void }) {
  const { can } = usePermissions()
  const canViewCustomers = can(PermissionKeys.Customers.View)
  const canViewProducts = can(PermissionKeys.Catalog.ViewProducts)
  const [expandedIds, setExpandedIds] = useState<ReadonlySet<string>>(() => new Set())

  function toggleRow(id: string) {
    setExpandedIds((prev) => {
      const next = new Set(prev)
      if (next.has(id)) next.delete(id)
      else next.add(id)
      return next
    })
  }

  return (
    <div className="activity-table-wrap">
      <table className="activity-table open-carts-table">
        <thead>
          <tr>
            <th className="open-carts-chevron-col" aria-label="Деталі" />
            <th>Покупець</th>
            <th className="open-carts-sum-col">Сума</th>
            <th>Контакти</th>
            <th>Оновлено</th>
            <th className="activity-num-col">Позицій</th>
          </tr>
        </thead>
        <tbody>
          {items.map((cart) => {
            const expanded = expandedIds.has(cart.id)
            const ownerTitle = cart.isGuest
              ? `Гість · #${cart.visitorTag || cart.id.slice(-6).toUpperCase()}`
              : (cart.customerName || 'Зареєстрований покупець')
            const contact = [cart.customerPhone, cart.customerEmail].filter(Boolean).join(' · ')

            return (
              <Fragment key={cart.id}>
                <tr
                  className={expanded ? 'activity-row open-cart-row is-expanded' : 'activity-row open-cart-row'}
                  onClick={() => toggleRow(cart.id)}
                >
                  <td className="open-carts-chevron-col">
                    <button
                      type="button"
                      className="open-carts-toggle"
                      aria-expanded={expanded}
                      aria-label={expanded ? 'Згорнути кошик' : 'Розгорнути кошик'}
                      onClick={(e) => {
                        e.stopPropagation()
                        toggleRow(cart.id)
                      }}
                    >
                      {expanded ? <IconChevronDown size={14} stroke={1.9} /> : <IconChevronRight size={14} stroke={1.9} />}
                    </button>
                  </td>
                  <td className="activity-cell-who">
                    {cart.customerId && canViewCustomers ? (
                      <Link
                        className="activity-customer-link"
                        to={`/sales/customers/accounts/${cart.customerId}`}
                        onClick={(e) => {
                          e.stopPropagation()
                          onNavigate?.()
                        }}
                      >
                        {ownerTitle}
                      </Link>
                    ) : (
                      <span className={cart.isGuest ? 'open-cart-guest' : 'activity-customer-link'}>{ownerTitle}</span>
                    )}
                  </td>
                  <td className="open-carts-sum-col">{formatMoney(cart.subtotal)}</td>
                  <td className="activity-who-meta">{contact || '—'}</td>
                  <td className="activity-cell-time">
                    <span className="activity-abs">{formatDateTime(cart.updatedAt)}</span>
                  </td>
                  <td className="activity-num-col">{cart.items.length}</td>
                </tr>
                {expanded && (
                  <tr className="open-cart-details-row">
                    <td colSpan={6}>
                      <div className="open-cart-details-inner">
                        <table className="open-cart-items-table">
                          <thead>
                            <tr>
                              <th>Товар</th>
                              <th className="open-cart-items-sku">Артикул</th>
                              <th className="open-cart-items-stock">Наявність</th>
                              <th className="open-cart-items-qty">К-сть</th>
                              <th className="open-cart-items-price">Ціна</th>
                              <th className="open-cart-items-price">Сума</th>
                            </tr>
                          </thead>
                          <tbody>
                            {cart.items.map((line) => {
                              const ext = line as typeof line & { inStock?: boolean; deliveryNote?: string | null }
                              const stockLabel = ext.inStock === false
                                ? 'Немає в наявності'
                                : ext.deliveryNote
                                  ? `У наявності (${ext.deliveryNote})`
                                  : 'У наявності'
                              return (
                                <tr key={line.productId}>
                                  <td>
                                    {canViewProducts ? (
                                      <Link className="activity-product-name" to={`/catalog/products/${line.productId}`} onClick={onNavigate}>
                                        {line.name}
                                      </Link>
                                    ) : (
                                      <span className="activity-product-name">{line.name}</span>
                                    )}
                                  </td>
                                  <td className="activity-product-meta open-cart-items-sku"><ProductCode id={line.productId} />{line.sku || line.productId}</td>
                                  <td className="open-cart-items-stock">
                                    <TableChip tone={ext.inStock === false ? 'danger' : 'success'} value={stockLabel} />
                                  </td>
                                  <td className="open-cart-items-qty">{line.quantity} шт.</td>
                                  <td className="open-cart-items-price">{formatMoney(line.unitPrice)}</td>
                                  <td className="open-cart-items-price">
                                    {formatMoney({
                                      value: String(Number(line.unitPrice.value) * line.quantity),
                                      currency: line.unitPrice.currency,
                                    })}
                                  </td>
                                </tr>
                              )
                            })}
                          </tbody>
                        </table>
                      </div>
                    </td>
                  </tr>
                )}
              </Fragment>
            )
          })}
        </tbody>
      </table>
    </div>
  )
}

export function OpenCartsList({ onNavigate }: { onNavigate?: () => void }) {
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

  const pager = (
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
  )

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
        {pager}
      </Group>
      {carts.status !== 'ready' && !data ? <PageState kind={carts.status} onRetry={carts.reload} /> :
        !data?.items.length ? <Text className="orders-carts-empty" size="sm">{q ? 'За цим запитом відкритих кошиків не знайдено.' : page === 1 ? 'Відкритих кошиків поки немає.' : 'На цій сторінці вже немає кошиків.'}</Text> :
        <div className="orders-carts-card">
          <OpenCartsTable items={data.items} onNavigate={onNavigate} />
          <div className="app-table-bottom-pager">{pager}</div>
        </div>}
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
