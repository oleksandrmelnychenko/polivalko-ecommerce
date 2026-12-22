import {
  ActionIcon,
  Alert,
  Badge,
  Button,
  Checkbox,
  CloseButton,
  Group,
  SegmentedControl,
  Select,
  Stack,
  Switch,
  Table,
  Text,
  TextInput,
  Tooltip,
} from '@mantine/core'
import { useDebouncedValue, useMediaQuery } from '@mantine/hooks'
import {
  IconCheck,
  IconEyeOff,
  IconPercentage,
  IconRotate2,
  IconSearch,
  IconAdjustmentsHorizontal,
  IconX,
} from '@tabler/icons-react'
import { useEffect, useMemo, useRef, useState } from 'react'
import { Link } from 'react-router-dom'
import { usePermissions } from '@/features/auth'
import { withCsrf } from '@/shared/api/csrf'
import { problemMessage } from '@/shared/api/problem'
import { useApiQuery } from '@/shared/api/useApiQuery'
import { PermissionKeys } from '@/shared/auth/permissionKeys'
import { AppModal, AppModalFooter } from '@/shared/ui/AppModal'
import { PageHeader } from '@/shared/ui/PageHeader'
import { PageState } from '@/shared/ui/PageState'
import { Paginator } from '@/shared/ui/paginator/Paginator'
import { notifyError, notifySuccess } from '@/shared/ui/notify'
import { getCategories, getProducts, type ConsoleCategory } from '../api/catalogApi'
import {
  getPromotionsOverview,
  revertBulkDiscount,
  savePromotionsSettings,
  type PromotionRefProduct,
  type PromotionsMode,
  type PromotionsOverview,
  type PromotionsSettings,
} from '../api/promotionsApi'
import { BulkDiscountModal } from '../components/BulkDiscountModal'
import { CategoryTreePicker } from '../components/CategoryTreePicker'
import { productHref } from '../lib/productFilters'
import './promotions-page.css'

const moneyFmt = new Intl.NumberFormat('uk-UA', { minimumFractionDigits: 0, maximumFractionDigits: 2 })
const fmtMoney = (v: number | null | undefined) => (v == null ? '—' : `${moneyFmt.format(v)} ₴`)

const MODE_OPTIONS: { value: PromotionsMode; label: string }[] = [
  { value: 'hybrid', label: 'Вибрані й усі зі знижкою' },
  { value: 'curated_only', label: 'Лише вибрані' },
  { value: 'auto_only', label: 'Усі зі знижкою' },
]

export function PromotionsPage() {
  const { can } = usePermissions()
  const compact = useMediaQuery('(max-width: 48em)')
  const canEditRules = can(PermissionKeys.Catalog.EditProducts)
  const canAdjustPrices = can(PermissionKeys.Catalog.RunImport)

  const [categories, setCategories] = useState<ConsoleCategory[]>([])
  const [overview, setOverview] = useState<PromotionsOverview | null>(null)

  const [draft, setDraft] = useState<PromotionsSettings | null>(null)
  const [selectedRefMap, setSelectedRefMap] = useState<Record<string, PromotionRefProduct>>({})
  const [dirty, setDirty] = useState(false)
  const [saving, setSaving] = useState(false)

  // Table filters
  const [search, setSearch] = useState('')
  const [debouncedSearch] = useDebouncedValue(search, 250)
  const [filter, setFilter] = useState<'all' | 'discounted' | 'no_discount'>('all')
  const [categoryFilter, setCategoryFilter] = useState<string | null>(null)
  const [page, setPage] = useState(1)
  const [pageSize, setPageSize] = useState(50)
  const query = useMemo(() => ({
    search: debouncedSearch, filter, categoryId: categoryFilter ?? undefined, page, pageSize,
  }), [debouncedSearch, filter, categoryFilter, page, pageSize])
  const [settled, setSettled] = useState<{ query: typeof query; error?: string } | null>(null)
  const loading = settled?.query !== query
  const error = loading ? null : settled?.error
  const refreshCurrentPage = useRef<(() => Promise<void>) | null>(null)

  // Product picker search
  const [prodQuery, setProdQuery] = useState('')
  const [debouncedProdQuery] = useDebouncedValue(prodQuery, 250)
  const term = debouncedProdQuery.trim()
  const picker = useApiQuery(
    `promotions-picker:${term}`,
    (signal) => getProducts({ q: term, page: 1, pageSize: 20 }, signal),
    { enabled: term.length >= 2 },
  )
  const prodOptions = term === prodQuery.trim() ? picker.data?.items ?? [] : []

  // Selection checkboxes
  const [selectedIds, setSelectedIds] = useState<Set<string>>(() => new Set())

  // Modals
  const [rulesModalOpen, setRulesModalOpen] = useState(false)
  const [discountModalOpen, setDiscountModalOpen] = useState(false)
  const [discountTargetSelectedOnly, setDiscountTargetSelectedOnly] = useState(false)
  const [revertScope, setRevertScope] = useState<'selected' | 'groups' | 'all' | null>(null)
  const [reverting, setReverting] = useState(false)

  useEffect(() => {
    void getCategories().then((res) => {
      if (res.data) setCategories(res.data)
    })
  }, [])

  useEffect(() => {
    let latestRequest = 0
    const fallback = 'Не вдалося завантажити розділ «Акції».'
    function fetchOverview() {
      const request = ++latestRequest
      return getPromotionsOverview(query).then(({ data, error }) => {
        if (request !== latestRequest) return
        if (error || !data) {
          setSettled({ query, error: problemMessage(error, fallback) })
          return
        }
        setSettled({ query })
        setOverview(data)
        setDraft(data.settings)
        setDirty(false)
        setSelectedRefMap((prev) => {
          const next = { ...prev }
          for (const p of [...data.selectedProducts, ...data.excludedProducts]) next[p.id] = p
          return next
        })
      }).catch(() => {
        if (request === latestRequest) setSettled({ query, error: fallback })
      })
    }
    refreshCurrentPage.current = fetchOverview
    void fetchOverview()
    return () => {
      latestRequest++
      refreshCurrentPage.current = null
    }
  }, [query])

  function loadOverview() {
    setSettled(null)
    return refreshCurrentPage.current?.()
  }

  function patchDraft(updater: (prev: PromotionsSettings) => PromotionsSettings) {
    setDraft((prev) => (prev ? updater(prev) : prev))
    setDirty(true)
  }

  function closeRules() {
    if (saving) return
    setDraft(overview?.settings ?? null)
    setDirty(false)
    setRulesModalOpen(false)
  }

  async function handleSaveRules() {
    if (!draft) return
    setSaving(true)
    try {
      const res = await withCsrf((headers) => savePromotionsSettings(headers, draft))
      if (res.error || !res.data) {
        notifyError(problemMessage(res.error, 'Не вдалося зберегти правила акцій'))
        return
      }
      notifySuccess('Правила розділу «Акції» збережено')
      setDirty(false)
      setRulesModalOpen(false)
      await loadOverview()
    } finally {
      setSaving(false)
    }
  }

  const rules = overview?.settings
  const hasGroups = rules && rules.mode !== 'auto_only' && (rules.categories.length > 0 || rules.productIds.length > 0)

  async function handleRevert() {
    if (!rules || !revertScope || reverting) return
    const request = revertScope === 'selected'
      ? { productIds: Array.from(selectedIds) }
      : revertScope === 'groups'
        ? { categories: rules.categories, productIds: rules.productIds, excludedProductIds: rules.excludedProductIds }
        : { allDiscounted: true }
    setReverting(true)
    try {
      const res = await withCsrf((headers) => revertBulkDiscount(headers, request))
      if (res.error || !res.data) {
        notifyError(problemMessage(res.error, 'Не вдалося скасувати знижки'))
        return
      }
      notifySuccess(`Скасовано знижки для ${res.data.reverted} товарів`)
      setRevertScope(null)
      setSelectedIds(new Set())
      await loadOverview()
    } finally {
      setReverting(false)
    }
  }

  const pageItems = overview?.items ?? []
  const visibleSelectedCount = pageItems.filter((item) => selectedIds.has(item.id)).length
  const allVisibleSelected = pageItems.length > 0 && visibleSelectedCount === pageItems.length

  function toggleRow(id: string) {
    setSelectedIds((prev) => {
      const next = new Set(prev)
      if (next.has(id)) next.delete(id)
      else next.add(id)
      return next
    })
  }

  function toggleAllVisible() {
    setSelectedIds((prev) => {
      const next = new Set(prev)
      if (allVisibleSelected) {
        for (const item of pageItems) next.delete(item.id)
      } else {
        for (const item of pageItems) next.add(item.id)
      }
      return next
    })
  }

  function excludeSelectedFromPromotions() {
    if (!draft || selectedIds.size === 0) return
    const idsToExclude = Array.from(selectedIds)
    const refUpdates: Record<string, PromotionRefProduct> = {}
    for (const item of pageItems) {
      if (selectedIds.has(item.id)) {
        refUpdates[item.id] = {
          id: item.id,
          sku: item.sku,
          name: item.name,
          price: item.price,
          oldPrice: item.oldPrice,
        }
      }
    }
    setSelectedRefMap((prev) => ({ ...prev, ...refUpdates }))
    patchDraft((p) => ({
      ...p,
      productIds: p.productIds.filter((id) => !selectedIds.has(id)),
      excludedProductIds: Array.from(new Set([...p.excludedProductIds, ...idsToExclude])),
    }))
    setSelectedIds(new Set())
    setRulesModalOpen(true)
  }

  const totalPages = overview ? Math.max(1, Math.ceil(overview.totalItems / overview.pageSize)) : 1

  const actions = (
    <Group className="promo-header-actions" gap={6} wrap="wrap">
      {canEditRules ? (
        <Button
          variant="default"
          title="Вибрати товари для розділу акцій на сайті"
          aria-label="Товари в акціях"
          leftSection={<IconAdjustmentsHorizontal size={16} />}
          onClick={() => setRulesModalOpen(true)}
        >
          {compact ? 'Товари' : 'Товари в акціях'}
          {!compact && hasGroups
            ? ` (${rules.categories.length + rules.productIds.length})`
            : ''}
        </Button>
      ) : null}
      {canAdjustPrices ? (
        <>
          <Button
            disabled={!rules || loading}
            aria-label="Нова знижка"
            title="Розрахувати знижку для груп і товарів"
            leftSection={<IconPercentage size={16} />}
            onClick={() => {
              setDiscountTargetSelectedOnly(false)
              setDiscountModalOpen(true)
            }}
          >
            Нова знижка
          </Button>
          <Button
            variant="default"
            aria-label="Скасувати знижки"
            title="Скасувати знижки"
            leftSection={<IconRotate2 size={16} />}
            disabled={!rules || loading}
            onClick={() => setRevertScope(hasGroups ? 'groups' : 'all')}
          >
            {compact ? 'Скасувати' : 'Скасувати знижки'}
          </Button>
        </>
      ) : null}
    </Group>
  )

  return (
    <>
      <PageHeader title="Акції" actions={compact ? null : actions} />

      <div className="promo-page">
        {compact && (canEditRules || canAdjustPrices) && actions}
        {error ? (
          <Alert color="red" variant="light" title="Помилка">
            {error}
          </Alert>
        ) : null}

        {/* Active promotion items table */}
        <section className="promo-card">
          <div className="promo-toolbar">
            <div className="promo-toolbar-left">
              <TextInput
                className="promo-toolbar-search"
                size="xs"
                radius="xl"
                aria-label="Пошук у списку акцій"
                placeholder={compact ? 'Пошук' : 'Назва або артикул'}
                leftSection={<IconSearch size={14} />}
                rightSection={search ? <CloseButton size="xs" onClick={() => setSearch('')} /> : null}
                value={search}
                onChange={(e) => {
                  setSearch(e.currentTarget.value)
                  setPage(1)
                }}
              />
              {(overview?.categories?.length ?? 0) > 0 ? (
                <Select
                  size="xs"
                  radius="xl"
                  searchable
                  clearable
                  placeholder="Усі групи"
                  aria-label="Група товарів"
                  className="promo-category-filter"
                  value={categoryFilter}
                  data={(overview?.categories ?? []).map((c) => ({
                    value: c.id,
                    label: `${c.name} (${c.count})`,
                  }))}
                  onChange={(val) => {
                    setCategoryFilter(val)
                    setPage(1)
                  }}
                />
              ) : null}
              <SegmentedControl
                size="xs"
                className="promo-filter"
                value={filter}
                data={[
                  { value: 'all', label: `Усі (${overview?.stats.totalOnSale ?? 0})` },
                  { value: 'discounted', label: `Зі знижкою (${overview?.stats.discountedCount ?? 0})` },
                  { value: 'no_discount', label: `Без знижки (${overview?.stats.withoutDiscountCount ?? 0})` },
                ]}
                onChange={(v) => {
                  setFilter(v as typeof filter)
                  setPage(1)
                }}
              />
            </div>
          </div>

          {selectedIds.size > 0 ? (
            <div className="promo-selection-bar">
              <Badge size="sm" variant="filled" color="dark">
                Вибрано: {selectedIds.size}
              </Badge>
              {canAdjustPrices ? (
                <>
                  <Button
                    size="compact-xs"
                    leftSection={<IconPercentage size={13} />}
                    onClick={() => {
                      setDiscountTargetSelectedOnly(true)
                      setDiscountModalOpen(true)
                    }}
                  >
                    Знижка
                  </Button>
                  <Button
                    size="compact-xs"
                    variant="default"
                    leftSection={<IconRotate2 size={13} />}
                    loading={reverting}
                    onClick={() => setRevertScope('selected')}
                  >
                    Скасувати знижку
                  </Button>
                </>
              ) : null}
              {canEditRules ? (
                <Button
                  size="compact-xs"
                  variant="light"
                  color="red"
                  leftSection={<IconEyeOff size={13} />}
                  onClick={excludeSelectedFromPromotions}
                >
                  Виключити
                </Button>
              ) : null}
              <ActionIcon size="sm" variant="subtle" color="gray" title="Зняти вибір" aria-label="Зняти вибір" onClick={() => setSelectedIds(new Set())}>
                <IconX size={15} />
              </ActionIcon>
            </div>
          ) : null}

          {loading && !overview ? (
            <PageState kind="loading" />
          ) : overview && overview.items.length === 0 ? (
            <div className="promo-empty">
              <Text size="sm" c="dimmed">
                {search || categoryFilter || filter !== 'all'
                  ? 'За цими фільтрами товарів немає.'
                  : 'В акціях поки немає товарів.'}
              </Text>
              {search || categoryFilter || filter !== 'all' ? (
                <Button variant="default" size="xs" onClick={() => {
                  setSearch('')
                  setCategoryFilter(null)
                  setFilter('all')
                  setPage(1)
                }}>Скинути фільтри</Button>
              ) : canEditRules && rules ? (
                <Button variant="default" size="xs" onClick={() => setRulesModalOpen(true)}>Вибрати товари</Button>
              ) : null}
            </div>
          ) : (
            <div className="promo-table-scroll">
              <Table className="promo-table" highlightOnHover>
                <Table.Thead>
                  <Table.Tr>
                    <Table.Th style={{ width: 34 }}>
                      <Checkbox
                        size="xs"
                        aria-label="Вибрати всі на сторінці"
                        checked={allVisibleSelected}
                        indeterminate={visibleSelectedCount > 0 && !allVisibleSelected}
                        onChange={toggleAllVisible}
                      />
                    </Table.Th>
                    <Table.Th>Товар</Table.Th>
                    <Table.Th style={{ textAlign: 'right' }}>Закупівля</Table.Th>
                    <Table.Th style={{ textAlign: 'right' }}>Ціна</Table.Th>
                    <Table.Th style={{ textAlign: 'right' }}>Знижка</Table.Th>
                    <Table.Th style={{ textAlign: 'right' }}>Націнка / Маржа</Table.Th>
                    <Table.Th>Діє до</Table.Th>
                    <Table.Th style={{ width: 40 }} />
                  </Table.Tr>
                </Table.Thead>
                <Table.Tbody>
                  {pageItems.map((item) => (
                    <Table.Tr
                      key={item.id}
                      data-warn={!item.hasDiscount ? 'true' : undefined}
                      data-selected={selectedIds.has(item.id) ? 'true' : undefined}
                    >
                      <Table.Td>
                        <Checkbox
                          size="xs"
                          aria-label={`Вибрати ${item.name}`}
                          checked={selectedIds.has(item.id)}
                          onChange={() => toggleRow(item.id)}
                        />
                      </Table.Td>
                      <Table.Td>
                        <div className="promo-prod-name">
                          <Link title={item.name} to={productHref(item.id)}>{item.name}</Link>
                        </div>
                        <div className="promo-prod-sub">{item.sku}{item.categoryName ? ` · ${item.categoryName}` : ''}</div>
                      </Table.Td>
                      <Table.Td className="promo-num" data-label="Закупівля">{fmtMoney(item.lastPurchasePrice)}</Table.Td>
                      <Table.Td className="promo-num promo-price" data-label="Ціна">
                        <strong>{fmtMoney(item.price)}</strong>
                        {item.oldPrice != null && <s className="promo-prod-sub">{fmtMoney(item.oldPrice)}</s>}
                      </Table.Td>
                      <Table.Td className="promo-num" data-label="Знижка">
                        {item.discountPct != null ? (
                          <Badge size="xs" variant="light" color="green">
                            −{item.discountPct}%
                          </Badge>
                        ) : (
                          <Badge size="xs" variant="light" color="yellow">
                            без знижки
                          </Badge>
                        )}
                      </Table.Td>
                      <Table.Td className="promo-num" data-label="Націнка / Маржа">
                        {item.markupPct != null && item.marginPct != null
                          ? `${item.markupPct}% / ${item.marginPct}%`
                          : '—'}
                      </Table.Td>
                      <Table.Td className="promo-period" data-label="Діє до">
                        {item.saleUntil?.split('-').reverse().join('.') ?? '—'}
                        <span className="promo-prod-sub">{item.source === 'category' ? 'Група' : item.source === 'product' ? 'Товар' : 'Авто'}</span>
                      </Table.Td>
                      <Table.Td className="promo-row-action">
                        {canEditRules ? (
                          <Tooltip label="Виключити цей товар із розділу «Акції»">
                            <ActionIcon
                              size="sm"
                              variant="subtle"
                              color="gray"
                              aria-label="Виключити з акцій"
                              onClick={() => {
                                setSelectedRefMap((prev) => ({
                                  ...prev,
                                  [item.id]: {
                                    id: item.id,
                                    sku: item.sku,
                                    name: item.name,
                                    price: item.price,
                                    oldPrice: item.oldPrice,
                                  },
                                }))
                                patchDraft((p) => ({
                                  ...p,
                                  productIds: p.productIds.filter((x) => x !== item.id),
                                  excludedProductIds: p.excludedProductIds.includes(item.id)
                                    ? p.excludedProductIds
                                    : [...p.excludedProductIds, item.id],
                                }))
                                setRulesModalOpen(true)
                              }}
                            >
                              <IconEyeOff size={14} />
                            </ActionIcon>
                          </Tooltip>
                        ) : null}
                      </Table.Td>
                    </Table.Tr>
                  ))}
                </Table.Tbody>
              </Table>
            </div>
          )}

          {overview && overview.items.length > 0 ? (
            <div className="app-table-bottom-pager">
              <Paginator
                page={page}
                pageSize={pageSize}
                totalPages={totalPages}
                isLoading={loading}
                onPageChange={setPage}
                onPageSizeChange={(next) => {
                  setPageSize(next)
                  setPage(1)
                }}
                onRefresh={() => void loadOverview()}
              />
            </div>
          ) : null}
        </section>
      </div>

      {/* Rules configuration modal */}
      <AppModal
        opened={rulesModalOpen}
        onClose={closeRules}
        size="min(94vw, 1000px)"
        className="promo-wide-modal promo-rules-modal"
        title={
          <Group gap={8}>
            <IconAdjustmentsHorizontal size={18} stroke={1.8} />
            <span>Товари в акціях</span>
          </Group>
        }
      >
        {draft ? (
          <Stack gap="sm">
            <div className="promo-rules-top">
              <Select
                size="xs"
                aria-label="Що відображати на сайті"
                allowDeselect={false}
                disabled={!canEditRules}
                value={draft.mode}
                data={MODE_OPTIONS}
                onChange={(v) => { if (v) patchDraft((p) => ({ ...p, mode: v as PromotionsMode })) }}
              />
              <Switch
                size="xs"
                disabled={!canEditRules || draft.mode === 'auto_only'}
                label="Лише зі знижкою"
                checked={draft.mode === 'auto_only' || draft.requireDiscount}
                onChange={(e) => {
                  const nextChecked = e.currentTarget.checked
                  patchDraft((p) => ({ ...p, requireDiscount: nextChecked }))
                }}
              />
            </div>

            {draft.mode !== 'auto_only' ? (
              <div className="promo-rules-grid">
                <div className="promo-wizard-block">
                  <CategoryTreePicker
                    categories={categories}
                    value={draft.categories}
                    disabled={!canEditRules}
                    label="Групи та підгрупи"
                    maxHeight={240}
                    onChange={(nextCats) =>
                      patchDraft((p) => ({
                        ...p,
                        categories: nextCats,
                      }))
                    }
                  />
                </div>

                <div className="promo-wizard-block">
                  <Select
                    size="xs"
                    searchable
                    disabled={!canEditRules}
                    label="Окремі позиції"
                    placeholder="Код, назва або артикул"
                    searchValue={prodQuery}
                    onSearchChange={setProdQuery}
                    value={null}
                    data={prodOptions.map((p) => ({
                      value: p.id,
                      label: `${p.sku} · ${p.displayName || p.name}`,
                    }))}
                    onChange={(prodId) => {
                      if (!prodId || draft.productIds.includes(prodId)) return
                      const found = prodOptions.find((p) => p.id === prodId)
                      if (found) {
                        setSelectedRefMap((prev) => ({
                          ...prev,
                          [found.id]: {
                            id: found.id,
                            sku: found.sku,
                            name: found.displayName || found.name,
                            price: Number(found.price.value),
                            oldPrice: found.oldPrice ? Number(found.oldPrice.value) : null,
                          },
                        }))
                      }
                      patchDraft((p) => ({
                        ...p,
                        productIds: [...p.productIds, prodId],
                        excludedProductIds: p.excludedProductIds.filter((id) => id !== prodId),
                      }))
                      setProdQuery('')
                    }}
                  />
                  {draft.productIds.length > 0 ? (
                    <div className="promo-chip-list">
                      {draft.productIds.map((id) => {
                        const ref = selectedRefMap[id]
                        return (
                          <span key={id} className="promo-scope-chip">
                            <span className="promo-scope-chip-name">{ref ? `${ref.sku} · ${ref.name}` : id}</span>
                            {canEditRules ? (
                              <ActionIcon
                                size={18}
                                variant="subtle"
                                color="gray"
                                aria-label="Прибрати товар"
                                onClick={() =>
                                  patchDraft((p) => ({
                                    ...p,
                                    productIds: p.productIds.filter((x) => x !== id),
                                  }))
                                }
                              >
                                <IconX size={12} />
                              </ActionIcon>
                            ) : null}
                          </span>
                        )
                      })}
                    </div>
                  ) : (
                    <Text size="xs" c="dimmed" mt={6}>
                      Окремі товари не додані.
                    </Text>
                  )}
                </div>
              </div>
            ) : (
              <Text size="xs" c="dimmed">
                У режимі «Автоматично зі знижкою» на сторінці /sale показуються всі товари, у яких стара ціна вища за поточну.
              </Text>
            )}

            {draft.excludedProductIds.length > 0 ? (
              <div className="promo-wizard-block">
                <Text size="xs" fw={600} c="red" mb={4}>
                  Виключені з розділу «Акції» ({draft.excludedProductIds.length}):
                </Text>
                <div className="promo-chip-list">
                  {draft.excludedProductIds.map((id) => {
                    const ref = selectedRefMap[id]
                    return (
                      <span key={id} className="promo-scope-chip is-excluded">
                        <span className="promo-scope-chip-name">{ref ? `${ref.sku} · ${ref.name}` : id}</span>
                        {canEditRules ? (
                          <ActionIcon
                            size={18}
                            variant="subtle"
                            color="red"
                            aria-label="Повернути в акції"
                            onClick={() =>
                              patchDraft((p) => ({
                                ...p,
                                excludedProductIds: p.excludedProductIds.filter((x) => x !== id),
                              }))
                            }
                          >
                            <IconX size={12} />
                          </ActionIcon>
                        ) : null}
                      </span>
                    )
                  })}
                </div>
              </div>
            ) : null}

            <AppModalFooter>
              <Button variant="default" size="xs" onClick={closeRules} disabled={saving}>
                Закрити
              </Button>
              <Button
                size="xs"
                color="green"
                leftSection={<IconCheck size={14} />}
                disabled={!dirty}
                loading={saving}
                onClick={() => void handleSaveRules()}
              >
                Зберегти правила
              </Button>
            </AppModalFooter>
          </Stack>
        ) : null}
      </AppModal>

      <BulkDiscountModal
        opened={discountModalOpen}
        onClose={() => setDiscountModalOpen(false)}
        categories={categories}
        initialCategories={!discountTargetSelectedOnly && hasGroups ? rules.categories : []}
        initialProductIds={discountTargetSelectedOnly ? Array.from(selectedIds) : hasGroups ? rules.productIds : []}
        initialExcludedProductIds={discountTargetSelectedOnly ? [] : (rules?.excludedProductIds ?? [])}
        onApplied={() => {
          setSelectedIds(new Set())
          void loadOverview()
        }}
      />

      <AppModal
        opened={revertScope !== null}
        onClose={() => { if (!reverting) setRevertScope(null) }}
        size="md"
        title="Скасувати знижки"
      >
        <Stack gap="sm">
          {revertScope === 'selected' ? (
            <Text size="sm">Вибрано товарів — {selectedIds.size}.</Text>
          ) : hasGroups ? (
            <SegmentedControl
              size="xs"
              disabled={reverting}
              value={revertScope ?? 'groups'}
              data={[
                { value: 'groups', label: 'За правилами' },
                { value: 'all', label: 'Увесь каталог' },
              ]}
              onChange={(value) => setRevertScope(value === 'groups' ? 'groups' : 'all')}
            />
          ) : null}
          <Text size="sm">
            Для товарів із чинною знижкою повернемо перекреслену ціну та приберемо позначку акції.
          </Text>
          {revertScope === 'all' ? (
            <Alert color="red" variant="light">
              Зміняться ціни в усьому каталозі, включно з прихованими товарами й товарами поза розділом «Акції».
              Фільтри таблиці не діють.
            </Alert>
          ) : revertScope === 'groups' && rules ? (
            <Text size="sm">
              Групи та підгрупи — {rules.categories.length}, окремі товари — {rules.productIds.length}.
              Винятки збережуть свої ціни.
            </Text>
          ) : null}
          <AppModalFooter>
            <Button variant="default" size="xs" onClick={() => setRevertScope(null)} disabled={reverting}>
              Закрити
            </Button>
            <Button size="xs" color="red" loading={reverting} onClick={() => void handleRevert()}>
              {revertScope === 'all' ? 'Повернути всі ціни' : 'Підтвердити скасування'}
            </Button>
          </AppModalFooter>
        </Stack>
      </AppModal>
    </>
  )
}
