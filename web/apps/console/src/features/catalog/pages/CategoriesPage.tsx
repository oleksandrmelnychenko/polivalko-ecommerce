import { ActionIcon, Button, CloseButton, Group, Select, Stack, Text, TextInput, Tooltip } from '@mantine/core'
import { searchCategoryTree, ukCompare } from '@polivalko/shared/lib/searchEngine'
import { IconChevronLeft, IconFileImport, IconFilterOff, IconPlus, IconRefresh, IconSearch, IconTrash } from '@tabler/icons-react'
import { lazy, Suspense, useCallback, useMemo, useState } from 'react'
import { usePermissions } from '@/features/auth'
import { withCsrf } from '@/shared/api/csrf'
import { NETWORK_ERROR, problemMessage } from '@/shared/api/problem'
import { useApiQuery } from '@/shared/api/useApiQuery'
import { PermissionKeys } from '@/shared/auth/permissionKeys'
import { CatalogEditorModal } from '../components/CatalogEditorModal'
import { CatalogSelectionMark } from '../components/DictionaryLayout'
import { ConfirmDialog } from '@/shared/ui/ConfirmDialog'
import { DataTable } from '@/shared/ui/data-table/DataTable'
import type { DataTableColumn, DataTableSortingState } from '@/shared/ui/data-table/types'
import { FilterBar } from '@/shared/ui/FilterBar'
import { ListPage, ListPageBody } from '@/shared/ui/ListPage'
import { notifySuccess } from '@/shared/ui/notify'
import { PageHeader } from '@/shared/ui/PageHeader'
import { deleteCategory, getCategories, type ConsoleCategory } from '../api/catalogApi'
import { getAttributes } from '../api/dictionariesApi'
import { CategoryDetailPane } from '../components/CategoryDetailPane'
import { CategoryForm } from '../components/CategoryForm'
import { CategoryMark } from '../components/CategoryMark'
import { categoryIcon } from '../lib/categoryIcons'
import { isHidden, orderCategories, type OrderedCategory } from '../lib/categoryTree'
import { useListParams } from '../lib/useListParams'
import '../components/catalog.css'
import '@/shared/ui/split/split.css'
import '../components/catalog-detail.css'
import { DrawerCancelButton } from '@/shared/ui/DrawerCancelButton'

const CategoryImportDialog = lazy(() =>
  import('../components/CategoryImportDialog').then((m) => ({ default: m.CategoryImportDialog })),
)

const FORM_ID = 'catalog-category-form'
const getRowId = (row: CategoryDisplayRow) => row.id
const LIST_KEYS = ['id', 'q', 'filter', 'sort'] as const
const countFormat = new Intl.NumberFormat('uk-UA')

const CATEGORY_FILTER_OPTIONS = [
  { value: 'visible', label: 'Видимі' },
  { value: 'hidden', label: 'Приховані' },
  { value: 'empty', label: 'Без товарів (0)' },
  { value: 'no-filters', label: 'Без фільтрів' },
]

const CATEGORY_SORT_VALUES = ['name_asc', 'name_desc', 'products_desc', 'products_asc'] as const
type CategorySort = (typeof CATEGORY_SORT_VALUES)[number]

type CategoryDisplayRow = OrderedCategory & {
  breadcrumb?: string
}

type Editing = { category: ConsoleCategory | null; key: number; focusFilters: boolean }

export function CategoriesPage() {
  const { can } = usePermissions()
  const canImport = can(PermissionKeys.Catalog.ManageCategories)
  const categories = useApiQuery('catalog-categories', () => getCategories())
  const attributes = useApiQuery('catalog-attributes', () => getAttributes())
  const [editing, setEditing] = useState<Editing | null>(null)
  const [opened, setOpened] = useState(false)
  const [importOpened, setImportOpened] = useState(false)
  const [busy, setBusy] = useState(false)
  const [confirming, setConfirming] = useState(false)
  const [deleteError, setDeleteError] = useState<string | null>(null)
  const [formDirty, setFormDirty] = useState(false)

  const { values: picked, set: pick } = useListParams(LIST_KEYS)
  const search = picked.q
  const filter = CATEGORY_FILTER_OPTIONS.some((o) => o.value === picked.filter) ? picked.filter : ''
  const sort: CategorySort | '' = (CATEGORY_SORT_VALUES as readonly string[]).includes(picked.sort)
    ? (picked.sort as CategorySort)
    : ''

  const all = useMemo(() => categories.data ?? [], [categories.data])
  const ordered = useMemo(() => orderCategories(all), [all])

  const inherits = useMemo(() => {
    const byId = new Map(all.map((item) => [item.id, item]))
    const ids = new Set<string>()
    for (const item of all) {
      if (item.filterAttributes.length) continue
      for (let parent = item.parentId ? byId.get(item.parentId) : undefined, depth = 0; parent && depth < 10; parent = parent.parentId ? byId.get(parent.parentId) : undefined, depth++) {
        if (parent.filterAttributes.length) {
          ids.add(item.id)
          break
        }
      }
    }
    return ids
  }, [all])

  const searching = Boolean(search.trim())

  const rows = useMemo<CategoryDisplayRow[]>(() => {
    const passesFilter = (c: OrderedCategory) => {
      if (filter === 'visible') return !isHidden(c)
      if (filter === 'hidden') return isHidden(c)
      if (filter === 'empty') return c.productCount === 0
      if (filter === 'no-filters') return c.filterAttributes.length === 0 && !inherits.has(c.id)
      return true
    }

    let list: CategoryDisplayRow[]
    if (searching) {
      const treeResult = searchCategoryTree(
        ordered.map((c) => ({
          ...c,
          code: c.navkoloRef,
          extra: c.filterAttributes,
        })),
        search,
      )
      list = treeResult.matches
        .filter((m) => passesFilter(m.item))
        .map((m) => ({
          ...m.item,
          depth: 0,
          breadcrumb: m.breadcrumb,
        }))
    } else {
      list = ordered.filter(passesFilter).map((c) => (filter ? { ...c, depth: 0 } : c))
    }

    if (sort) {
      const copy = [...list]
      copy.sort((a, b) => {
        if (sort === 'name_asc') return ukCompare(a.name, b.name)
        if (sort === 'name_desc') return ukCompare(b.name, a.name)
        if (sort === 'products_desc') return b.productCount - a.productCount || ukCompare(a.name, b.name)
        return a.productCount - b.productCount || ukCompare(a.name, b.name)
      })
      return copy.map((c) => ({ ...c, depth: 0 }))
    }
    return list
  }, [filter, inherits, ordered, search, searching, sort])

  const open = useCallback((category: ConsoleCategory | null, focusFilters = false) => {
    setDeleteError(null)
    setFormDirty(false)
    setEditing({ category, key: Date.now(), focusFilters })
    setOpened(true)
  }, [])

  function close() {
    if (busy) return
    setOpened(false)
  }

  function saved(savedCategory?: ConsoleCategory) {
    setFormDirty(false)
    setOpened(false)
    if (savedCategory?.id) {
      const exists = all.some((item) => item.id === savedCategory.id)
      categories.setData(exists ? all.map((item) => (item.id === savedCategory.id ? savedCategory : item)) : [...all, savedCategory])
      pick({ id: savedCategory.id, ...(searching || filter ? { q: null, filter: null } : {}) })
    }
    notifySuccess('Категорію збережено.')
    categories.reload()
  }

  async function remove() {
    const category = editing?.category
    if (!category) return
    setBusy(true)
    try {
      const result = await withCsrf((headers) => deleteCategory(headers, category.id))
      if (result.response.ok) {
        setFormDirty(false)
        setConfirming(false)
        setOpened(false)
        notifySuccess(`Категорію «${category.name}» видалено.`)
        categories.reload()
      } else {
        setConfirming(false)
        setDeleteError(problemMessage(result.error, 'Категорію не видалено.'))
      }
    } catch {
      setConfirming(false)
      setDeleteError(NETWORK_ERROR)
    }
    setBusy(false)
  }

  const selected = rows.find((row) => row.id === picked.id) ?? rows[0] ?? null
  const selectedId = selected?.id ?? null
  const selectCategory = useCallback((id: string) => {
    if (!rows.some((row) => row.id === id)) pick({ id, q: null, filter: null })
    else pick({ id })
  }, [pick, rows])
  const selectRow = useCallback((row: CategoryDisplayRow) => pick({ id: row.id }), [pick])
  const rowClassName = useCallback((row: CategoryDisplayRow) => (row.id === selectedId ? 'app-split-row-active' : undefined), [selectedId])

  const sorting = useMemo<DataTableSortingState>(() => {
    if (sort === 'name_asc') return [{ id: 'name', desc: false }]
    if (sort === 'name_desc') return [{ id: 'name', desc: true }]
    if (sort === 'products_desc') return [{ id: 'products', desc: true }]
    if (sort === 'products_asc') return [{ id: 'products', desc: false }]
    return []
  }, [sort])

  const handleSortingChange = useCallback(
    (next: DataTableSortingState) => {
      const first = next[0]
      if (!first) {
        pick({ sort: null })
        return
      }
      if (first.id === 'name') pick({ sort: first.desc ? 'name_desc' : 'name_asc' })
      else if (first.id === 'products') pick({ sort: first.desc ? 'products_desc' : 'products_asc' })
    },
    [pick],
  )

  const columns = useMemo<DataTableColumn<CategoryDisplayRow>[]>(
    () => [
      {
        id: 'name',
        header: 'Категорія',
        width: 180,
        fill: true,
        enableSorting: true,
        cell: (row) => (
          <button type="button" className="catalog-tree-cell category-pick" style={{ paddingInlineStart: Math.min(row.depth, 4) * 10 }} onClick={() => selectRow(row)}>
            {row.depth > 0 ? <span className="catalog-tree-branch" aria-hidden="true" /> : null}
            <CategoryMark category={row} />
            <span className="category-row-text">
              <span className="app-split-item-name">{row.name}</span>
              <small>
                {row.breadcrumb ? `${row.breadcrumb} · ` : ''}
                {isHidden(row) && (row.isVisible ? 'Прихована батьківська · ' : 'Прихована · ')}
                {row.filterAttributes.length ? `Фільтри: ${row.filterAttributes.length}` : inherits.has(row.id) ? 'Успадковані фільтри' : 'Без фільтрів'}
              </small>
            </span>
            <CatalogSelectionMark />
          </button>
        ),
      },
      {
        id: 'products',
        header: 'Товарів',
        width: 98,
        align: 'right',
        numeric: true,
        enableSorting: true,
        sortDescFirst: true,
        cell: (row) =>
          row.productCount ? (
            <span className="app-split-item-count">{countFormat.format(row.productCount)}</span>
          ) : (
            <span className="app-split-item-meta is-off">0</span>
          ),
      },
    ],
    [inherits, selectRow],
  )

  const current = editing?.category ?? null
  const canDelete = current !== null && Boolean(current.parentId)
  const filtered = Boolean(searching || filter || sort)
  const emptyText =
    categories.status === 'error' ? (
      <Stack align="center" gap={8}>
        <Text size="sm">{problemMessage(categories.problem, 'Не вдалося завантажити категорії.')}</Text>
        <Button size="xs" variant="default" onClick={categories.reload}>
          Спробувати ще раз
        </Button>
      </Stack>
    ) : filtered ? (
      'Нічого не знайдено.'
    ) : (
      'Категорій ще немає.'
    )

  return (
    <ListPage className="catalog-categories-page">
      <PageHeader
        title="Категорії"
        actions={
          <Group gap="xs">
            {canImport ? (
              <Button variant="default" leftSection={<IconFileImport size={16} stroke={1.8} />} onClick={() => setImportOpened(true)}>
                Імпортувати JSON
              </Button>
            ) : null}
            <Button leftSection={<IconPlus size={16} stroke={1.8} />} onClick={() => open(null)}>
              Нова підкатегорія
            </Button>
          </Group>
        }
      />

      <ListPageBody>
        <div className="app-split-layout" data-picked={selectedId !== null && picked.id === selectedId || undefined}>
          <div className="app-split-list">
            <FilterBar
              activeCount={filter ? 1 : 0}
              search={
                <TextInput
                  className="app-filter-wide"
                  aria-label="Пошук категорій за назвою, шляхом, адресою, описом або кодом Navkolo"
                  placeholder="Назва, батьківська група, опис, адреса або код…"
                  value={search}
                  leftSection={<IconSearch size={16} stroke={1.7} />}
                  rightSection={search ? <CloseButton size="sm" aria-label="Очистити пошук" onClick={() => pick({ q: null })} /> : null}
                  autoComplete="off"
                  spellCheck={false}
                  onChange={(event) => pick({ q: event.currentTarget.value || null })}
                />
              }
              actions={
                <>
                  {filtered ? (
                    <Tooltip label="Скинути фільтри й сортування">
                      <ActionIcon variant="default" aria-label="Скинути фільтри" onClick={() => pick({ q: null, filter: null, sort: null })}>
                        <IconFilterOff size={16} stroke={1.7} />
                      </ActionIcon>
                    </Tooltip>
                  ) : null}
                  {categories.data && <span className="category-results" title="Знайдено категорій">{countFormat.format(rows.length)}</span>}
                  <Tooltip label="Оновити">
                    <ActionIcon variant="subtle" color="gray" aria-label="Оновити" loading={categories.isFetching} onClick={categories.reload}>
                      <IconRefresh size={16} />
                    </ActionIcon>
                  </Tooltip>
                </>
              }
            >
              <Select
                aria-label="Стан категорії"
                placeholder="Усі категорії"
                data={CATEGORY_FILTER_OPTIONS}
                value={filter || null}
                clearable
                onChange={(value) => pick({ filter: value })}
              />
            </FilterBar>
            <DataTable
              ariaLabel="Категорії каталогу"
              columns={columns}
              data={categories.status === 'error' ? [] : rows}
              getRowId={getRowId}
              isLoading={categories.isLoading}
              isFetching={categories.isFetching}
              minWidth={0}
              height="100%"
              manualSorting
              sorting={sorting}
              onSortingChange={handleSortingChange}
              onRowClick={selectRow}
              rowClassName={rowClassName}
              emptyText={emptyText}
            />
          </div>
          <button type="button" className="category-back" onClick={() => pick({ id: null })}><IconChevronLeft size={16} />До списку категорій</button>
          <CategoryDetailPane
            category={selected}
            all={all}
            attributes={attributes.status === 'ready' ? (attributes.data ?? null) : null}
            onEdit={open}
            onSelect={selectCategory}
          />
        </div>
      </ListPageBody>

      {canImport && importOpened ? (
        <Suspense fallback={null}>
          <CategoryImportDialog onClose={() => setImportOpened(false)} onImported={categories.reload} />
        </Suspense>
      ) : null}

      <CatalogEditorModal
        icon={categoryIcon(current?.name ?? '', Boolean(current?.parentId) || !current)}
        opened={opened}
        onClose={close}
        dirty={formDirty && !busy}
        title={current ? `Категорія «${current.name}»` : 'Нова підкатегорія'}
        size="standard"
        className="category-editor-modal"
        closeOnEscape={!busy}
        footer={
          <Group justify="space-between" w="100%">
            {canDelete ? (
              <Button variant="subtle" color="red" leftSection={<IconTrash size={16} stroke={1.7} />} disabled={busy} onClick={() => setConfirming(true)}>
                Видалити
              </Button>
            ) : (
              <span />
            )}
            <Group gap="xs">
              <DrawerCancelButton disabled={busy} onCancel={close} />
              <Button type="submit" form={FORM_ID} loading={busy}>
                Зберегти категорію
              </Button>
            </Group>
          </Group>
        }
      >
        {editing ? <CategoryForm
            key={editing.key}
            formId={FORM_ID}
            category={editing.category}
            focusFilters={editing.focusFilters}
            all={all}
            attributes={attributes.status === 'ready' ? (attributes.data ?? null) : null}
            error={deleteError}
            onBusy={setBusy}
            onSaved={saved}
            onDirty={setFormDirty}
          /> : null}
      </CatalogEditorModal>

      <ConfirmDialog
        opened={confirming}
        title="Видалити категорію"
        message={current ? `Категорія «${current.name}» зникне з каталогу. Скасувати видалення не можна.` : ''}
        confirmLabel="Видалити категорію"
        danger
        busy={busy}
        onConfirm={() => void remove()}
        onClose={() => setConfirming(false)}
      />
    </ListPage>
  )
}
