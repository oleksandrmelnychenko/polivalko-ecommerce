import { ActionIcon, Button, CloseButton, Group, Pill, Popover, Select, SimpleGrid, Text, TextInput, Tooltip } from '@mantine/core'
import { useDebouncedCallback } from '@mantine/hooks'
import { IconAdjustmentsHorizontal, IconFilterOff, IconSearch } from '@tabler/icons-react'
import { useMemo, useState, type ReactNode } from 'react'
import { PRODUCT_AVAILABILITY_MODE_OPTIONS } from '../api/catalogApi'
import type { CategoryOption } from '../lib/categoryTree'
import { FILL_OPTIONS, STOCK_OPTIONS, VISIBLE_OPTIONS, type ProductsState } from '../lib/productFilters'
import type { ProductsPatch } from '../lib/useProductsState'

type Option = { value: string; label: string }

type ProductsFiltersProps = {
  state: ProductsState
  categories: CategoryOption[]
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

export function ProductsFilters({ state, categories, brands, labels, filtered, update, reset, actions }: ProductsFiltersProps) {
  const [text, setText] = useState(state.q)
  const [seenQ, setSeenQ] = useState(state.q)
  const [moreOpen, setMoreOpen] = useState(false)
  const commitSearch = useDebouncedCallback((value: string) => update({ q: value }), 250)

  if (seenQ !== state.q) {
    setSeenQ(state.q)
    setText(state.q)
  }

  function changeText(value: string) {
    setText(value)
    commitSearch(value)
  }

  function resetAll() {
    commitSearch.cancel()
    setMoreOpen(false)
    reset()
  }

  function resetSecondary() {
    update({ brand: null, labelId: null, fill: null, stock: null, visible: null, availabilityMode: null })
  }

  const secondaryCount = [state.brand, state.labelId, state.fill, state.stock, state.visible, state.availabilityMode].filter(Boolean).length

  const activeChips = useMemo(() => {
    const chips: { key: string; label: string; clear: () => void }[] = []
    if (state.categoryId) {
      chips.push({
        key: 'category',
        label: `Категорія: ${findLabel(categories, state.categoryId, 'Обрана').replace(/^[—\s]+/, '')}`,
        clear: () => update({ categoryId: null }),
      })
    }
    if (state.brand) {
      chips.push({ key: 'brand', label: `Бренд: ${state.brand}`, clear: () => update({ brand: null }) })
    }
    if (state.labelId) {
      chips.push({ key: 'label', label: `Мітка: ${findLabel(labels, state.labelId, 'Обрана')}`, clear: () => update({ labelId: null }) })
    }
    if (state.fill) {
      chips.push({ key: 'fill', label: `Наповнення: ${findLabel(FILL_OPTIONS, state.fill, state.fill)}`, clear: () => update({ fill: null }) })
    }
    if (state.stock) {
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
    return chips
  }, [categories, labels, state.availabilityMode, state.brand, state.categoryId, state.fill, state.labelId, state.stock, state.visible, update])

  return (
    <div className="products-toolbar" role="search" aria-label="Пошук і фільтри товарів">
      <div className="products-toolbar-row">
        <div className="products-toolbar-fields">
          <TextInput
            className="products-toolbar-search"
            aria-label="Пошук товарів"
            placeholder="Пошук по всіх полях: назва, артикул, штрихкод, бренд, категорія, опис, характеристики…"
            value={text}
            leftSection={<IconSearch size={16} stroke={1.7} />}
            rightSection={text ? <CloseButton size="sm" aria-label="Очистити пошук" onClick={() => changeText('')} /> : null}
            autoComplete="off"
            spellCheck={false}
            onChange={(event) => changeText(event.currentTarget.value)}
            onKeyDown={(event) => {
              if (event.key === 'Enter') commitSearch.flush()
            }}
          />

          <Select
            className="products-toolbar-category"
            aria-label="Категорія"
            placeholder="Усі категорії"
            data={withCurrent(categories, state.categoryId, 'Поточна категорія')}
            value={state.categoryId || null}
            searchable
            clearable
            nothingFoundMessage="Нічого не знайдено"
            onChange={(value) => update({ categoryId: value })}
          />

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
                variant={secondaryCount > 0 ? 'light' : 'default'}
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
                <Text size="sm" fw={600}>Додаткові фільтри</Text>
                {secondaryCount > 0 ? (
                  <Button size="compact-xs" variant="subtle" color="gray" onClick={resetSecondary}>
                    Очистити ({secondaryCount})
                  </Button>
                ) : null}
              </Group>
              <SimpleGrid cols={{ base: 1, sm: 2 }} spacing="xs">
                {brands ? (
                  <Select
                    label="Бренд"
                    placeholder="Усі бренди"
                    data={withCurrent(brands, state.brand, state.brand)}
                    value={state.brand || null}
                    searchable
                    clearable
                    comboboxProps={{ withinPortal: false }}
                    nothingFoundMessage="Нічого не знайдено"
                    onChange={(value) => update({ brand: value })}
                  />
                ) : null}
                {labels ? (
                  <Select
                    label="Мітка"
                    placeholder="Будь-яка"
                    data={withCurrent(labels, state.labelId, 'Видалена мітка')}
                    value={state.labelId || null}
                    clearable
                    comboboxProps={{ withinPortal: false }}
                    onChange={(value) => update({ labelId: value })}
                  />
                ) : null}
                <Select
                  label="Наповнення"
                  placeholder="Будь-яке"
                  data={FILL_OPTIONS}
                  value={state.fill || null}
                  clearable
                  comboboxProps={{ withinPortal: false }}
                  onChange={(value) => update({ fill: value })}
                />
                <Select
                  label="Залишок"
                  placeholder="Будь-який"
                  data={STOCK_OPTIONS}
                  value={state.stock || null}
                  clearable
                  comboboxProps={{ withinPortal: false }}
                  onChange={(value) => update({ stock: value })}
                />
                <Select
                  label="На сайті"
                  placeholder="Усі"
                  data={VISIBLE_OPTIONS}
                  value={state.visible || null}
                  clearable
                  comboboxProps={{ withinPortal: false }}
                  onChange={(value) => update({ visible: value })}
                />
                <Select
                  label="Режим наявності"
                  placeholder="Усі режими"
                  data={PRODUCT_AVAILABILITY_MODE_OPTIONS}
                  value={state.availabilityMode || null}
                  clearable
                  comboboxProps={{ withinPortal: false }}
                  onChange={(value) => update({ availabilityMode: value })}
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

        <div className="products-toolbar-actions">{actions}</div>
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
