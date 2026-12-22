import { Button } from '@mantine/core'
import { useMediaQuery } from '@mantine/hooks'
import { IconArchive, IconFileImport, IconLink, IconPlus } from '@tabler/icons-react'
import { lazy, Suspense, useCallback, useMemo, useState } from 'react'
import { useLocation, useNavigate } from 'react-router-dom'
import { Can, usePermissions } from '@/features/auth'
import { withCsrf } from '@/shared/api/csrf'
import { fieldErrors, NETWORK_ERROR, problemMessage } from '@/shared/api/problem'
import { useApiQuery } from '@/shared/api/useApiQuery'
import { PermissionKeys } from '@/shared/auth/permissionKeys'
import { DataTable } from '@/shared/ui/data-table/DataTable'
import { usePageSelection } from '@/shared/ui/data-table/usePageSelection'
import { ListPage, ListPageBody } from '@/shared/ui/ListPage'
import type { LabelPrintItem } from '@/shared/ui/LabelPrintModal'
import { notifyError, notifyInfo, notifySuccess } from '@/shared/ui/notify'
import { PageHeader } from '@/shared/ui/PageHeader'
import { Paginator } from '@/shared/ui/paginator/Paginator'
import { productCopyDraft, type ProductCopyDraft } from '../lib/productCopyDraft'
import { bulkUpdateProducts, getCategories, getProduct, getProductCounts, getProducts, setProductsAvailabilityMode, setProductsEdited, setProductsVisibility, type BulkProductsRequest, type ProductAvailabilityMode, type ProductRow } from '../api/catalogApi'
import { getBrands, getLabels } from '../api/dictionariesApi'
import { listEmptyText } from '../components/ListEmpty'
import { ProductsBulkMenu, type BulkQuickAction } from '../components/ProductsBulkBar'
import type { RemovalAction } from '../api/catalogApi'
import type { BulkAction } from '../components/ProductsBulkDialog'
import { mobileProductsColumns, productsColumns } from '../components/productsColumns'
import { ProductsFilters } from '../components/ProductsFilters'
import { ProductsTiles } from '../components/ProductsTiles'
import { ProductsViewToggle } from '../components/ProductsViewToggle'
import { categorySearchMeta, consoleCategoryOptions } from '../lib/categoryTree'
import { manualLabelOptions, sortLabels } from '../lib/labels'
import { activeTab, hasActiveFilters, productHref, productName, productSortToSorting, sortingToProductSort, tabPatch, toProductsQuery, type ProductsTab } from '../lib/productFilters'
import { useProductsState } from '../lib/useProductsState'
import { useProductsView } from '../lib/useProductsView'
import { maxSources } from '../lib/productLinks'
import '../components/catalog.css'

const CreateProductModal = lazy(() =>
  import('../components/CreateProductModal').then((m) => ({ default: m.CreateProductModal })),
)
const LabelPrintModal = lazy(() =>
  import('@/shared/ui/LabelPrintModal').then((m) => ({ default: m.LabelPrintModal })),
)
const ProductMergeDialog = lazy(() => import('../components/ProductMergeDialog'))
const ProductRemovalDialog = lazy(() => import('../components/ProductRemovalDialog'))

const ProductsBulkDialog = lazy(() =>
  import('../components/ProductsBulkDialog').then((m) => ({ default: m.ProductsBulkDialog })),
)

const NO_BRAND = '__none__'
const getRowId = (row: ProductRow) => row.id
const countFormat = new Intl.NumberFormat('uk-UA')

const BULK_DONE: Record<BulkAction, string> = {
  addComplements: 'Додано супутні товари до карток',
  category: 'Категорію змінено',
  brand: 'Бренд змінено',
  addLabel: 'Мітку додано',
  removeLabel: 'Мітку знято',
  availabilityMode: 'Режим наявності змінено',
}

function bulkBody(action: BulkAction, value: string, productIds: string[]): BulkProductsRequest {
  return {
    productIds,
    categoryId: action === 'category' ? value : null,
    brand: action === 'brand' ? (value === NO_BRAND ? '' : value) : null,
    addLabelIds: action === 'addLabel' ? [value] : null,
    removeLabelIds: action === 'removeLabel' ? [value] : null,
    isVisible: null,
  }
}

export function ProductsPage() {
  const navigate = useNavigate()
  const { search } = useLocation()
  const { can } = usePermissions()
  const { state, params, update, reset } = useProductsState()
  const [view, setView] = useProductsView()
  const compactList = useMediaQuery('(max-width: 44em)')
  const query = useMemo(() => toProductsQuery(state), [state])
  const products = useApiQuery(`catalog-products:${JSON.stringify(query)}`, (signal) => getProducts(query, signal), { keepPrevious: true })
  const counts = useApiQuery('catalog-products-counts', () => getProductCounts(), { staleTime: 60_000 })
  const categoriesQuery = useApiQuery('catalog-categories', () => getCategories(), { staleTime: 180_000 })
  const brandsQuery = useApiQuery('catalog-brands', () => getBrands(), { staleTime: 180_000 })
  const labelsQuery = useApiQuery('catalog-labels', () => getLabels(), { staleTime: 180_000 })
  const categories = useMemo(() => consoleCategoryOptions(categoriesQuery.data ?? []), [categoriesQuery.data])
  const categoryMeta = useMemo(() => categorySearchMeta(categoriesQuery.data ?? []), [categoriesQuery.data])
  const sorting = useMemo(() => productSortToSorting(state.sort), [state.sort])
  const brandOptions = useMemo(
    () =>
      brandsQuery.status === 'ready' && brandsQuery.data
        ? [...brandsQuery.data].sort((a, b) => a.name.localeCompare(b.name, 'uk')).map((brand) => ({ value: brand.name, label: brand.name }))
        : null,
    [brandsQuery.data, brandsQuery.status],
  )
  const labelFilterOptions = useMemo(
    () =>
      labelsQuery.status === 'ready' && labelsQuery.data
        ? sortLabels(labelsQuery.data).map((label) => ({ value: label.id, label: label.isActive ? label.name : `${label.name} (вимкнена)` }))
        : null,
    [labelsQuery.data, labelsQuery.status],
  )
  const manualLabels = useMemo(() => (labelsQuery.status === 'ready' && labelsQuery.data ? manualLabelOptions(labelsQuery.data) : null), [labelsQuery.data, labelsQuery.status])
  const filtered = hasActiveFilters(state)
  const canEdit = can(PermissionKeys.Catalog.EditProducts) && !state.archived
  const tab = activeTab(state)

  const page = products.data
  const failed = products.status === 'error' || products.status === 'forbidden'
  const rows = useMemo(() => (failed ? [] : (page?.items ?? [])), [failed, page])
  const rowIds = useMemo(() => rows.map(getRowId), [rows])
  const { selected, select, clear: clearSelection } = usePageSelection(params.toString(), rowIds, 'catalog-products')
  const [pending, setPending] = useState<BulkQuickAction | null>(null)
  const [bulkAction, setBulkAction] = useState<BulkAction | null>(null)
  const [bulkBusy, setBulkBusy] = useState(false)
  const [bulkError, setBulkError] = useState<string | null>(null)
  const [creating, setCreating] = useState<'new' | ProductCopyDraft | null>(null)
  const [labelsOpen, setLabelsOpen] = useState(false)
  const [contextMenu, setContextMenu] = useState<{ x: number; y: number } | null>(null)

  async function copyProduct() {
    if (!canEdit || selected.size !== 1 || pending) return
    const [id] = selected
    setPending('copy')
    try {
      const { data, error } = await getProduct(id, 'no-store')
      if (!data || data.isArchived) {
        notifyError(problemMessage(error, 'Не вдалося відкрити товар для копіювання. Оновіть список.'))
        return
      }
      setCreating(productCopyDraft(data))
    } catch {
      notifyError(NETWORK_ERROR)
    } finally {
      setPending(null)
    }
  }

  const onRowClick = useCallback((row: ProductRow) => navigate({ pathname: productHref(row.id), search }, { state: { fromProductList: true } }), [navigate, search])
  const rowLabels = useMemo(() => new Map(rows.map((row) => [row.id, productName(row)])), [rows])
  const canDelete = can(PermissionKeys.Catalog.DeleteProducts)
  const [mergeIds, setMergeIds] = useState<[string, string] | null>(null)
  const openMerge = canDelete && canEdit && selected.size === 2 && !pending
    ? () => {
        const [first, second] = [...selected]
        setMergeIds([first, second])
      }
    : undefined
  const canSelect = !state.archived || canDelete
  const handleListContextMenu = useCallback(
    (event: React.MouseEvent<HTMLDivElement>) => {
      if (!canSelect) return
      const target = (event.target as HTMLElement).closest<HTMLElement>('[data-row-id]')?.dataset.rowId
      if (target && rowLabels.has(target) && !selected.has(target)) select(new Set([target]))
      else if (!selected.size) return
      event.preventDefault()
      setContextMenu({ x: event.clientX, y: event.clientY })
    },
    [canSelect, rowLabels, select, selected],
  )
  const [removal, setRemoval] = useState<{ action: RemovalAction; items: { id: string; label: string }[] } | null>(null)
  const tableSelection = useMemo(
    () =>
      canSelect
        ? {
            selected,
            onChange: select,
            rowLabel: (id: string) => `Вибрати «${rowLabels.get(id) ?? id}»`,
          }
        : undefined,
    [canSelect, rowLabels, selected, select],
  )
  const selectedLabelItems = useMemo<LabelPrintItem[]>(
    () =>
      rows
        .filter((row) => selected.has(row.id))
        .map((row) => {
          const parsed = Number(String(row.price.value).replace(',', '.'))
          return {
            id: row.id,
            name: productName(row),
            sku: row.sku,
            internalCode: row.internalCode,
            article: row.supplierSku,
            barcode: null,
            price: Number.isFinite(parsed) ? parsed : null,
            unit: 'шт',
            quantity: 1,
          }
        }),
    [rows, selected],
  )

  function reloadAll() {
    products.reload()
    counts.reload()
  }

  function changeTab(next: ProductsTab) {
    update(tabPatch(state, next))
  }

  async function setVisible(visible: boolean) {
    const productIds = [...selected]
    setPending(visible ? 'show' : 'hide')
    try {
      const result = await withCsrf((headers) => setProductsVisibility(headers, { productIds, visible }))
      if (result.data) {
        clearSelection()
        if (result.data.updated === 0) notifyInfo(`Нічого не змінилося: вибрані товари вже ${visible ? 'показуються' : 'приховані'}.`)
        else notifySuccess(`${visible ? 'Показано на сайті' : 'Приховано з сайту'}: ${result.data.updated}.`)
        reloadAll()
      } else {
        notifyError(problemMessage(result.error, 'Не вдалося змінити видимість.'))
      }
    } catch {
      notifyError(NETWORK_ERROR)
    }
    setPending(null)
  }

  async function setEditedBulk(edited: boolean) {
    const productIds = [...selected]
    setPending(edited ? 'markEdited' : 'clearEdited')
    try {
      const result = await withCsrf((headers) => setProductsEdited(headers, productIds, edited))
      if (result.data) {
        clearSelection()
        if (result.data.updated === 0) {
          notifyInfo(`Нічого не змінилося: вибрані товари вже ${edited ? 'позначені як відредаговані' : 'без позначки редагування'}.`)
        } else {
          notifySuccess(`${edited ? 'Позначено як відредаговані' : 'Знято позначку редагування'}: ${result.data.updated}.`)
        }
        reloadAll()
      } else {
        notifyError(problemMessage(result.error, 'Не вдалося оновити статус редагування.'))
      }
    } catch {
      notifyError(NETWORK_ERROR)
    }
    setPending(null)
  }

  function openBulk(action: BulkAction) {
    setBulkError(null)
    setBulkAction(action)
  }

  async function applyBulk(action: BulkAction, value: string, addComplementIds?: string[]) {
    setBulkBusy(true)
    setBulkError(null)
    try {
      const productIds = [...selected]
      const result = action === 'availabilityMode'
        ? await withCsrf((headers) => setProductsAvailabilityMode(headers, productIds, value as ProductAvailabilityMode))
        : await withCsrf((headers) => bulkUpdateProducts(headers, { ...bulkBody(action, value, productIds), addComplementIds }))
      if (result.response.ok) {
        const updated = result.data?.updated ?? 0
        setBulkAction(null)
        clearSelection()
        if (updated === 0) notifyInfo('Нічого не змінилося: у вибраних товарах це вже так.')
        else notifySuccess(`${BULK_DONE[action]}: ${updated}.`)
        reloadAll()
      } else {
        setBulkError(fieldErrors(result.error).addComplementIds ?? problemMessage(result.error, 'Зміни не збережено.'))
      }
    } catch {
      setBulkError(NETWORK_ERROR)
    }
    setBulkBusy(false)
  }

  const emptyText = listEmptyText(products, 'Не вдалося завантажити товари.', 'Товарів за цими умовами немає.')

  const pager = (
    <Paginator
      page={state.page}
      pageSize={state.pageSize}
      totalPages={page?.totalPages}
      isLoading={products.isFetching}
      onPageChange={(next) => update({ page: next })}
      onPageSizeChange={(size) => update({ pageSize: size })}
      onRefresh={reloadAll}
    />
  )

  return (
    <ListPage className="catalog-products-page">
      <PageHeader
        title="Товари"
        actions={
          <>
          {openMerge && <Button variant="light" onClick={openMerge}>Об’єднати</Button>}
          {canEdit && <Button leftSection={<IconLink size={16} />}
            onClick={() => {
              if (selected.size > maxSources) {
                notifyInfo(`Вибрано ${selected.size}. Для конструктора залиште до ${maxSources} товарів.`)
                return
              }
              navigate('/catalog/product-links', { state: { sourceIds: [...selected], categoryId: state.categoryId || null } })
            }}>
            Конструктор зв’язків{selected.size ? ` · ${selected.size}` : ''}
          </Button>}
          <Button
            variant={state.archived ? 'filled' : 'default'}
            aria-pressed={Boolean(state.archived)}
            leftSection={<IconArchive size={16} />}
            onClick={() =>
              update(
                state.archived
                  ? { archived: null, page: 1 }
                  : {
                      archived: 'true',
                      fill: null,
                      edited: null,
                      newDays: null,
                      hiddenWithStock: null,
                      ...(state.stock === 'out' ? { stock: null } : {}),
                      page: 1,
                    },
              )
            }
          >
            Архів
          </Button>
          <Can permission={PermissionKeys.Catalog.RunImport}>
            <Button variant="default" leftSection={<IconFileImport size={16} />} onClick={() => navigate('/catalog/import')}>
              Імпорт
            </Button>
          </Can>
          <Can permission={PermissionKeys.Catalog.EditProducts}>
            <Button leftSection={<IconPlus size={16} />} loading={pending === 'copy'} onClick={() => setCreating('new')}>Новий товар</Button>
          </Can>
          </>
        }
      />

      {creating ? (
        <Suspense fallback={null}>
          <CreateProductModal
            opened
            draft={creating === 'new' ? undefined : creating}
            categories={categories}
            categoryMeta={categoryMeta}
            brands={brandOptions}
            labels={manualLabels}
            defaultCategoryId={state.categoryId || null}
            onClose={() => setCreating(null)}
            onCreated={(id, options) => {
              reloadAll()
              if (options?.keepAdding) {
                setCreating('new')
              } else {
                setCreating(null)
                navigate(productHref(id))
              }
            }}
          />
        </Suspense>
      ) : null}

      <div className="products-register" data-view={view}>
        <ProductsFilters
          state={state}
          tab={tab}
          counts={counts.status === 'ready' ? counts.data : undefined}
          onTabChange={changeTab}
          categories={categories}
          categoryMeta={categoryMeta}
          brands={brandOptions}
          labels={labelFilterOptions}
          filtered={filtered}
          update={update}
          reset={reset}
          actions={
            <>
              <ProductsViewToggle value={view} onChange={setView} />
              {page ? <span className="app-filter-summary">Знайдено: {countFormat.format(page.totalItems)}</span> : null}
              {pager}
            </>
          }
        />

        <ListPageBody>
          <div className="products-list-surface" onContextMenu={handleListContextMenu}>
            {view === 'tiles' ? (
              <ProductsTiles
                rows={rows}
                isLoading={products.isLoading}
                isFetching={products.isFetching}
                skeletons={state.pageSize}
                emptyText={emptyText}
                selection={tableSelection}
              />
            ) : (
              <DataTable
                ariaLabel="Товари"
                columns={compactList ? mobileProductsColumns : productsColumns}
                data={rows}
                density={compactList ? 'normal' : 'compact'}
                getRowId={getRowId}
                isLoading={products.isLoading}
                isFetching={products.isFetching}
                minWidth={0}
                height="100%"
                manualSorting
                sorting={sorting}
                onSortingChange={(next) => update({ sort: sortingToProductSort(next) })}
                onRowClick={onRowClick}
                selection={tableSelection}
                emptyText={emptyText}
                footer={
                  selected.size > 0 ? (
                    <>
                      <span className="catalog-bulk-hint">
                        Вибрано: <b>{selected.size}</b> · ПКМ для дій
                      </span>
                      {pager}
                    </>
                  ) : (
                    pager
                  )
                }
              />
            )}
          </div>
        </ListPageBody>
      </div>

      {contextMenu && selected.size > 0 ? (
        <ProductsBulkMenu
          position={contextMenu}
          count={selected.size}
          pending={pending}
          canEdit={canEdit}
          canDelete={canDelete}
          onCopy={() => void copyProduct()}
          onHistory={selected.size === 1 && can(PermissionKeys.Catalog.ViewHistory) && can(PermissionKeys.Accounting.View)
            ? () => navigate('/warehouse/product-history?' + new URLSearchParams({ account: 'polivalko-native', productRef: [...selected][0] }),
                { state: { backTo: '/catalog/products' + search, backLabel: 'Товари' } })
            : undefined}
          onMerge={openMerge}
          onRemove={(action) => setRemoval({
            action,
            items: rows.filter(row => selected.has(row.id)).map(row => ({ id: row.id, label: `${row.sku} · ${productName(row)}` })),
          })}
          canBrand={brandOptions !== null}
          canLabels={manualLabels !== null}
          onPrintLabels={() => setLabelsOpen(true)}
          onVisible={(visible) => void setVisible(visible)}
          onEdited={(edited) => void setEditedBulk(edited)}
          onAction={openBulk}
          onClear={clearSelection}
          onClose={() => setContextMenu(null)}
        />
      ) : null}

      {mergeIds && (
        <Suspense fallback={null}>
          <ProductMergeDialog ids={mergeIds} onClose={() => setMergeIds(null)}
            onDone={() => { setMergeIds(null); clearSelection(); reloadAll() }} />
        </Suspense>
      )}

      {removal ? (
        <Suspense fallback={null}>
          <ProductRemovalDialog
            {...removal}
            onClose={() => setRemoval(null)}
            onDone={(updated) => {
              clearSelection()
              if (updated === rows.length && state.page > 1 && state.page === page?.totalPages) {
                update({ page: state.page - 1 })
                counts.reload()
              } else reloadAll()
            }}
          />
        </Suspense>
      ) : null}

      {labelsOpen && selectedLabelItems.length > 0 ? (
        <Suspense fallback={null}>
          <LabelPrintModal
            opened
            title={`Друк цінників · ${selectedLabelItems.length} поз.`}
            items={selectedLabelItems}
            onClose={() => setLabelsOpen(false)}
          />
        </Suspense>
      ) : null}

      {selected.size > 0 && bulkAction ? (
        <Suspense fallback={null}>
          <ProductsBulkDialog
            action={bulkAction}
            productIds={[...selected]}
            categories={categories}
            categoryMeta={categoryMeta}
            brands={brandOptions ? [{ value: NO_BRAND, label: 'Без бренду (прибрати бренд)' }, ...brandOptions] : []}
            labels={manualLabels ?? []}
            busy={bulkBusy}
            error={bulkError}
            onSubmit={(action, value, ids) => void applyBulk(action, value, ids)}
            onClose={() => {
              if (!bulkBusy) setBulkAction(null)
            }}
          />
        </Suspense>
      ) : null}
    </ListPage>
  )
}
