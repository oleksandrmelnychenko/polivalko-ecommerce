import { ProductCode } from '@/shared/ui/ProductCode'
import { Button, CloseButton, Select, Text, TextInput } from '@mantine/core'
import {
  IconArrowDown,
  IconArrowsSort,
  IconArrowUp,
  IconPhoto,
  IconPlayerPause,
  IconPlayerPlay,
  IconSearch,
} from '@tabler/icons-react'
import { formatDateTime, formatMoney } from '@polivalko/shared/lib/format'
import { thumb } from '@polivalko/shared/lib/images'
import { searchRecords, ukCompare } from '@polivalko/shared/lib/searchEngine'
import { useCallback, useEffect, useMemo, useRef, useState, type MouseEvent } from 'react'
import { Link, useNavigate, useSearchParams } from 'react-router-dom'
import { usePermissions } from '@/features/auth'
import { useApiQuery } from '@/shared/api/useApiQuery'
import { PermissionKeys } from '@/shared/auth/permissionKeys'
import { useDebouncedSearch } from '@/shared/lib/useDebouncedSearch'
import { FilterBar } from '@/shared/ui/FilterBar'
import { ListPage, ListPageBody } from '@/shared/ui/ListPage'
import { PageHeader } from '@/shared/ui/PageHeader'
import { PageState } from '@/shared/ui/PageState'
import { TableChip } from '@/shared/ui/TableChip'
import { Paginator } from '@/shared/ui/paginator/Paginator'
import { normalizePageSize } from '@/shared/ui/paginator/pageSize'
import { SalesRegister } from '@/shared/sales/SalesRegister'
import { getOpenCarts, getShopActivity, type ShopActivityItem } from '../api/activityApi'
import { OpenCartsTable } from '../components/OpenCarts'
import { useActivityStream } from '../lib/useActivityStream'
import { useSalesRefresh } from '../lib/useSalesRefresh'
import '@/shared/sales/sales-list.css'
import './orders.css'
import './activity.css'

type ActivityTab = 'feed' | 'carts' | 'top'
type KindFilter = '' | 'cart' | 'compare' | 'favorite'
type TopSortKey = 'name' | 'cartAdds' | 'compareAdds' | 'favoriteAdds'

const VALID_TABS = new Set<ActivityTab>(['feed', 'carts', 'top'])
const VALID_KINDS = new Set<KindFilter>(['', 'cart', 'compare', 'favorite'])
const ACTIVITY_KINDS: Array<{ value: KindFilter; label: string }> = [
  { value: '', label: 'Усі дії' },
  { value: 'cart', label: 'У кошик · 24 год' },
  { value: 'compare', label: 'Порівняння · 24 год' },
  { value: 'favorite', label: 'Лайки · 24 год' },
]
const countFormat = new Intl.NumberFormat('uk-UA')

function formatRelative(iso: string, nowMs: number): string {
  const sec = Math.max(0, Math.floor((nowMs - Date.parse(iso)) / 1000))
  if (sec < 15) return 'щойно'
  if (sec < 60) return `${sec} с тому`
  const min = Math.floor(sec / 60)
  if (min < 60) return `${min} хв тому`
  const hours = Math.floor(min / 60)
  if (hours < 24) return `${hours} год тому`
  const days = Math.floor(hours / 24)
  return `${days} дн. тому`
}

function ActivityThumb({ url }: { url: string | null | undefined }) {
  const [failed, setFailed] = useState(false)
  if (!url || failed) {
    return (
      <span className="activity-thumb is-empty" aria-hidden="true">
        <IconPhoto size={13} stroke={1.6} />
      </span>
    )
  }
  return (
    <span className="activity-thumb">
      <img src={thumb(url, 120)} alt="" loading="lazy" onError={() => setFailed(true)} />
    </span>
  )
}

function ActionBadge({ item }: { item: ShopActivityItem }) {
  switch (item.kind) {
    case 'cart_add':
      return <TableChip tone="success" value={`У кошик${item.quantity > 1 ? ` +${item.quantity}` : ''}`} />
    case 'cart_remove':
      return <TableChip tone="neutral" value={`З кошика${item.quantity > 1 ? ` −${item.quantity}` : ''}`} />
    case 'compare_add':
      return <TableChip tone="document" value="Порівняння" />
    case 'compare_remove':
      return <TableChip tone="neutral" value="З порівняння" />
    case 'favorite_add':
      return <TableChip tone="danger" value="В обране" />
    case 'favorite_remove':
      return <TableChip tone="neutral" value="З обраного" />
    default:
      return <TableChip tone="neutral" value={item.kind} />
  }
}

export function SalesActivityPage() {
  const navigate = useNavigate()
  const { can } = usePermissions()
  const canViewProducts = can(PermissionKeys.Catalog.ViewProducts)
  const canViewCustomers = can(PermissionKeys.Customers.View)
  const [params, setParams] = useSearchParams()
  const rawTab = params.get('tab') as ActivityTab | null
  const tab: ActivityTab = rawTab && VALID_TABS.has(rawTab) ? rawTab : 'feed'
  const rawKind = (params.get('kind') ?? '') as KindFilter
  const kind: KindFilter = VALID_KINDS.has(rawKind) ? rawKind : ''
  const search = params.get('q')?.trim() ?? ''
  const page = Math.max(1, Number(params.get('page')) || 1)
  const pageSize = normalizePageSize(params.get('pageSize') ?? 30)

  const [topQuery, setTopQuery] = useState('')
  const [topSort, setTopSort] = useState<{ key: TopSortKey; desc: boolean }>({ key: 'cartAdds', desc: true })
  const [cartsPage, setCartsPage] = useState(1)
  const [cartsPageSize, setCartsPageSize] = useState(20)
  const [cartsQ, setCartsQ] = useState('')
  const commitCartsQ = useCallback((next: string) => {
    setCartsQ(next.trim())
    setCartsPage(1)
  }, [])
  const { text: cartsSearchInput, changeText: setCartsSearchInput, clear: clearCartsSearch, flush: flushCartsSearch } = useDebouncedSearch(
    cartsQ,
    commitCartsQ,
    250,
  )
  const [paused, setPaused] = useState(false)
  const [nowMs, setNowMs] = useState(() => Date.now())

  const updateParams = useCallback(
    (patch: Partial<{ tab: ActivityTab; kind: KindFilter; q: string; page: number; pageSize: number }>) => {
      setParams(
        (current) => {
          const next = new URLSearchParams(current)
          if ('tab' in patch) {
            if (!patch.tab || patch.tab === 'feed') next.delete('tab')
            else next.set('tab', patch.tab)
          }
          if ('kind' in patch) {
            if (!patch.kind) next.delete('kind')
            else next.set('kind', patch.kind)
          }
          if ('q' in patch) {
            const v = patch.q?.trim() ?? ''
            if (!v) next.delete('q')
            else next.set('q', v)
          }
          if ('pageSize' in patch) {
            if (!patch.pageSize || patch.pageSize === 30) next.delete('pageSize')
            else next.set('pageSize', String(patch.pageSize))
          }
          if ('page' in patch) {
            if (!patch.page || patch.page <= 1) next.delete('page')
            else next.set('page', String(patch.page))
          } else if ('kind' in patch || 'q' in patch || 'pageSize' in patch) {
            next.delete('page')
          }
          return next
        },
        { replace: true },
      )
    },
    [setParams],
  )

  const commitSearch = useCallback((value: string) => updateParams({ q: value }), [updateParams])
  const { text: searchInput, changeText: setSearchInput, clear: clearSearch, flush: flushSearch } = useDebouncedSearch(
    search,
    commitSearch,
    250,
  )

  useEffect(() => {
    const timer = window.setInterval(() => setNowMs(Date.now()), 15_000)
    return () => window.clearInterval(timer)
  }, [])

  const query = useMemo(
    () => ({
      kind: kind || undefined,
      search: search || undefined,
      page,
      pageSize,
    }),
    [kind, search, page, pageSize],
  )

  const activity = useApiQuery(
    `sales-activity:${JSON.stringify(query)}`,
    (signal) => getShopActivity(query, signal),
    { keepPrevious: true },
  )

  const cartsQuery = useMemo(
    () => ({ page: cartsPage, pageSize: cartsPageSize, q: cartsQ || undefined }),
    [cartsPage, cartsPageSize, cartsQ],
  )
  const openCarts = useApiQuery(
    `open-carts:${JSON.stringify(cartsQuery)}`,
    (signal) => getOpenCarts(cartsQuery, signal),
    { enabled: tab === 'carts', keepPrevious: true },
  )
  useSalesRefresh(() => {
    if (tab === 'carts' && !openCarts.isFetching) openCarts.reload()
  })

  const streamMode = useActivityStream(paused, () => {
    if (!activity.isFetching) {
      setNowMs(Date.now())
      activity.reload()
    }
  })

  // Track newly arrived event IDs so freshly pushed rows pulse subtly once.
  const seenIdsRef = useRef<Set<string> | null>(null)
  const [freshIds, setFreshIds] = useState<ReadonlySet<string>>(() => new Set())
  const items = activity.data?.events.items

  useEffect(() => {
    if (!items) return
    if (seenIdsRef.current === null) {
      seenIdsRef.current = new Set(items.map((item) => item.id))
      return
    }
    const newlyArrived = items.filter((item) => !seenIdsRef.current!.has(item.id)).map((item) => item.id)
    for (const item of items) seenIdsRef.current.add(item.id)
    if (newlyArrived.length === 0) return
    const next = new Set(newlyArrived)
    const frame = window.requestAnimationFrame(() => setFreshIds(next))
    const clear = window.setTimeout(() => setFreshIds(new Set()), 3500)
    return () => {
      window.cancelAnimationFrame(frame)
      window.clearTimeout(clear)
    }
  }, [items])

  const summary = activity.data?.summary
  const topProducts = useMemo(() => activity.data?.topProducts ?? [], [activity.data?.topProducts])
  const visibleTopProducts = useMemo(() => {
    const filtered = topQuery.trim()
      ? searchRecords(topProducts, topQuery, {
          fields: [
            { name: 'name', weight: 10, value: (p) => p.name },
            { name: 'sku', weight: 12, isCode: true, value: (p) => p.sku },
          ],
        }).map((hit) => hit.item)
      : topProducts
    const sorted = [...filtered]
    sorted.sort((a, b) => {
      const mul = topSort.desc ? -1 : 1
      if (topSort.key === 'name') return ukCompare(a.name, b.name) * mul
      const diff = (a[topSort.key] - b[topSort.key]) * mul
      return diff !== 0 ? diff : ukCompare(a.name, b.name)
    })
    return sorted
  }, [topProducts, topQuery, topSort])
  const eventsPage = activity.data?.events

  const kindCounts = useMemo(() => {
    const map = new Map<KindFilter, number>()
    if (!summary) return map
    map.set('', summary.cartAdds24h + summary.compareAdds24h + summary.favoriteAdds24h)
    map.set('cart', summary.cartAdds24h)
    map.set('compare', summary.compareAdds24h)
    map.set('favorite', summary.favoriteAdds24h)
    return map
  }, [summary])

  const kindOptions = useMemo(
    () =>
      ACTIVITY_KINDS.map(({ value, label }) => {
        const count = summary ? (kindCounts.get(value) ?? 0) : null
        return { value, label: count !== null ? `${label} (${count})` : label }
      }),
    [kindCounts, summary],
  )

  function selectKind(next: KindFilter) {
    flushSearch()
    updateParams({ kind: next, tab: 'feed', page: 1 })
  }

  function toggleTopSort(key: TopSortKey) {
    setTopSort((prev) =>
      prev.key === key ? { key, desc: !prev.desc } : { key, desc: key !== 'name' },
    )
  }

  function topSortIcon(key: TopSortKey) {
    if (topSort.key !== key) return <IconArrowsSort size={13} stroke={1.6} style={{ opacity: 0.45 }} aria-hidden="true" />
    return topSort.desc ? <IconArrowDown size={13} stroke={2} aria-hidden="true" /> : <IconArrowUp size={13} stroke={2} aria-hidden="true" />
  }

  const feedPager = (
    <Paginator
      page={page}
      pageSize={pageSize}
      totalPages={eventsPage?.totalPages}
      isLoading={activity.isFetching}
      onPageChange={(next) => updateParams({ page: next })}
      onPageSizeChange={(next) => updateParams({ pageSize: next, page: 1 })}
      onRefresh={() => {
        setNowMs(Date.now())
        activity.reload()
      }}
    />
  )

  const cartsPager = (
    <Paginator
      page={cartsPage}
      pageSize={cartsPageSize}
      totalPages={openCarts.data?.totalPages}
      isLoading={openCarts.isFetching}
      onPageChange={setCartsPage}
      onPageSizeChange={(next) => {
        setCartsPageSize(next)
        setCartsPage(1)
      }}
      onRefresh={openCarts.reload}
    />
  )

  const handleProductRowClick = useCallback(
    (event: MouseEvent<HTMLTableRowElement>, productId: string | null | undefined) => {
      if (!canViewProducts || !productId) return
      if ((event.target as HTMLElement).closest('a, button, input')) return
      navigate(`/catalog/products/${productId}`)
    },
    [canViewProducts, navigate],
  )

  return (
    <ListPage className="sales-list-page sales-activity-page">
      <PageHeader
        title="На сайті зараз"
        actions={
          <>
            <span className={`activity-live-pill activity-live-pill--${streamMode}`} role="status">
              <span className="activity-live-dot" aria-hidden="true" />
              {streamMode === 'live' ? 'Наживо' : streamMode === 'polling' ? 'Оновлення 5 с' : 'На паузі'}
            </span>
            <Button
              size="xs"
              variant="default"
              radius="xl"
              leftSection={paused ? <IconPlayerPlay size={14} /> : <IconPlayerPause size={14} />}
              onClick={() => setPaused((p) => !p)}
            >
              {paused ? 'Відновити' : 'Пауза'}
            </Button>
          </>
        }
      />

      <SalesRegister ariaLabel="Активність на вітрині">
        <FilterBar
          label="Фільтри активності"
          search={
            <>
              <div className="orders-status-options activity-view-tabs" role="tablist" aria-label="Подання активності">
                <button type="button" role="tab" aria-selected={tab === 'feed'} onClick={() => updateParams({ tab: 'feed' })}>
                  Стрічка
                </button>
                <button type="button" role="tab" aria-selected={tab === 'carts'} onClick={() => updateParams({ tab: 'carts' })}>
                  <span>Відкриті кошики</span>
                  {summary ? <span className="activity-tab-badge">{summary.openCartsCount}</span> : null}
                </button>
                <button type="button" role="tab" aria-selected={tab === 'top'} onClick={() => updateParams({ tab: 'top' })}>
                  Популярні (7 дн.)
                </button>
              </div>
              {tab === 'feed' ? (
                <>
                  <Select
                    className="app-status-select"
                    aria-label="Фільтр за дією"
                    allowDeselect={false}
                    data={kindOptions}
                    value={kind}
                    onChange={(value) => selectKind((value ?? '') as KindFilter)}
                    renderOption={({ option }) => {
                      const base = ACTIVITY_KINDS.find((item) => item.value === option.value)
                      const count = summary ? (kindCounts.get(option.value as KindFilter) ?? 0) : null
                      return (
                        <div className="app-status-option">
                          <span>{base?.label ?? option.label}</span>
                          {count !== null ? <span className="app-status-option-count">{count}</span> : null}
                        </div>
                      )
                    }}
                  />
                  <TextInput
                    className="app-filter-wide"
                    aria-label="Пошук активності"
                    leftSection={<IconSearch size={16} stroke={1.7} />}
                    rightSection={
                      searchInput ? <CloseButton size="sm" aria-label="Очистити пошук" onClick={clearSearch} /> : null
                    }
                    placeholder="Товар, артикул, покупець або #код гостя"
                    value={searchInput}
                    autoComplete="off"
                    spellCheck={false}
                    onChange={(e) => setSearchInput(e.currentTarget.value)}
                    onKeyDown={(e) => {
                      if (e.key === 'Enter') flushSearch()
                    }}
                  />
                </>
              ) : null}
              {tab === 'carts' ? (
                <TextInput
                  className="app-filter-wide"
                  aria-label="Пошук відкритих кошиків"
                  leftSection={<IconSearch size={16} stroke={1.7} />}
                  rightSection={
                    cartsSearchInput ? <CloseButton size="sm" aria-label="Очистити пошук" onClick={clearCartsSearch} /> : null
                  }
                  placeholder="Покупець, телефон, гість або товар…"
                  value={cartsSearchInput}
                  autoComplete="off"
                  spellCheck={false}
                  onChange={(e) => setCartsSearchInput(e.currentTarget.value)}
                  onKeyDown={(e) => {
                    if (e.key === 'Enter') flushCartsSearch()
                  }}
                />
              ) : null}
              {tab === 'top' && topProducts.length > 0 ? (
                <TextInput
                  className="app-filter-wide"
                  aria-label="Пошук у топі"
                  leftSection={<IconSearch size={16} stroke={1.7} />}
                  rightSection={
                    topQuery ? <CloseButton size="sm" aria-label="Очистити пошук" onClick={() => setTopQuery('')} /> : null
                  }
                  placeholder="Пошук у топі за назвою або артикулом…"
                  value={topQuery}
                  autoComplete="off"
                  spellCheck={false}
                  onChange={(e) => setTopQuery(e.currentTarget.value)}
                />
              ) : null}
            </>
          }
          actions={
            tab === 'feed' ? (
              <>
                {eventsPage ? <span className="app-filter-summary">Подій: {countFormat.format(eventsPage.totalItems)}</span> : null}
                {feedPager}
              </>
            ) : tab === 'carts' ? (
              <>
                {openCarts.data ? <span className="app-filter-summary">Кошиків: {countFormat.format(openCarts.data.totalItems)}</span> : null}
                {cartsPager}
              </>
            ) : tab === 'top' && topProducts.length > 0 ? (
              <span className="app-filter-summary">
                Показано: {countFormat.format(visibleTopProducts.length)} з {countFormat.format(topProducts.length)}
              </span>
            ) : null
          }
        />

        {tab === 'feed' && (
          <ListPageBody>
              {activity.status !== 'ready' && !activity.data ? (
                <PageState kind={activity.status} onRetry={activity.reload} />
              ) : !eventsPage?.items.length ? (
                <div className="activity-empty">
                  <Text fw={500}>Подій поки немає</Text>
                  <Text size="sm" c="dimmed">
                    Щойно хтось додасть товар у кошик, додасть його до обраного або відкриє порівняння на сайті — подія з’явиться тут автоматично.
                  </Text>
                </div>
              ) : (
                <div className="activity-table-wrap">
                  <table className="activity-table">
                    <thead>
                      <tr>
                        <th className="activity-col-rel">Коли</th>
                        <th className="activity-col-abs">Дата й час</th>
                        <th className="activity-col-action">Дія</th>
                        <th>Товар</th>
                        <th className="activity-col-sku">Артикул</th>
                        <th className="activity-price-col">Ціна</th>
                        <th className="activity-col-who">Хто</th>
                        <th>Контакти</th>
                        <th className="activity-col-device">Пристрій</th>
                      </tr>
                    </thead>
                    <tbody>
                      {eventsPage.items.map((item) => {
                        const whoContact = item.customerId
                          ? [item.customerPhone, item.customerEmail].filter(Boolean).join(' · ')
                          : ''
                        const canNavigateProduct = canViewProducts && Boolean(item.productId)
                        return (
                          <tr
                            key={item.id}
                            className={[
                              freshIds.has(item.id) ? 'activity-row activity-row--fresh' : 'activity-row',
                              canNavigateProduct ? 'app-row-clickable' : '',
                            ].filter(Boolean).join(' ')}
                            onClick={canNavigateProduct ? (e) => handleProductRowClick(e, item.productId) : undefined}
                          >
                            <td className="activity-col-rel">
                              <span className="activity-rel">{formatRelative(item.occurredAt, nowMs)}</span>
                            </td>
                            <td className="activity-col-abs">
                              <span className="activity-abs">{formatDateTime(item.occurredAt)}</span>
                            </td>
                            <td className="activity-col-action">
                              <ActionBadge item={item} />
                            </td>
                            <td className="activity-cell-product">
                              <div className="activity-product">
                                <ActivityThumb url={item.productImageUrl} />
                                {canViewProducts ? (
                                  <Link className="activity-product-name" to={`/catalog/products/${item.productId}`}>
                                    {item.productName}
                                  </Link>
                                ) : (
                                  <span className="activity-product-name">{item.productName}</span>
                                )}
                              </div>
                            </td>
                            <td className="activity-product-meta activity-col-sku">
                              <ProductCode id={item.productId} />{item.productSku || '—'}
                            </td>
                            <td className="activity-price-col">
                              {formatMoney(item.productPrice)}
                            </td>
                            <td className="activity-col-who">
                              {item.customerId ? (
                                canViewCustomers ? (
                                  <Link className="activity-customer-link" to={`/sales/customers/accounts/${item.customerId}`}>
                                    {item.customerName || 'Зареєстрований покупець'}
                                  </Link>
                                ) : (
                                  <span className="activity-customer-link">
                                    {item.customerName || 'Зареєстрований покупець'}
                                  </span>
                                )
                              ) : (
                                <button
                                  type="button"
                                  className="activity-guest-btn"
                                  title="Показати всі дії цього гостя"
                                  onClick={() => setSearchInput(item.visitorTag)}
                                >
                                  Гість · #{item.visitorTag || '—'}
                                </button>
                              )}
                            </td>
                            <td className="activity-who-meta">
                              {whoContact || '—'}
                            </td>
                            <td className="activity-col-device">
                              <span className="activity-device" title={item.device === 'mobile' ? 'Мобільний пристрій' : 'Комп’ютер'}>
                                {item.device === 'mobile' ? 'Телефон' : 'ПК'}
                              </span>
                            </td>
                          </tr>
                        )
                      })}
                    </tbody>
                  </table>
                </div>
              )}
              {eventsPage ? (
                <div className="app-table-bottom-pager">{feedPager}</div>
              ) : null}
            </ListPageBody>
        )}

        {tab === 'carts' && (
          <ListPageBody>
            {openCarts.status !== 'ready' && !openCarts.data ? (
              <PageState kind={openCarts.status} onRetry={openCarts.reload} />
            ) : !openCarts.data?.items.length ? (
              <div className="activity-empty">
                <Text fw={500}>
                  {cartsQ ? 'За цим запитом відкритих кошиків не знайдено' : 'Відкритих кошиків поки немає'}
                </Text>
                <Text size="sm" c="dimmed">
                  {cartsQ ? 'Спробуйте змінити пошуковий запит.' : 'Коли покупці додадуть товари в кошик на сайті, вони з’являться тут.'}
                </Text>
              </div>
            ) : (
              <OpenCartsTable items={openCarts.data.items} />
            )}
            {openCarts.data ? (
              <div className="app-table-bottom-pager">{cartsPager}</div>
            ) : null}
          </ListPageBody>
        )}

        {tab === 'top' && (
          <ListPageBody>
            {topProducts.length === 0 ? (
              <div className="activity-empty">
                <Text fw={500}>За останні 7 днів даних ще немає</Text>
                <Text size="sm" c="dimmed">Тут з’являться товари, які покупці найчастіше додають у кошик, порівнюють і додають до обраного.</Text>
              </div>
            ) : (
                <div className="activity-table-wrap">
                  <table className="activity-table">
                    <thead>
                      <tr>
                        <th>
                          <button
                            type="button"
                            style={{ background: 'none', border: 0, padding: 0, font: 'inherit', color: 'inherit', cursor: 'pointer', display: 'inline-flex', alignItems: 'center', gap: 4 }}
                            onClick={() => toggleTopSort('name')}
                          >
                            <span>Товар</span>
                            {topSortIcon('name')}
                          </button>
                        </th>
                        <th className="activity-col-sku">Артикул</th>
                        <th className="activity-price-col">Ціна</th>
                        <th className="activity-num-col">
                          <button
                            type="button"
                            style={{ background: 'none', border: 0, padding: 0, font: 'inherit', color: 'inherit', cursor: 'pointer', display: 'inline-flex', alignItems: 'center', gap: 4 }}
                            onClick={() => toggleTopSort('cartAdds')}
                          >
                            <span>У кошик</span>
                            {topSortIcon('cartAdds')}
                          </button>
                        </th>
                        <th className="activity-num-col">
                          <button
                            type="button"
                            style={{ background: 'none', border: 0, padding: 0, font: 'inherit', color: 'inherit', cursor: 'pointer', display: 'inline-flex', alignItems: 'center', gap: 4 }}
                            onClick={() => toggleTopSort('compareAdds')}
                          >
                            <span>Порівняння</span>
                            {topSortIcon('compareAdds')}
                          </button>
                        </th>
                        <th className="activity-num-col">
                          <button
                            type="button"
                            style={{ background: 'none', border: 0, padding: 0, font: 'inherit', color: 'inherit', cursor: 'pointer', display: 'inline-flex', alignItems: 'center', gap: 4 }}
                            onClick={() => toggleTopSort('favoriteAdds')}
                          >
                            <span>Обране</span>
                            {topSortIcon('favoriteAdds')}
                          </button>
                        </th>
                      </tr>
                    </thead>
                    <tbody>
                      {visibleTopProducts.length === 0 ? (
                        <tr>
                          <td colSpan={6}>
                            <Text size="sm" c="dimmed" ta="center" py="md">
                              Серед популярних товарів за цим запитом нічого не знайдено.
                            </Text>
                          </td>
                        </tr>
                      ) : (
                        visibleTopProducts.map((product) => {
                          const canNavigateProduct = canViewProducts && Boolean(product.productId)
                          return (
                          <tr
                            key={product.productId}
                            className={canNavigateProduct ? 'activity-row app-row-clickable' : 'activity-row'}
                            onClick={canNavigateProduct ? (e) => handleProductRowClick(e, product.productId) : undefined}
                          >
                            <td className="activity-cell-product">
                              <div className="activity-product">
                                <ActivityThumb url={product.imageUrl} />
                                {canViewProducts ? (
                                  <Link className="activity-product-name" to={`/catalog/products/${product.productId}`}>
                                    {product.name}
                                  </Link>
                                ) : (
                                  <span className="activity-product-name">{product.name}</span>
                                )}
                              </div>
                            </td>
                            <td className="activity-product-meta activity-col-sku">
                              <ProductCode id={product.productId} />{product.sku || '—'}
                            </td>
                            <td className="activity-price-col">
                              {formatMoney(product.price)}
                            </td>
                            <td className="activity-num-col">
                              <TableChip tone="success" value={product.cartAdds} />
                            </td>
                            <td className="activity-num-col">
                              <TableChip tone="document" value={product.compareAdds} />
                            </td>
                            <td className="activity-num-col">
                              <TableChip tone="danger" value={product.favoriteAdds} />
                            </td>
                          </tr>
                          )
                        })
                      )}
                    </tbody>
                  </table>
                </div>
            )}
          </ListPageBody>
        )}
      </SalesRegister>
    </ListPage>
  )
}
