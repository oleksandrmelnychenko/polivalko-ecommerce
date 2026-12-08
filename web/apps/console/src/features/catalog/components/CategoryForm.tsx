import { Alert, MultiSelect, NumberInput, Select, SimpleGrid, Stack, Switch, TagsInput, Textarea, TextInput } from '@mantine/core'
import { IconAlertCircle, IconAdjustmentsHorizontal, IconCategory, IconPhoto, IconSearch } from '@tabler/icons-react'
import { useMemo, useState, type FormEvent } from 'react'
import { withCsrf } from '@/shared/api/csrf'
import { fieldErrors, NETWORK_ERROR, problemMessage } from '@/shared/api/problem'
import { useApiQuery } from '@/shared/api/useApiQuery'
import { createSmartOptionsFilter } from '@/shared/lib/smartSelect'
import { useReportDirty } from '@/shared/lib/useReportDirty'
import { getAttributeNames, saveCategory, type ConsoleCategory } from '../api/catalogApi'
import type { AttributeDefinition } from '../api/dictionariesApi'
import { categorySearchMeta, descendantIds, MAX_CATEGORY_FILTERS, orderCategories } from '../lib/categoryTree'
import { categoryIcon } from '../lib/categoryIcons'
import { SeoSnippetFields } from '@/shared/ui/site/SeoSnippetFields'
import { CatalogSectionTitle } from './CatalogSectionTitle'
import { CategoryGlyph } from './CategoryMark'
import { ImageUploadField } from './ImageUploadField'

type CategoryFormProps = {
  formId: string
  category: ConsoleCategory | null
  focusFilters: boolean
  all: ConsoleCategory[]
  attributes: AttributeDefinition[] | null
  error: string | null
  onBusy: (busy: boolean) => void
  onSaved: (saved?: ConsoleCategory) => void
  onDirty?: (dirty: boolean) => void
}

type Fields = {
  parentId: string | null
  name: string
  slug: string
  navkoloRef: string
  filterAttributes: string[]
  sortOrder: number | string
  isVisible: boolean
  imageUrl: string | null
  description: string
  seoTitle: string
  seoDescription: string
}

const MAX_DESCRIPTION = 2000

const orNull = (value: string) => value.trim() || null

export function CategoryForm({ formId, category, focusFilters, all, attributes, error, onBusy, onSaved, onDirty }: CategoryFormProps) {
  const isTop = category !== null && !category.parentId
  const [fields, setFields] = useState<Fields>(() => ({
    parentId: category?.parentId ?? null,
    name: category?.name ?? '',
    slug: category?.slug ?? '',
    navkoloRef: category?.navkoloRef ?? '',
    filterAttributes: category?.filterAttributes ?? [],
    sortOrder: category?.sortOrder ?? 0,
    isVisible: category?.isVisible ?? true,
    imageUrl: category?.imageUrl ?? null,
    description: category?.description ?? '',
    seoTitle: category?.seoTitle ?? '',
    seoDescription: category?.seoDescription ?? '',
  }))
  const [pristine, setPristine] = useState(() => JSON.stringify(fields))
  useReportDirty(JSON.stringify(fields) !== pristine, onDirty)
  const [errors, setErrors] = useState<Record<string, string>>({})
  const [formError, setFormError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const names = useApiQuery(`catalog-attribute-names:${category?.id ?? 'new'}`, () => getAttributeNames(category?.id))

  const parents = useMemo(() => {
    const excluded = category ? descendantIds(all, category.id) : new Set<string>()
    return orderCategories(all)
      .filter((c) => !excluded.has(c.id))
      .map((c) => ({ value: c.id, label: `${'· '.repeat(c.depth)}${c.name}` }))
  }, [all, category])
  const parentFilter = useMemo(() => createSmartOptionsFilter(categorySearchMeta(all)), [all])
  const attrFilter = useMemo(() => {
    const meta = new Map<string, readonly string[]>()
    for (const attribute of attributes ?? []) {
      meta.set(attribute.name, [...attribute.aliases, attribute.unit ?? ''])
    }
    return createSmartOptionsFilter(meta)
  }, [attributes])

  const usage = useMemo(() => new Map((names.data ?? []).map((entry) => [entry.name.toLowerCase(), entry.productCount])), [names.data])
  const filterOptions = useMemo(() => {
    if (!attributes) return []
    const known = [...attributes]
      .sort((a, b) => a.sortOrder - b.sortOrder || a.name.localeCompare(b.name, 'uk'))
      .map((attribute) => {
        const count = usage.get(attribute.name.toLowerCase())
        const unit = attribute.unit ? `, ${attribute.unit}` : ''
        return { value: attribute.name, label: count ? `${attribute.name}${unit} · у ${count} тов.` : `${attribute.name}${unit}` }
      })
    const missing = fields.filterAttributes.filter((name) => !attributes.some((attribute) => attribute.name === name))
    return [...known, ...missing.map((name) => ({ value: name, label: `${name} (немає в довіднику)` }))]
  }, [attributes, fields.filterAttributes, usage])
  const unknownFilters = attributes ? fields.filterAttributes.filter((name) => !attributes.some((attribute) => attribute.name === name)) : []

  function set<K extends keyof Fields>(name: K, value: Fields[K]) {
    setFields((current) => ({ ...current, [name]: value }))
    setErrors((current) => ({ ...current, [name]: '' }))
  }

  async function submit(event: FormEvent) {
    event.preventDefault()
    if (busy) return
    setBusy(true)
    onBusy(true)
    setFormError(null)
    try {
      const result = await withCsrf((headers) =>
        saveCategory(headers, category ? category.id : null, {
          parentId: isTop ? null : fields.parentId || null,
          name: orNull(fields.name),
          slug: orNull(fields.slug),
          sortOrder: Number(fields.sortOrder) || 0,
          isVisible: fields.isVisible,
          navkoloRef: orNull(fields.navkoloRef),
          filterAttributes: fields.filterAttributes.map((s) => s.trim()).filter(Boolean),
          imageUrl: fields.imageUrl,
          description: orNull(fields.description),
          seoTitle: orNull(fields.seoTitle),
          seoDescription: orNull(fields.seoDescription),
        }),
      )
      if (result.response.ok) {
        setPristine(JSON.stringify(fields))
        onDirty?.(false)
        setBusy(false)
        onBusy(false)
        onSaved(result.data)
        return
      }
      setErrors(fieldErrors(result.error))
      setFormError(problemMessage(result.error, 'Категорію не збережено.'))
    } catch {
      setFormError(NETWORK_ERROR)
    }
    setBusy(false)
    onBusy(false)
  }

  const shownError = formError ?? error

  return (
    <form className="category-editor-form" id={formId} noValidate onSubmit={submit} aria-label={category ? `Категорія «${category.name}»` : 'Нова підкатегорія'}>
      <div className="category-editor-column">
        <section className="catalog-card" aria-labelledby="category-general-title">
          <CatalogSectionTitle id="category-general-title" icon={IconCategory}>Основне</CatalogSectionTitle>
          <Stack gap="xs">
            {isTop ? null : (
              <Select
                label="Батьківська категорія"
                placeholder="Оберіть"
                data={parents}
                value={fields.parentId}
                searchable
                filter={parentFilter}
                nothingFoundMessage="Нічого не знайдено"
                error={errors.parentId || undefined}
                onChange={(value) => set('parentId', value)}
              />
            )}
            <TextInput
              label="Назва"
              required
              maxLength={200}
              value={fields.name}
              error={errors.name || undefined}
              onChange={(event) => set('name', event.currentTarget.value)}
              data-autofocus={!focusFilters || undefined}
            />
            <TextInput
              label="Адреса"
              placeholder="Автоматично з назви"
              maxLength={200}
              spellCheck={false}
              autoComplete="off"
              value={fields.slug}
              error={errors.slug || undefined}
              onChange={(event) => set('slug', event.currentTarget.value)}
            />
            <TextInput
              label="Група імпорту"
              maxLength={100}
              value={fields.navkoloRef}
              error={errors.navkoloRef || undefined}
              onChange={(event) => set('navkoloRef', event.currentTarget.value)}
            />
            <SimpleGrid cols={2} spacing="sm">
              <NumberInput label="Порядок показу" allowDecimal={false} value={fields.sortOrder} onChange={(value) => set('sortOrder', value)} />
              <Switch label="Показувати на сайті" checked={fields.isVisible} onChange={(event) => set('isVisible', event.currentTarget.checked)} />
            </SimpleGrid>
          </Stack>
        </section>
        <section className="catalog-card" aria-labelledby="category-filter-title"
          tabIndex={focusFilters ? -1 : undefined} data-autofocus={focusFilters || undefined}>
          <CatalogSectionTitle id="category-filter-title" icon={IconAdjustmentsHorizontal}>Фільтри на сайті</CatalogSectionTitle>
          {attributes ? (
            <MultiSelect
              label="Фільтри категорії"
              maxDropdownHeight={176}
              placeholder={fields.filterAttributes.length ? undefined : fields.parentId ? 'Як у батьківської категорії' : 'Оберіть характеристики'}
              data={filterOptions}
              value={fields.filterAttributes}
              maxValues={MAX_CATEGORY_FILTERS}
              searchable
              clearable
              hidePickedOptions
              filter={attrFilter}
              nothingFoundMessage="Немає в довіднику характеристик"
              comboboxProps={{ withinPortal: true }}
              error={errors.filterAttributes || (unknownFilters.length ? `Немає в довіднику: ${unknownFilters.join(', ')}. Додайте їх у «Характеристики» або приберіть.` : undefined)}
              onChange={(value) => set('filterAttributes', value)}
            />
          ) : (
            <TagsInput
              label="Характеристики для фільтрів, через кому"
              maxDropdownHeight={176}
              placeholder={fields.parentId ? 'Як у батьківської категорії' : 'Додайте характеристику'}
              data={(names.data ?? []).map((entry) => entry.name)}
              value={fields.filterAttributes}
              maxTags={MAX_CATEGORY_FILTERS}
              splitChars={[',']}
              acceptValueOnBlur
              clearable
              error={errors.filterAttributes || undefined}
              onChange={(value) => set('filterAttributes', value)}
            />
          )}
        </section>
      </div>
      <div className="category-editor-column">
        <section className="catalog-card" aria-labelledby="category-content-title">
          <CatalogSectionTitle id="category-content-title" icon={IconPhoto}>Вигляд на сайті</CatalogSectionTitle>
          <Stack gap="xs">
            <ImageUploadField
              shape="square"
              label="Зображення категорії"
              fallback={<CategoryGlyph icon={categoryIcon(fields.name, Boolean(fields.parentId) || !isTop)} size={26} />}
              value={fields.imageUrl}
              alt={fields.name}
              description="Для дерева категорій і плитки на сайті. JPEG, PNG або WebP."
              error={errors.imageUrl || undefined}
              onChange={(url) => set('imageUrl', url)}
            />
            <Textarea
              label="Опис категорії"
              description={`Опис з’явиться під списком товарів на першій сторінці категорії. Кожен рядок утворює окремий абзац. HTML не підтримується. ${fields.description.length} / ${MAX_DESCRIPTION} символів.`}
              autosize
              minRows={3}
              maxRows={10}
              maxLength={MAX_DESCRIPTION}
              value={fields.description}
              error={errors.description || undefined}
              onChange={(event) => set('description', event.currentTarget.value)}
            />
          </Stack>
        </section>
        <section className="catalog-card" aria-labelledby="category-seo-title">
          <CatalogSectionTitle id="category-seo-title" icon={IconSearch}>SEO</CatalogSectionTitle>
          <SeoSnippetFields
            path={`/catalog/${fields.slug}`}
            seoTitle={fields.seoTitle}
            seoDescription={fields.seoDescription}
            fallbackTitle={fields.name}
            fallbackDescription={fields.description.replace(/\s+/g, ' ').trim()}
            errors={{ seoTitle: errors.seoTitle || undefined, seoDescription: errors.seoDescription || undefined }}
            onChange={(field, value) => set(field, value)}
          />
        </section>
      </div>
      {shownError ? (
        <Alert color="red" variant="light" icon={<IconAlertCircle size={18} />} role="alert">
          {shownError}
        </Alert>
      ) : null}
    </form>
  )
}
