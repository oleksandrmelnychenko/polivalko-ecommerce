import { ActionIcon, Button, CloseButton, Group, Pill, Popover, Select, SimpleGrid, Text, TextInput, Tooltip } from '@mantine/core'
import { IconAdjustmentsHorizontal, IconFilterOff, IconSearch } from '@tabler/icons-react'
import { useCallback, useEffect, useMemo, useRef, useState, type ReactNode } from 'react'
import { createSmartOptionsFilter, smartOptionsFilter } from '@/shared/lib/smartSelect'
import { useDebouncedSearch } from '@/shared/lib/useDebouncedSearch'
import '@/shared/ui/filter-bar.css'
import { PRODUCT_AVAILABILITY_MODE_OPTIONS, type ProductCounts } from '../api/catalogApi'
import type { CategoryOption } from '../lib/categoryTree'
import { usePermissions } from '@/features/auth'
import { EDITED_OPTIONS, FILL_OPTIONS, NEW_PRODUCT_DAYS, PRICE_OPTIONS, PRODUCT_SORT_OPTIONS, STOCK_OPTIONS, VISIBLE_OPTIONS, type ProductsState, type ProductsTab } from '../lib/productFilters'
import type { ProductsPatch } from '../lib/useProductsState'

type Option = { value: string; label: string }

const PRODUCT_TAB_OPTIONS = [
  { value: 'all', label: 'Усі', key: 'all' },
  { value: 'not_edited', label: 'Не редагувались', key: 'notEdited' },
  { value: 'fill', label: 'Потребують наповнення', key: 'needsFilling' },
  { value: 'new', label: `Нові за ${NEW_PRODUCT_DAYS} днів`, key: 'recent30' },
  { value: 'hidden', label: 'Приховані із залишком', key: 'hiddenWithStock' },
  { value: 'out', label: 'Немає в наявності', key: 'outOfStock' },
] as const

type ProductsFiltersProps = {
  state: ProductsState
  tab: ProductsTab
  counts?: ProductCounts
  onTabChange: (tab: ProductsTab) => void
  categories: CategoryOption[]
  categoryMeta?: ReadonlyMap<string, readonly string[]>
  brands: Option[] | null
  labels: Option[] | null
  filtered: boolean
  update: (patch: ProductsPatch) => void
  reset: () => void
  actions: ReactNode
}

function withCurrent(options: Option[], value: string, missing: string): Option[] {
  return value && !options.some((option) => option.value === value) ? [...options, { value, label: missing }] : options
}

function findLabel(options: readonly Option[] | null | undefined, value: string, fallback: string): string {
  return options?.find((option) => option.value === value)?.label ?? fallback
}

const CATEGORY_FIELDS_MIN_WIDTH = 575

export function ProductsFilters({ state, tab, counts, onTabChange, categories, categoryMeta, brands, labels, filtered, update, reset, actions }: ProductsFiltersProps) {
  const { isSuperuser } = usePermissions()
  const [moreOpen, setMoreOpen] = useState(false)
  const toolbarRef = useRef<HTMLDivElement | null>(null)
  const actionsRef = useRef<HTMLDivElement | null>(null)
  const [collapseCategory, setCollapseCategory] = useState(false)

  useEffect(() => {
    const node = toolbarRef.current
    if (!node || typeof ResizeObserver === 'undefined') return
    const updateFit = () => {
      const actionsWidth = actionsRef.current?.offsetWidth ?? 520
      const needed = actionsWidth + CATEGORY_FIELDS_MIN_WIDTH + 16
      setCollapseCategory(node.clientWidth > 0 && node.clientWidth < needed)
    }
    updateFit()
    const observer = new ResizeObserver(updateFit)
    observer.observe(node)
    if (actionsRef.current) observer.observe(actionsRef.current)
    return () => observer.disconnect()
  }, [])
  const commitQ = useCallback((value: string) => update({ q: value }), [update])
  const search = useDebouncedSearch(state.q, commitQ, 250)
  const categoryFilter = useMemo(() => createSmartOptionsFilter(categoryMeta), [categoryMeta])
  const tabOptions = useMemo(
    () =>
      PRODUCT_TAB_OPTIONS.map(({ value, label, key }) => {
        const count = counts ? counts[key] : null
        return { value, label: count !== null ? `${label} (${count})` : label }
      }),
    [counts],
  )

  const updateAfterFlush = useCallback(
    (patch: ProductsPatch) => {
      search.flush()
      update(patch)
    },
    [search, update],
  )

  function resetAll() {
    search.cancel()
    setMoreOpen(false)
    reset()
  }

  function resetSecondary() {
    updateAfterFlush({
      ...(collapseCategory ? { categoryId: null } : {}),
      brand: null,
      labelId: null,
      fill: null,
      edited: null,
      stock: null,
      visible: null,
      availabilityMode: null,
      price: null,
      sort: null,
    })
  }

  const secondaryCount = [
    ...(collapseCategory ? [state.categoryId] : []),
    state.brand,
    state.labelId,
    state.fill,
    state.edited,
    state.stock,
    state.visible,
    state.availabilityMode,
    state.price,
    state.sort,
  ].filter(Boolean).length

  const activeChips = useMemo(() => {
    const chips: { key: string; label: string; clear: () => void }[] = []
    if (state.archived) {
      chips.push({ key: 'archived', label: 'Архівні товари', clear: () => update({ archived: null }) })
    }
    if (state.categoryId) {
      chips.push({
        key: 'category',
        label: `Категорія: ${findLabel(categories, state.categoryId, 'Обрана').replace(/^[·—\s]+/, '')}`,
        clear: () => update({ categoryId: null }),
      })
    }
    if (state.brand) {
      chips.push({ key: 'brand', label: `Бренд: ${state.brand}`, clear: () => update({ brand: null }) })
    }
    if (state.labelId) {
      chips.push({ key: 'label', label: `Мітка: ${findLabel(labels, state.labelId, 'Обрана')}`, clear: () => update({ labelId: null }) })
    }
    if (state.fill && !(!state.archived && tab === 'fill')) {
      chips.push({ key: 'fill', label: `Наповнення: ${findLabel(FILL_OPTIONS, state.fill, state.fill)}`, clear: () => update({ fill: null }) })
    }
    if (state.edited && !(!state.archived && tab === 'not_edited')) {
      chips.push({ key: 'edited', label: `Редагування: ${findLabel(EDITED_OPTIONS, state.edited, state.edited)}`, clear: () => update({ edited: null }) })
    }
    if (state.stock && !(!state.archived && tab === 'out')) {
      chips.push({ key: 'stock', label: `Залишок: ${findLabel(STOCK_OPTIONS, state.stock, state.stock)}`, clear: () => update({ stock: null }) })
    }
    if (state.visible) {
      chips.push({ key: 'visible', label: `На сайті: ${findLabel(VISIBLE_OPTIONS, state.visible, state.visible)}`, clear: () => update({ visible: null }) })
    }
    if (state.availabilityMode) {
      chips.push({
        key: 'availabilityMode',
        label: `Наявність: ${findLabel(PRODUCT_AVAILABILITY_MODE_OPTIONS, state.availabilityMode, state.availabilityMode)}`,
        clear: () => update({ availabilityMode: null }),
      })
    }
    if (state.price) {
      chips.push({
        key: 'price',
        label: `Ціна: ${findLabel(PRICE_OPTIONS, state.price, state.price)}`,
        clear: () => update({ price: null }),
      })
    }
    if (state.newDays && !(!state.archived && tab === 'new')) {
      chips.push({ key: 'newDays', label: `Нові за ${state.newDays} дн.`, clear: () => update({ newDays: null }) })
    }
    if (state.hiddenWithStock && !(!state.archived && tab === 'hidden')) {
      chips.push({ key: 'hiddenWithStock', label: 'Приховані в наявності', clear: () => update({ hiddenWithStock: null }) })
    }
    if (state.sort) {
      chips.push({
        key: 'sort',
        label: `Сортування: ${findLabel(PRODUCT_SORT_OPTIONS, state.sort, state.sort)}`,
        clear: () => update({ sort: null }),
      })
    }
    return chips
  }, [categories, labels, state.archived, state.availabilityMode, state.brand, state.categoryId, state.edited, state.fill, state.hiddenWithStock, state.labelId, state.newDays, state.price, state.sort, state.stock, state.visible, tab, update])

  return (
    <div className="products-toolbar" role="search" aria-label="Пошук і фільтри товарів">
      <div ref={toolbarRef} className="products-toolbar-row">
        <div className="products-toolbar-fields">
          {!state.archived ? (
            <Select
              className="app-status-select"
              aria-label="Вибірка товарів"
              allowDeselect={false}
              data={tabOptions}
              value={tab}
              onChange={(value) => {
                if (!value) return
                search.flush()
                onTabChange(value as ProductsTab)
              }}
              renderOption={({ option }) => {
                const base = PRODUCT_TAB_OPTIONS.find((item) => item.value === option.value)
                const count = counts && base ? counts[base.key] : null
                return (
                  <div className="app-status-option">
                    <span>{base?.label ?? option.label}</span>
                    {count !== null ? <span className="app-status-option-count">{count}</span> : null}
                  </div>
                )
              }}
            />
          ) : null}

          <TextInput
            className="products-toolbar-search"
            aria-label="Пошук товарів"
            placeholder="Пошук за всіма полями: назва, код, артикул, штрихкод, бренд, категорія, опис, характеристики…"
            value={search.text}
            leftSection={<IconSearch size={16} stroke={1.7} />}
            rightSection={search.text ? <CloseButton size="sm" aria-label="Очистити пошук" onClick={search.clear} /> : null}
            autoComplete="off"
            spellCheck={false}
            onChange={(event) => search.changeText(event.currentTarget.value)}
            onKeyDown={(event) => {
              if (event.key === 'Enter') search.flush()
            }}
          />

          {!collapseCategory ? (
            <Select
              className="products-toolbar-category"
              aria-label="Категорія"
              placeholder="Усі категорії"
              data={withCurrent(categories, state.categoryId, 'Поточна категорія')}
              value={state.categoryId || null}
              searchable
              clearable
              filter={categoryFilter}
              nothingFoundMessage="Нічого не знайдено"
              onChange={(value) => updateAfterFlush({ categoryId: value })}
            />
          ) : null}

          <Popover
            opened={moreOpen}
            onChange={setMoreOpen}
            width={560}
            position="bottom-start"
            shadow="md"
            withinPortal
            trapFocus={false}
            closeOnClickOutside
          >
            <Popover.Target>
              <Button
                className="products-toolbar-more-btn"
                variant={moreOpen || secondaryCount > 0 ? 'filled' : 'default'}
                aria-expanded={moreOpen}
                leftSection={<IconAdjustmentsHorizontal size={16} stroke={1.7} />}
                rightSection={secondaryCount > 0 ? <span className="app-filter-toggle-count">{secondaryCount}</span> : null}
                onClick={() => setMoreOpen((open) => !open)}
              >
                Фільтри
              </Button>
            </Popover.Target>
            <Popover.Dropdown className="products-filters-popover">
              <Group justify="space-between" mb="xs">
                <Text size="sm" fw={600}>Додаткові фільтри та сортування</Text>
                {secondaryCount > 0 ? (
                  <Button size="compact-xs" variant="subtle" color="gray" onClick={resetSecondary}>
                    Очистити ({secondaryCount})
                  </Button>
                ) : null}
              </Group>
              <SimpleGrid cols={{ base: 1, sm: 2 }} spacing="xs">
                {collapseCategory ? (
                  <Select
                    label="Категорія"
                    placeholder="Усі категорії"
                    data={withCurrent(categories, state.categoryId, 'Поточна категорія')}
                    value={state.categoryId || null}
                    searchable
                    clearable
                    filter={categoryFilter}
                    comboboxProps={{ withinPortal: false }}
                    nothingFoundMessage="Нічого не знайдено"
                    onChange={(value) => updateAfterFlush({ categoryId: value })}
                  />
                ) : null}
                {brands ? (
                  <Select
                    label="Бренд"
                    placeholder="Усі бренди"
                    data={withCurrent(brands, state.brand, state.brand)}
                    value={state.brand || null}
                    searchable
                    clearable
                    filter={smartOptionsFilter}
                    comboboxProps={{ withinPortal: false }}
                    nothingFoundMessage="Нічого не знайдено"
                    onChange={(value) => updateAfterFlush({ brand: value })}
                  />
                ) : null}
                {labels ? (
                  <Select
                    label="Мітка"
                    placeholder="Будь-яка"
                    data={withCurrent(labels, state.labelId, 'Видалена мітка')}
                    value={state.labelId || null}
                    searchable
                    clearable
                    filter={smartOptionsFilter}
                    comboboxProps={{ withinPortal: false }}
                    nothingFoundMessage="Нічого не знайдено"
                    onChange={(value) => updateAfterFlush({ labelId: value })}
                  />
                ) : null}
                <Select
                  label="Наповнення"
                  placeholder="Будь-яке"
                  data={FILL_OPTIONS}
                  value={state.fill || null}
                  clearable
                  comboboxProps={{ withinPortal: false }}
                  onChange={(value) => updateAfterFlush({ fill: value })}
                />
                <Select
                  label="Редагування"
                  placeholder="Усі"
                  data={EDITED_OPTIONS}
                  value={state.edited || null}
                  clearable
                  comboboxProps={{ withinPortal: false }}
                  onChange={(value) => updateAfterFlush({ edited: value })}
                />
                <Select
                  label="Залишок"
                  placeholder="Будь-який"
                  data={STOCK_OPTIONS}
                  value={state.stock || null}
                  clearable
                  comboboxProps={{ withinPortal: false }}
                  onChange={(value) => updateAfterFlush({ stock: value })}
                />
                <Select
                  label="Ціна"
                  placeholder="Будь-яка"
                  data={isSuperuser ? PRICE_OPTIONS : PRICE_OPTIONS.filter((option) => option.value !== 'below_cost')}
                  value={state.price || null}
                  clearable
                  comboboxProps={{ withinPortal: false }}
                  onChange={(value) => updateAfterFlush({ price: value })}
                />
                <Select
                  label="На сайті"
                  placeholder="Усі"
                  data={VISIBLE_OPTIONS}
                  value={state.visible || null}
                  clearable
                  comboboxProps={{ withinPortal: false }}
                  onChange={(value) => updateAfterFlush({ visible: value })}
                />
                <Select
                  label="Режим наявності"
                  placeholder="Усі режими"
                  data={PRODUCT_AVAILABILITY_MODE_OPTIONS}
                  value={state.availabilityMode || null}
                  clearable
                  comboboxProps={{ withinPortal: false }}
                  onChange={(value) => updateAfterFlush({ availabilityMode: value })}
                />
                <Select
                  label="Сортування"
                  placeholder={state.q ? 'За релевантністю' : 'Назва (А → Я)'}
                  data={PRODUCT_SORT_OPTIONS}
                  value={state.sort || null}
                  clearable
                  comboboxProps={{ withinPortal: false }}
                  onChange={(value) => updateAfterFlush({ sort: value })}
                />
              </SimpleGrid>
              <Group justify="flex-end" mt="sm">
                <Button size="xs" onClick={() => setMoreOpen(false)}>Готово</Button>
              </Group>
            </Popover.Dropdown>
          </Popover>

          {filtered ? (
            <Tooltip label="Скинути всі фільтри">
              <ActionIcon variant="default" size={36} radius={12} aria-label="Скинути фільтри" onClick={resetAll}>
                <IconFilterOff size={17} stroke={1.7} />
              </ActionIcon>
            </Tooltip>
          ) : null}
        </div>

        <div ref={actionsRef} className="products-toolbar-actions">{actions}</div>
      </div>

      {activeChips.length > 0 ? (
        <div className="products-active-chips" aria-label="Активні фільтри">
          {activeChips.map((chip) => (
            <Pill key={chip.key} withRemoveButton size="sm" onRemove={chip.clear}>
              {chip.label}
            </Pill>
          ))}
          {activeChips.length > 1 ? (
            <button type="button" className="products-chips-clear" onClick={resetAll}>
              Скинути все
            </button>
          ) : null}
        </div>
      ) : null}
    </div>
  )
}
