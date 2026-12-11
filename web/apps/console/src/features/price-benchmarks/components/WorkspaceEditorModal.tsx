import {
  Alert,
  Badge,
  Button,
  Checkbox,
  Group,
  MultiSelect,
  Select,
  Stack,
  Switch,
  Text,
  Textarea,
  TextInput,
} from '@mantine/core'
import {
  IconCheck,
  IconSparkles,
  IconTrash,
  IconWorld,
} from '@tabler/icons-react'
import { useMemo, useState } from 'react'
import { ukCompare } from '@polivalko/shared/lib/searchEngine'
import { createSmartOptionsFilter, smartOptionsFilter } from '@/shared/lib/smartSelect'
import { AppEditorModal } from '@/shared/ui/AppEditorModal'
import type {
  CatalogBrandDto,
  CatalogCategoryDto,
  PriceBenchmarkSiteDto,
  PriceBenchmarkWorkspaceDetailDto,
  UpsertPriceBenchmarkWorkspaceRequest,
} from '../api/types'
import { DEFAULT_FORMULA } from '../lib/formulaEngine'
import {
  DEFAULT_TABLE_CONFIG,
  buildCategoryFilterMeta,
  buildCategoryOptions,
  reconcileColumnLayout,
} from '../lib/tableLayout'

export type WorkspaceEditorModalProps = {
  opened: boolean
  workspace: PriceBenchmarkWorkspaceDetailDto | null
  categories: readonly CatalogCategoryDto[]
  brands: readonly CatalogBrandDto[]
  sites: readonly PriceBenchmarkSiteDto[]
  saving: boolean
  deleting: boolean
  error: string | null
  onClose: () => void
  onSubmit: (workspaceId: string | null, payload: UpsertPriceBenchmarkWorkspaceRequest) => void
  onDelete?: (workspaceId: string) => void
  onOpenSitesManager: () => void
}

export function WorkspaceEditorModal({
  opened,
  workspace,
  categories,
  brands,
  sites,
  saving,
  deleting,
  error,
  onClose,
  onSubmit,
  onDelete,
  onOpenSitesManager,
}: WorkspaceEditorModalProps) {
  const isEditing = Boolean(workspace)
  const enabledSiteIds = useMemo(() => sites.filter((s) => s.isEnabled).map((s) => s.id), [sites])

  const [name, setName] = useState(() => workspace?.name ?? '')
  const [description, setDescription] = useState(() => workspace?.description ?? '')
  const [categoryId, setCategoryId] = useState<string | null>(() => workspace?.scope.categoryId ?? null)
  const [includeSubcategories, setIncludeSubcategories] = useState(
    () => workspace?.scope.includeSubcategories ?? true,
  )
  const [brandIds, setBrandIds] = useState<string[]>(() => workspace?.scope.brandIds ?? [])
  const [onlyInStock, setOnlyInStock] = useState(() => workspace?.scope.onlyInStock ?? false)
  const [onlyVisible, setOnlyVisible] = useState(() => workspace?.scope.onlyVisible ?? true)
  const [searchFilter, setSearchFilter] = useState(() => workspace?.scope.search ?? '')
  const [selectedSiteIds, setSelectedSiteIds] = useState<string[]>(
    () => workspace?.siteIds ?? enabledSiteIds,
  )
  const [confirmDelete, setConfirmDelete] = useState(false)

  const categoryOptions = useMemo(() => buildCategoryOptions(categories), [categories])
  const categoryFilter = useMemo(
    () => createSmartOptionsFilter(buildCategoryFilterMeta(categoryOptions)),
    [categoryOptions],
  )
  const brandOptions = useMemo(
    () =>
      [...brands]
        .sort((a, b) => ukCompare(a.name, b.name))
        .map((b) => ({ value: b.id, label: b.name })),
    [brands],
  )

  // Quick category presets highlighting «Все для поливу» and top-level / popular categories
  const presetCategories = useMemo(() => {
    const irrigationMatch = categoryOptions.find((c) => /все для поливу/i.test(c.name))
    const topLevel = categoryOptions.filter((c) => c.depth === 0)
    const subIrrigation = categoryOptions.filter(
      (c) => c.depth === 1 && /(крапельн|дощувач|автоматик|шланг|фітинг|насос|клапан)/i.test(c.name),
    )
    const list = [
      ...(irrigationMatch ? [irrigationMatch] : []),
      ...topLevel.filter((c) => c.value !== irrigationMatch?.value),
      ...subIrrigation,
    ]
    return list.slice(0, 8)
  }, [categoryOptions])

  function applyCategoryPreset(cat: { value: string; name: string } | null, presetTitle?: string) {
    if (cat) {
      setCategoryId(cat.value)
      setIncludeSubcategories(true)
      if (!name.trim() || !isEditing) {
        setName(presetTitle ?? cat.name)
      }
    } else {
      setCategoryId(null)
      setIncludeSubcategories(true)
      if (!name.trim() || !isEditing) {
        setName(presetTitle ?? 'Все для поливу')
      }
    }
    if (selectedSiteIds.length === 0 && enabledSiteIds.length > 0) {
      setSelectedSiteIds(enabledSiteIds)
    }
  }

  function toggleSite(siteId: string) {
    setSelectedSiteIds((prev) =>
      prev.includes(siteId) ? prev.filter((id) => id !== siteId) : [...prev, siteId],
    )
  }

  function handleSave() {
    const cleanName = name.trim()
    if (!cleanName) return

    const baseTableConfig = workspace?.tableConfig ?? DEFAULT_TABLE_CONFIG
    const payload: UpsertPriceBenchmarkWorkspaceRequest = {
      name: cleanName,
      description: description.trim() || null,
      scope: {
        categoryId,
        includeSubcategories,
        brandIds,
        onlyInStock,
        onlyVisible,
        search: searchFilter.trim() || null,
        includedProductIds: workspace?.scope.includedProductIds ?? [],
        excludedProductIds: workspace?.scope.excludedProductIds ?? [],
      },
      siteIds: selectedSiteIds,
      tableConfig: {
        ...baseTableConfig,
        columns: reconcileColumnLayout(baseTableConfig.columns, sites, selectedSiteIds),
      },
      formula: workspace?.formula ?? DEFAULT_FORMULA,
    }
    onSubmit(workspace?.id ?? null, payload)
  }

  return (
    <AppEditorModal
      opened={opened}
      onClose={onClose}
      size="standard"
      title={isEditing ? `Налаштування таблиці «${workspace!.name}»` : 'Нова таблиця звірки цін'}
      footer={
        <Group justify="space-between" w="100%">
          <div>
            {isEditing && onDelete ? (
              confirmDelete ? (
                <Group gap={6}>
                  <Button
                    size="xs"
                    color="red"
                    loading={deleting}
                    onClick={() => onDelete(workspace!.id)}
                  >
                    Підтвердити видалення
                  </Button>
                  <Button size="xs" variant="subtle" color="gray" onClick={() => setConfirmDelete(false)}>
                    Скасувати
                  </Button>
                </Group>
              ) : (
                <Button
                  size="sm"
                  color="red"
                  variant="subtle"
                  leftSection={<IconTrash size={15} />}
                  onClick={() => setConfirmDelete(true)}
                >
                  Видалити таблицю
                </Button>
              )
            ) : null}
          </div>
          <Group gap={8}>
            <Button variant="default" onClick={onClose}>
              Скасувати
            </Button>
            <Button
              color="brand"
              leftSection={<IconCheck size={16} />}
              loading={saving}
              disabled={!name.trim()}
              onClick={handleSave}
            >
              {isEditing ? 'Зберегти зміни' : 'Створити таблицю'}
            </Button>
          </Group>
        </Group>
      }
    >
      <Stack gap={16}>
        {error ? (
          <Alert color="red" role="alert">
            {error}
          </Alert>
        ) : null}

        {!isEditing ? (
          <div className="pb-preset-banner">
            <Group gap={6} mb={8}>
              <IconSparkles size={15} color="var(--brand-accent)" />
              <Text size="xs" fw={700}>
                Швидкі шаблони добірок товарів:
              </Text>
            </Group>
            <div className="pb-preset-chips-wrap">
              {!presetCategories.some((c) => /все для поливу/i.test(c.name)) ? (
                <button
                  type="button"
                  className="pb-preset-chip is-featured"
                  onClick={() => {
                    const firstIrr = categoryOptions.find((c) => /полив/i.test(c.name)) ?? null
                    applyCategoryPreset(firstIrr, 'Все для поливу')
                  }}
                >
                  ★ Все для поливу
                </button>
              ) : null}
              {presetCategories.map((cat) => (
                <button
                  key={cat.value}
                  type="button"
                  className={`pb-preset-chip ${categoryId === cat.value ? 'is-selected' : ''} ${/все для поливу/i.test(cat.name) ? 'is-featured' : ''}`}
                  onClick={() => applyCategoryPreset(cat)}
                >
                  {/все для поливу/i.test(cat.name) ? `★ ${cat.name}` : cat.name}
                </button>
              ))}
              <button
                type="button"
                className={`pb-preset-chip ${categoryId === null && name === 'Весь активний каталог' ? 'is-selected' : ''}`}
                onClick={() => applyCategoryPreset(null, 'Весь активний каталог')}
              >
                Весь активний каталог
              </button>
            </div>
          </div>
        ) : null}

        <div className="pb-modal-two-col">
          <TextInput
            label="Назва таблиці"
            placeholder="Напр., Все для поливу — Сезон"
            required
            value={name}
            onChange={(e) => setName(e.currentTarget.value)}
          />
          <TextInput
            label="Фільтр за назвою або артикулом (необов’язково)"
            placeholder="Напр., Hunter або PGJ"
            value={searchFilter}
            onChange={(e) => setSearchFilter(e.currentTarget.value)}
          />
        </div>

        <Textarea
          label="Коментар / призначення"
          placeholder="Яку групу товарів або стратегію відстежуємо в цій таблиці"
          autosize
          minRows={2}
          maxRows={3}
          value={description}
          onChange={(e) => setDescription(e.currentTarget.value)}
        />

        <div className="pb-modal-two-col">
          <Select
            label="Категорія каталогу"
            placeholder="Усі категорії"
            searchable
            clearable
            filter={categoryFilter}
            data={categoryOptions.map((c) => ({ value: c.value, label: c.label }))}
            value={categoryId}
            onChange={setCategoryId}
          />
          <MultiSelect
            label="Бренди"
            placeholder="Усі бренди"
            searchable
            clearable
            filter={smartOptionsFilter}
            data={brandOptions}
            value={brandIds}
            onChange={setBrandIds}
          />
        </div>

        <Group gap={20} wrap="wrap">
          <Switch
            color="brand"
            label="Ураховувати підкатегорії"
            checked={includeSubcategories}
            disabled={!categoryId}
            onChange={(e) => setIncludeSubcategories(e.currentTarget.checked)}
          />
          <Switch
            color="brand"
            label="Лише товари в наявності (> 0)"
            checked={onlyInStock}
            onChange={(e) => setOnlyInStock(e.currentTarget.checked)}
          />
          <Switch
            color="brand"
            label="Лише видимі на сайті"
            checked={onlyVisible}
            onChange={(e) => setOnlyVisible(e.currentTarget.checked)}
          />
        </Group>

        <div className="pb-sites-picker-box">
          <Group justify="space-between" mb={8}>
            <Group gap={6}>
              <IconWorld size={16} color="var(--brand-accent)" />
              <Text size="sm" fw={600}>
                Сайти конкурентів у колонках ({selectedSiteIds.length})
              </Text>
            </Group>
            <Group gap={8}>
              {sites.length > 0 ? (
                <Button
                  size="compact-xs"
                  variant="subtle"
                  color="gray"
                  onClick={() => setSelectedSiteIds(enabledSiteIds)}
                >
                  Обрати всі активні
                </Button>
              ) : null}
              <Button size="compact-xs" variant="light" color="brand" onClick={onOpenSitesManager}>
                Налаштувати сайти
              </Button>
            </Group>
          </Group>

          {sites.length === 0 ? (
            <Text size="xs" c="dimmed">
              Ще не додано жодного сайту конкурента. Ви можете створити таблицю зараз і додати сайти кнопкою «+ Сайт» прямо в шапці таблиці.
            </Text>
          ) : (
            <div className="pb-sites-grid">
              {sites.map((site) => {
                const checked = selectedSiteIds.includes(site.id)
                return (
                  <label
                    key={site.id}
                    className={`pb-site-check-card ${checked ? 'is-checked' : ''}`}
                  >
                    <Checkbox
                      size="xs"
                      checked={checked}
                      onChange={() => toggleSite(site.id)}
                    />
                    <span className="pb-site-dot" style={{ backgroundColor: site.color || '#00a046' }} />
                    <div className="pb-site-check-meta">
                      <strong>{site.name}</strong>
                      <span>{site.domain}</span>
                    </div>
                    {!site.isEnabled ? (
                      <Badge size="xs" color="gray" variant="light" ml="auto">
                        Вимк.
                      </Badge>
                    ) : null}
                  </label>
                )
              })}
            </div>
          )}
        </div>
      </Stack>
    </AppEditorModal>
  )
}
