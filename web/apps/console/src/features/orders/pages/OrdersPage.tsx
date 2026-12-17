import { Button, Menu, Stack, Text, Tooltip } from '@mantine/core'
import { useMediaQuery } from '@mantine/hooks'
import { IconChevronDown, IconDots, IconDownload, IconPlus, IconShoppingCart, IconTruckDelivery } from '@tabler/icons-react'
import { useCallback, useMemo, useState } from 'react'
import { useLocation, useNavigate } from 'react-router-dom'
import type { OrderStatus } from '@polivalko/shared/api/types'
import { orderStatusLabel } from '@polivalko/shared/lib/labels'
import { Can, usePermissions } from '@/features/auth'
import { withCsrf } from '@/shared/api/csrf'
import { problemMessage } from '@/shared/api/problem'
import { useApiQuery } from '@/shared/api/useApiQuery'
import { PermissionKeys } from '@/shared/auth/permissionKeys'
import { notifySummaryStale } from '@/shared/lib/events'
import { DataTable } from '@/shared/ui/data-table/DataTable'
import type { DataTableSortingState } from '@/shared/ui/data-table/types'
import { usePageSelection } from '@/shared/ui/data-table/usePageSelection'
import { ListPage, ListPageBody } from '@/shared/ui/ListPage'
import { SalesRegister } from '@/shared/sales/SalesRegister'
import { notifyError, notifySuccess } from '@/shared/ui/notify'
import { PageHeader } from '@/shared/ui/PageHeader'
import { Paginator } from '@/shared/ui/paginator/Paginator'
import { changeOrderStatus, exportOrders, getOrderCounts, getOrders, type OrderRow } from '../api/ordersApi'
import { CreateOrderModal } from '../components/CreateOrderModal'
import { OrdersBulkMenu } from '../components/OrdersBulkBar'
import { OpenCarts } from '../components/OpenCarts'
import { useSalesRefresh } from '../lib/useSalesRefresh'
import { OrdersBulkConfirm } from '../components/OrdersBulkConfirm'
import { mobileOrdersColumns, ordersColumns } from '../components/ordersColumns'
import { OrdersFilters } from '../components/OrdersFilters'
import { hasActiveFilters, orderHref, sortingToSort, sortToSorting, toApiFilters, toListQuery } from '../lib/orderFilters'
import { statusProblemText } from '../lib/statusProblem'
import { useOrdersState } from '../lib/useOrdersState'
import '@/shared/sales/sales-list.css'
import './orders.css'

const getRowId = (row: OrderRow) => row.number
const countFormat = new Intl.NumberFormat('uk-UA')
const BULK_COMMENT = 'Масова зміна статусу'

export function OrdersPage() {
  const compactList = useMediaQuery('(max-width: 54em)')
  const location = useLocation()
  const navigate = useNavigate()
  const backTo = `/sales/orders${location.search}`
  const { can, isSuperuser } = usePermissions()
  const { state, params, update, reset } = useOrdersState()
  const listQuery = useMemo(() => toListQuery(state), [state])
  const countsQuery = useMemo(() => toApiFilters(state), [state])
  const orders = useApiQuery(`orders:${JSON.stringify(listQuery)}`, (signal) => getOrders(listQuery, signal), { keepPrevious: true })
  const counts = useApiQuery(`orders-counts:${JSON.stringify(countsQuery)}`, (signal) => getOrderCounts(countsQuery, signal), { keepPrevious: true })
  const filtered = hasActiveFilters(state)
  const canChangeStatus = can(PermissionKeys.Orders.ChangeStatus)

  const page = orders.data
  const failed = orders.status === 'error' || orders.status === 'forbidden'
  const rows = useMemo(() => (failed ? [] : (page?.items ?? [])), [failed, page])
  const rowIds = useMemo(() => rows.map(getRowId), [rows])
  const { selected, select, clear: clearSelection } = usePageSelection(params.toString(), rowIds, 'sales-orders')
  const [bulkStatus, setBulkStatus] = useState<OrderStatus | null>(null)
  const [confirming, setConfirming] = useState(false)
  const [contextMenu, setContextMenu] = useState<{ x: number; y: number } | null>(null)
  const handleListContextMenu = useCallback(
    (event: React.MouseEvent<HTMLDivElement>) => {
      if (!canChangeStatus || selected.size === 0) return
      event.preventDefault()
      setContextMenu({ x: event.clientX, y: event.clientY })
    },
    [canChangeStatus, selected.size],
  )
  const [busy, setBusy] = useState(false)
  const [exporting, setExporting] = useState(false)
  const [showCarts, setShowCarts] = useState(false)
  const [creatingOrder, setCreatingOrder] = useState(false)
  useSalesRefresh(() => {
    if (!orders.isFetching && !counts.isFetching && !busy && !confirming && !showCarts && !creatingOrder) {
      orders.reload()
      counts.reload()
    }
  })

  const sorting = useMemo(() => sortToSorting(state.sort), [state.sort])
  const onSortingChange = useCallback((next: DataTableSortingState) => update({ sort: sortingToSort(next) }), [update])
  const onRowClick = useCallback((row: OrderRow) => navigate(orderHref(row.number), { state: { backTo } }), [backTo, navigate])
  const tableSelection = useMemo(
    () =>
      canChangeStatus
        ? {
            selected,
            onChange: select,
            rowLabel: (id: string) => `Вибрати замовлення ${id}`,
          }
        : undefined,
    [canChangeStatus, selected, select],
  )

  function reloadAll() {
    orders.reload()
    counts.reload()
    notifySummaryStale()
  }

  async function applyBulk(cancelReason: string) {
    if (!bulkStatus) return
    const numbers = [...selected]
    if (numbers.length === 0) return
    const reason = bulkStatus === 'cancelled' ? cancelReason.trim() : BULK_COMMENT
    if (!reason) return
    setBusy(true)
    let done = 0
    const skipped: string[] = []
    const BULK_CONCURRENCY = 5
    for (let i = 0; i < numbers.length; i += BULK_CONCURRENCY) {
      const batch = numbers.slice(i, i + BULK_CONCURRENCY)
      const results = await Promise.all(
        batch.map(async (number) => {
          try {
            const result = await withCsrf((headers) => changeOrderStatus(headers, number, { status: bulkStatus, reason }))
            if (result.data) return { ok: true as const }
            return { ok: false as const, message: `${number}: ${statusProblemText(result.error, 'не змінено').replace(/\.$/, '')}` }
          } catch {
            return { ok: false as const, message: `${number}: немає зв'язку з сервером` }
          }
        }),
      )
      for (const r of results) {
        if (r.ok) done += 1
        else skipped.push(r.message)
      }
    }
    setBusy(false)
    setConfirming(false)
    clearSelection()
    setBulkStatus(null)
    const label = orderStatusLabel[bulkStatus]
    if (skipped.length === 0) notifySuccess(`Статус «${label}» встановлено для ${done} з ${numbers.length}.`)
    else notifyError(`Статус «${label}» встановлено для ${done} з ${numbers.length}. Пропущено: ${skipped.join('; ')}.`)
    reloadAll()
  }

  async function exportCsv() {
    setExporting(true)
    const search = new URLSearchParams()
    for (const [key, value] of Object.entries({ ...listQuery, page: undefined, pageSize: undefined })) {
      if (value !== undefined && value !== '') search.set(key, String(value))
    }
    const ok = await exportOrders(search).catch(() => false)
    setExporting(false)
    if (!ok) notifyError('Не вдалося експортувати CSV. Спробуйте ще раз.')
  }

  const emptyText = failed ? (
    <Stack align="center" gap={8}>
      <Text size="sm">{problemMessage(orders.problem, orders.status === 'forbidden' ? 'Недостатньо прав, щоб переглядати замовлення.' : 'Не вдалося завантажити замовлення.')}</Text>
      {orders.status === 'error' ? (
        <Button size="xs" variant="default" onClick={orders.reload}>
          Спробувати ще раз
        </Button>
      ) : null}
    </Stack>
  ) : filtered || state.status ? (
    'За цими умовами замовлень немає.'
  ) : (
    'Замовлень ще немає.'
  )

  const pager = (
    <Paginator
      page={state.page}
      pageSize={state.pageSize}
      totalPages={page?.totalPages}
      isLoading={orders.isFetching}
      onPageChange={(next) => update({ page: next })}
      onPageSizeChange={(size) => update({ pageSize: size })}
      onRefresh={reloadAll}
    />
  )

  return (
    <ListPage className="sales-list-page orders-list-page">
      <PageHeader
        title="Замовлення"
        actions={
          <>
            <Button
              className="orders-invoice-filter"
              variant={state.invoicePending === 'true' ? 'filled' : 'default'}
              color="orange"
              radius="xl"
              aria-pressed={state.invoicePending === 'true'}
              onClick={() => update({ invoicePending: state.invoicePending === 'true' ? null : 'true', status: null })}
            >
              Надіслати рахунок{counts.data?.invoicePending ? ` · ${countFormat.format(counts.data.invoicePending)}` : ''}
            </Button>
            <Tooltip label="Показати замовлення, що потребують дозакупівлі">
              <Button
                variant={state.shortage === 'true' ? 'filled' : 'default'}
                color={state.shortage === 'true' ? 'orange' : undefined}
                radius="xl"
                aria-pressed={state.shortage === 'true'}
                aria-label="Потребують дозакупівлі"
                leftSection={<IconTruckDelivery size={15} />}
                onClick={() => update({ shortage: state.shortage === 'true' ? null : 'true' })}
              >
                {state.shortage === 'true' && page && page.totalItems > 0
                  ? `Дозакупівля · ${countFormat.format(page.totalItems)}`
                  : 'Дозакупівля'}
              </Button>
            </Tooltip>
            {isSuperuser && (
              <Menu position="bottom-end" shadow="md">
                <Menu.Target>
                  <Button
                    radius="xl"
                    variant="default"
                    loading={exporting}
                    leftSection={<IconDots size={16} />}
                    rightSection={<IconChevronDown size={15} />}
                  >
                    Ще
                  </Button>
                </Menu.Target>
                <Menu.Dropdown>
                  <Menu.Item leftSection={<IconShoppingCart size={15} />} onClick={() => setShowCarts(true)}>
                    Відкриті кошики
                  </Menu.Item>
                  {can(PermissionKeys.Orders.Export) ? (
                    <Menu.Item leftSection={<IconDownload size={15} stroke={1.8} />} disabled={exporting} onClick={() => void exportCsv()}>
                      Експорт у CSV
                    </Menu.Item>
                  ) : null}
                </Menu.Dropdown>
              </Menu>
            )}
            <Can permission={PermissionKeys.Orders.ChangeStatus}>
              <Button radius="xl" leftSection={<IconPlus size={16} />} onClick={() => setCreatingOrder(true)}>
                Нове замовлення
              </Button>
            </Can>
          </>
        }
      />
      {isSuperuser && showCarts && <OpenCarts onClose={() => setShowCarts(false)} />}
      {creatingOrder && (
        <CreateOrderModal
          close={() => setCreatingOrder(false)}
          onCreated={(created) => {
            setCreatingOrder(false)
            reloadAll()
            navigate(orderHref(created.number), { state: { backTo } })
          }}
        />
      )}
      <SalesRegister ariaLabel="Замовлення">

      <OrdersFilters
        state={state}
        counts={counts.status === 'ready' ? counts.data : undefined}
        filtered={filtered}
        update={update}
        reset={reset}
        actions={
          <>
            {page ? <span className="app-filter-summary">Знайдено: {countFormat.format(page.totalItems)}</span> : null}
            {pager}
          </>
        }
      />

      <ListPageBody>
        <div className="orders-list-surface" onContextMenu={handleListContextMenu}>
          <DataTable
            ariaLabel="Замовлення"
            columns={compactList ? mobileOrdersColumns : ordersColumns}
            data={rows}
            density={compactList ? 'normal' : 'compact'}
            getRowId={getRowId}
            isLoading={orders.isLoading}
            isFetching={orders.isFetching}
            minWidth={compactList ? 0 : 860}
            intrinsicColumns={!compactList}
            height="100%"
            manualSorting
            sorting={sorting}
            onSortingChange={onSortingChange}
            onRowClick={onRowClick}
            selection={tableSelection}
            emptyText={emptyText}
            footer={
              selected.size > 0 ? (
                <>
                  <span className="app-bulk-hint">
                    Вибрано: <b>{selected.size}</b> · ПКМ для дій
                  </span>
                  {pager}
                </>
              ) : (
                pager
              )
            }
          />
        </div>
      </ListPageBody>

      {contextMenu && selected.size > 0 ? (
        <OrdersBulkMenu
          position={contextMenu}
          count={selected.size}
          busy={busy}
          onSelectStatus={(nextStatus) => {
            setBulkStatus(nextStatus)
            setConfirming(true)
          }}
          onClear={clearSelection}
          onClose={() => setContextMenu(null)}
        />
      ) : null}

      </SalesRegister>
      <OrdersBulkConfirm
        opened={confirming && selected.size > 0}
        status={bulkStatus}
        count={selected.size}
        busy={busy}
        onConfirm={(reason) => void applyBulk(reason)}
        onClose={() => setConfirming(false)}
      />
    </ListPage>
  )
}
