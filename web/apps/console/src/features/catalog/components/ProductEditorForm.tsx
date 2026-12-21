import { siteUrl } from '@/shared/lib/siteUrl'
import { CatalogSectionTitle } from './CatalogSectionTitle'
import { SeoSnippetFields } from '@/shared/ui/site/SeoSnippetFields'
import { htmlToSnippetText } from '@/shared/ui/site/seoSnippetText'
import { ActionIcon, Alert, Badge, Button, Group, Loader, Modal, NumberInput, Select, SimpleGrid, Skeleton, Stack, Switch, Text, TextInput } from '@mantine/core'
import { IconAlertCircle, IconBuildingStore, IconAlignLeft, IconSearch, IconBarcode, IconChartHistogram, IconExternalLink, IconPencil, IconPlus, IconPrinter, IconSparkles, IconTruckDelivery } from '@tabler/icons-react'
import { lazy, memo, Suspense, useCallback, useMemo, useState, type ReactNode, type FormEvent } from 'react'
import { Link, useLocation } from 'react-router-dom'
import { isBarcodeAttribute } from '@polivalko/shared/lib/gtin'
import { ukCompare } from '@polivalko/shared/lib/searchEngine'
import { usePermissions } from '@/features/auth'
import { read as readAccounting, save as saveAccounting, useRegister, type Page, type Partner } from '@/shared/api/accounting'
import { generateInternalEan13, renderBarcodeSvg } from '@/shared/lib/barcodes'
import { createSmartOptionsFilter, serverPassthroughFilter, smartOptionsFilter, useAsyncSelectSearch } from '@/shared/lib/smartSelect'
import { useReportDirty } from '@/shared/lib/useReportDirty'
import { withCsrf } from '@/shared/api/csrf'
import { fieldErrors, NETWORK_ERROR, problemMessage } from '@/shared/api/problem'
import { PermissionKeys } from '@/shared/auth/permissionKeys'
import { LeaveGuard } from '@/shared/ui/LeaveGuard'
import { ProductCode } from '@/shared/ui/ProductCode'
import { notifyError, notifySuccess } from '@/shared/ui/notify'
import {
  PRODUCT_AVAILABILITY_MODE_OPTIONS,
  setProductAvailabilityMode,
  updateProduct,
  type Product,
  type ProductAvailabilityMode,
  type UpdateProductRequest,
} from '../api/catalogApi'
import type { Brand, ProductLabel } from '../api/dictionariesApi'
import type { CategoryOption } from '../lib/categoryTree'
import { PRODUCT_DELIVERY_OPTIONS } from '../api/catalogApi'
import { attributeRows, newAttributeRow, type AttributeRow } from '../lib/attributeRows'
import { cleanProductName } from '@/shared/lib/cleanProductName'
import { ProductEditorAttributes } from './ProductEditorAttributes'
import { ProductEditorLabels } from './ProductEditorLabels'
import { ProductComplementsField } from './ProductComplementsField'

const RichTextField = lazy(() =>
  import('@/shared/ui/RichTextField').then((m) => ({ default: m.RichTextField })),
)
const LabelPrintModal = lazy(() =>
  import('@/shared/ui/LabelPrintModal').then((m) => ({ default: m.LabelPrintModal })),
)

type Fields = {
  displayName: string
  slug: string
  categoryId: string
  brand: string
  isVisible: boolean
  deliveryRestriction: string
  seoTitle: string
  seoDescription: string
}

type ProductEditorFormProps = {
  gallery: ReactNode
  formId: string
  product: Product
  categories: CategoryOption[]
  categoryMeta?: ReadonlyMap<string, string | readonly string[]>
  brands: Brand[] | null
  labels: ProductLabel[] | null
  disabled: boolean
  readOnly: boolean
  onBusy: (busy: boolean) => void
  onDirty: (dirty: boolean) => void
  onSaved: (product: Product) => void
}

function dictionaryBrand(brand: string | null, brands: Brand[] | null): string {
  const value = brand?.trim() ?? ''
  const match = value ? brands?.find((entry) => entry.name.toLowerCase() === value.toLowerCase()) : undefined
  return match?.name ?? value
}

type AccountingFields = NonNullable<UpdateProductRequest['accounting']>['value']
const accountingInputs = [
  ['sku', 'Артикул', 100], ['name', 'Назва в обліку', 500], ['groupRef', 'Група обліку', 100],
  ['variantGroup', 'Група варіантів', 100], ['variantLabel', 'Назва варіанта', 100],
] as const

function accountingFields(product: Product): AccountingFields {
  const { sku, name, groupRef, variantGroup, variantLabel } = product.navkolo
  return { sku, name, groupRef: groupRef ?? null, variantGroup: variantGroup ?? null, variantLabel: variantLabel ?? null }
}

function initialFields(product: Product, brands: Brand[] | null): Fields {
  return {
    displayName: product.displayName ?? '',
    slug: product.slug,
    categoryId: product.categoryId,
    brand: dictionaryBrand(product.brand, brands),
    isVisible: product.isVisible,
    deliveryRestriction: product.deliveryRestriction ?? 'standard',
    seoTitle: product.seoTitle ?? '',
    seoDescription: product.seoDescription ?? '',
  }
}

const orNull = (value: string) => value.trim() || null

function initialLabelIds(product: Product): string[] {
  return [...product.labelIds]
}

function filledAttributes(attributes: AttributeRow[]) {
  return attributes.filter((a) => a.name.trim() || a.value.trim()).map(({ name, value }) => ({ name, value }))
}

export function ProductEditorForm({ gallery, formId, product, categories, categoryMeta, brands, labels, readOnly, disabled, onBusy, onDirty, onSaved }: ProductEditorFormProps) {
  const { can } = usePermissions()
  const [start] = useState(() => ({
    product,
    accounting: accountingFields(product),
    fields: initialFields(product, brands),
    description: product.descriptionHtml ?? '',
    attributes: attributeRows(product.attributes),
    labelIds: initialLabelIds(product),
  }))
  const [fields, setFields] = useState<Fields>(start.fields)
  const [account, setAccount] = useState(() => ({ ...start.accounting, name: cleanProductName(start.accounting.name) }))
  const accountChanged = accountingInputs.some(([key]) => account[key] !== (key === 'name' ? cleanProductName(start.accounting.name) : start.accounting[key]))
  const [description, setDescription] = useState(start.description)
  const [attributes, setAttributes] = useState<AttributeRow[]>(start.attributes)
  const [labelIds, setLabelIds] = useState<string[]>(start.labelIds)
  const [complements, setComplements] = useState(start.product.complements ?? [])
  const complementIds = complements.map((item) => item.id)
  const initialComplementIds = (start.product.complements ?? []).map((item) => item.id)
  const complementsChanged = complementIds.join() !== initialComplementIds.join()
  const [alternatives, setAlternatives] = useState(start.product.alternatives ?? [])
  const alternativeIds = alternatives.map((item) => item.id)
  const initialAlternativeIds = (start.product.alternatives ?? []).map((item) => item.id)
  const alternativesChanged = alternativeIds.join() !== initialAlternativeIds.join()
  const [errors, setErrors] = useState<Record<string, string>>({})
  const [formError, setFormError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const [modeBusy, setModeBusy] = useState(false)
  const [availabilityMode, setAvailabilityMode] = useState<ProductAvailabilityMode>(
    (product.availabilityMode === 'warehouse_only'
      || product.availabilityMode === 'force_in_stock'
      || product.availabilityMode === 'force_out_of_stock')
      ? product.availabilityMode
      : 'auto',
  )
  const [labelsOpen, setLabelsOpen] = useState(false)
  const descriptionSnippet = useMemo(() => htmlToSnippetText(description), [description])
  const attributesChanged = useMemo(() => (
    attributes !== start.attributes
    && JSON.stringify(filledAttributes(attributes)) !== JSON.stringify(filledAttributes(start.attributes))
  ), [attributes, start.attributes])
  const dirty = !readOnly && (
    accountChanged
    || complementsChanged
    || alternativesChanged
    || description !== start.description
    || attributesChanged
    || (fields !== start.fields && JSON.stringify(fields) !== JSON.stringify(start.fields))
    || (labelIds !== start.labelIds && JSON.stringify(labelIds) !== JSON.stringify(start.labelIds))
  )
  useReportDirty(dirty, onDirty)

  async function handleAvailabilityModeChange(nextMode: ProductAvailabilityMode) {
    if (readOnly || disabled || busy || modeBusy || nextMode === availabilityMode) return
    const previous = availabilityMode
    setAvailabilityMode(nextMode)
    setModeBusy(true)
    try {
      const res = await withCsrf((headers) => setProductAvailabilityMode(headers, product.id, nextMode))
      if (res.response.ok && res.data) {
        notifySuccess('Режим наявності на сайті оновлено.')
        if (!dirty) {
          onSaved(res.data)
        }
      } else {
        setAvailabilityMode(previous)
        notifyError(problemMessage(res.error, 'Не вдалося змінити режим наявності.'))
      }
    } catch {
      setAvailabilityMode(previous)
      notifyError(NETWORK_ERROR)
    } finally {
      setModeBusy(false)
    }
  }

  const barcodeRow = attributes.find((a) => isBarcodeAttribute(a.name))
  const currentBarcode = barcodeRow?.value.trim() ?? ''
  const unitRow = attributes.find((a) => ['одиниця виміру', 'од. виміру', 'unit'].includes(a.name.trim().toLowerCase()))
  const currentUnit = unitRow?.value.trim() || 'шт'
  const barcodeCode = currentBarcode || account.sku.trim()
  const barcodeSvg = useMemo(
    () => (barcodeCode ? renderBarcodeSvg(barcodeCode, { height: 42, showText: true }) : ''),
    [barcodeCode],
  )

  function handleGenerateBarcode() {
    const generated = generateInternalEan13(account.sku)
    setAttributes((list) => {
      const idx = list.findIndex((a) => isBarcodeAttribute(a.name))
      if (idx >= 0) {
        return list.map((item, i) => (i === idx ? { ...item, value: generated } : item))
      }
      return [...list, { ...newAttributeRow(), name: 'Штрихкод', value: generated }]
    })
    notifySuccess(`Згенеровано внутрішній EAN-13: ${generated}. Натисніть «Зберегти», щоб зафіксувати.`)
  }

  const categoryData = categories.some((option) => option.value === product.categoryId)
    ? categories
    : [{ value: product.categoryId, label: 'Поточна категорія' }, ...categories]
  const categoryFilter = useMemo(
    () => (categoryMeta ? createSmartOptionsFilter(categoryMeta) : smartOptionsFilter),
    [categoryMeta],
  )
  const brandData = useMemo(() => {
    const names = [...(brands ?? [])].sort((a, b) => ukCompare(a.name, b.name)).map((brand) => ({ value: brand.name, label: brand.name }))
    const current = fields.brand.trim()
    return current && !names.some((option) => option.value === current) ? [{ value: current, label: `${current} (немає в довіднику)` }, ...names] : names
  }, [brands, fields.brand])

  function set<K extends keyof Fields>(name: K, value: Fields[K]) {
    setFields((current) => ({ ...current, [name]: value }))
  }

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (readOnly || busy || disabled) return
    const form = event.currentTarget
    setBusy(true)
    onBusy(true)
    setFormError(null)
    try {
      const initial = start.product
      const body = {
        expectedStorefront: {
          displayName: initial.displayName, slug: initial.slug, categoryId: initial.categoryId,
          brand: initial.brand, descriptionHtml: initial.descriptionHtml, isVisible: initial.isVisible,
          seoTitle: initial.seoTitle, seoDescription: initial.seoDescription,
          attributes: initial.attributes, labelIds: initial.labelIds,
          complementIds: initialComplementIds,
          alternativeIds: initialAlternativeIds,
          availabilityMode,
          deliveryRestriction: initial.deliveryRestriction ?? 'standard',
        },
        accounting: accountChanged ? { expected: start.accounting, value: account } : undefined,
        displayName: orNull(fields.displayName),
        slug: orNull(fields.slug),
        categoryId: orNull(fields.categoryId),
        brand: fields.brand === start.fields.brand ? initial.brand : orNull(fields.brand),
        descriptionHtml: orNull(description),
        isVisible: fields.isVisible,
        deliveryRestriction: fields.deliveryRestriction,
        availabilityMode,
        seoTitle: orNull(fields.seoTitle),
        seoDescription: orNull(fields.seoDescription),
        attributes: filledAttributes(attributes),
        labelIds: labels === null ? undefined : labelIds,
        complementIds: complementsChanged ? complementIds : undefined,
        alternativeIds: alternativesChanged ? alternativeIds : undefined,
      }
      const result = await withCsrf((headers) => updateProduct(headers, product.id, body))
      if (result.data) {
        setErrors({})
        notifySuccess('Товар збережено. Вітрина оновиться протягом хвилини.')
        setBusy(false)
        onBusy(false)
        onSaved(result.data)
        return
      }
      const message = problemMessage(result.error, 'Товар не збережено.')
      setErrors(fieldErrors(result.error))
      setFormError(message)
      notifyError(message)
      requestAnimationFrame(() => {
        const invalid = Array.from(form.elements).find(element => element.matches('[aria-invalid="true"]'))
        const target = invalid ?? form.querySelector('[role="alert"]')
        target?.scrollIntoView({ block: 'center', behavior: 'smooth' })
      })
    } catch {
      setFormError(NETWORK_ERROR)
      notifyError(NETWORK_ERROR)
    }
    setBusy(false)
    onBusy(false)
  }

  return (
    <div className="product-editor-columns">
      <form id={formId} noValidate onSubmit={submit} aria-label="Редагування товару">
        <fieldset className="catalog-fieldset" disabled={readOnly || disabled || busy}>
          {formError ? (
            <Alert color="red" variant="light" icon={<IconAlertCircle size={18} />} role="alert">
              {formError}
            </Alert>
          ) : null}

          <section className="catalog-card" aria-labelledby="main-title">
            <CatalogSectionTitle id="main-title" icon={IconBuildingStore}>Вітрина</CatalogSectionTitle>
            <SimpleGrid cols={{ base: 1, sm: 2 }} spacing="sm" verticalSpacing="xs">
              <TextInput
                label="Назва на вітрині"
                value={fields.displayName}
                placeholder={cleanProductName(product.navkolo.name)}
                maxLength={500}
                error={errors.displayName}
                onChange={(event) => set('displayName', event.currentTarget.value)}
              />
              <TextInput
                label="Адреса сторінки"
                value={fields.slug}
                maxLength={300}
                spellCheck={false}
                autoComplete="off"
                error={errors.slug}
                onChange={(event) => set('slug', event.currentTarget.value)}
              />
              <Select
                label="Категорія на сайті"
                data={categoryData}
                value={fields.categoryId}
                allowDeselect={false}
                searchable
                filter={categoryFilter}
                nothingFoundMessage="Нічого не знайдено"
                error={errors.categoryId}
                onChange={(value) => set('categoryId', value ?? product.categoryId)}
              />
              {brands === null ? (
                <TextInput label="Бренд" value={fields.brand} maxLength={200} error={errors.brand} onChange={(event) => set('brand', event.currentTarget.value)} />
              ) : (
                <Select
                  label="Бренд"
                  placeholder="Без бренду"
                  data={brandData}
                  value={fields.brand.trim() || null}
                  searchable
                  clearable
                  filter={smartOptionsFilter}
                  nothingFoundMessage="Немає в довіднику брендів"
                  error={errors.brand}
                  onChange={(value) => set('brand', value ?? '')}
                />
              )}
            </SimpleGrid>
            <SimpleGrid cols={{ base: 1, sm: 2 }} spacing="sm" verticalSpacing="xs" mt="xs">
              <Switch
                mt={6}
                label="Показувати на сайті"
                checked={fields.isVisible}
                onChange={(event) => set('isVisible', event.currentTarget.checked)}
              />
              <Select
                label="Режим наявності на сайті"
                allowDeselect={false}
                data={PRODUCT_AVAILABILITY_MODE_OPTIONS}
                value={availabilityMode}
                disabled={readOnly || disabled || busy || modeBusy}
                error={errors.availabilityMode}
                onChange={(val) => {
                  if (val) void handleAvailabilityModeChange(val as ProductAvailabilityMode)
                }}
              />
            </SimpleGrid>
            <Select
              mt="xs"
              label="Доставка товару"
              allowDeselect={false}
              data={PRODUCT_DELIVERY_OPTIONS}
              value={fields.deliveryRestriction}
              disabled={readOnly || disabled || busy || modeBusy}
              error={errors.deliveryRestriction}
              onChange={(value) => { if (value) set('deliveryRestriction', value) }}
            />
            <ProductComplementsField
              kind="complements"
              exclude={[product.id, ...alternativeIds]}
              value={complements}
              onChange={setComplements}
              disabled={readOnly || disabled || busy || modeBusy}
              error={errors.complementIds}
            />
            <ProductComplementsField
              kind="alternatives"
              exclude={[product.id, ...complementIds]}
              value={alternatives}
              onChange={setAlternatives}
              disabled={readOnly || disabled || busy || modeBusy}
              error={errors.alternativeIds}
            />
          </section>

          <section className="catalog-card" aria-labelledby="description-title">
            <CatalogSectionTitle id="description-title" icon={IconAlignLeft}>Опис</CatalogSectionTitle>
            <Suspense fallback={<Skeleton height={220} radius="sm" />}>
              <RichTextField
                label="Опис товару"
                value={description}
                error={errors.descriptionHtml}
                hint="Абзаци, списки й підзаголовки так і з’являться на сторінці товару."
                onChange={setDescription}
              />
            </Suspense>
          </section>

          <ProductEditorAttributes attributes={attributes} setAttributes={setAttributes} categoryId={fields.categoryId} readOnly={readOnly} error={errors.attributes} />

          <section className="catalog-card" aria-labelledby="seo-title">
            <CatalogSectionTitle id="seo-title" icon={IconSearch}>SEO</CatalogSectionTitle>
            <SeoSnippetFields
              path={`/product/${fields.slug || product.slug}`}
              seoTitle={fields.seoTitle}
              seoDescription={fields.seoDescription}
              fallbackTitle={fields.displayName || account.name}
              fallbackDescription={descriptionSnippet}
              errors={{ seoTitle: errors.seoTitle, seoDescription: errors.seoDescription }}
              onChange={(field, value) => set(field, value)}
            />
          </section>

        </fieldset>
        <LeaveGuard when={dirty} message="Зміни в товарі не збережено. Піти зі сторінки без збереження?" />
      </form>
      <aside className="product-editor-side">
        {gallery}
        <fieldset className="catalog-fieldset" disabled={readOnly || disabled || busy}>
          <section className="catalog-card" aria-labelledby="accounting-title">
            <CatalogSectionTitle id="accounting-title" icon={IconBarcode}>
              Облікові дані <ProductCode id={product.id} />
            </CatalogSectionTitle>
            <div className="product-account-fields">
              {accountingInputs.map(([key, label, limit]) => (
                <TextInput key={key} form={formId} label={label} maxLength={limit} value={account[key] ?? ''}
                  className={key === 'sku' ? 'product-sku' : undefined}
                  error={errors[key]} onChange={event => {
                    const value = event.currentTarget.value
                    setAccount(current => ({ ...current, [key]: key === 'sku' || key === 'name' ? value : value || null }))
                  }} />
              ))}
            </div>
          </section>
          <section className="catalog-card" aria-labelledby="barcode-card-title">
            <CatalogSectionTitle id="barcode-card-title" icon={IconBarcode}>Штрихкод та етикетки</CatalogSectionTitle>
            {barcodeSvg ? (
              <div
                style={{
                  background: 'white',
                  border: '1px solid var(--app-line)',
                  borderRadius: 10,
                  padding: '8px 10px',
                  height: 76,
                  marginBottom: 8,
                }}
                dangerouslySetInnerHTML={{ __html: barcodeSvg }}
              />
            ) : (
              <Text size="xs" c="dimmed" mb="xs">
                Штрихкод ще не задано — згенеруйте внутрішній EAN-13 або впишіть заводський у характеристиках.
              </Text>
            )}
            <Text size="xs" c="dimmed" mb="xs">
              {currentBarcode ? `Штрихкод: ${currentBarcode}` : `Зараз для друку береться артикул (${account.sku || '—'})`}
            </Text>
            <Group gap="xs" wrap="wrap">
              {!readOnly ? (
                <Button
                  type="button"
                  size="xs"
                  variant="default"
                  radius="xl"
                  leftSection={<IconSparkles size={14} />}
                  onClick={handleGenerateBarcode}
                >
                  {currentBarcode ? 'Новий EAN-13' : 'Згенерувати EAN-13'}
                </Button>
              ) : null}
              <Button
                type="button"
                size="xs"
                variant="light"
                radius="xl"
                leftSection={<IconPrinter size={14} />}
                disabled={!barcodeCode}
                onClick={() => setLabelsOpen(true)}
              >
                Друк цінників
              </Button>
            </Group>
          </section>
          <ProductEditorLabels product={product} labels={labels} value={labelIds} onChange={setLabelIds} error={errors.labelIds} />
        </fieldset>
        {labelsOpen ? (
          <Suspense fallback={null}>
            <LabelPrintModal
              opened
              title={`Цінники · ${fields.displayName.trim() || account.name}`}
              items={[
                {
                  id: product.id,
                  name: fields.displayName.trim() || cleanProductName(account.name),
                  sku: account.sku,
                  barcode: currentBarcode || null,
                  price: Number.isFinite(Number(String(product.navkolo.price.value).replace(',', '.')))
                    ? Number(String(product.navkolo.price.value).replace(',', '.'))
                    : null,
                  oldPrice:
                    product.navkolo.oldPrice && Number.isFinite(Number(String(product.navkolo.oldPrice.value).replace(',', '.')))
                      ? Number(String(product.navkolo.oldPrice.value).replace(',', '.'))
                      : null,
                  unit: currentUnit,
                  quantity: 1,
                },
              ]}
              onClose={() => setLabelsOpen(false)}
            />
          </Suspense>
        ) : null}
        <ProductSupplierStockCard
          productId={product.id}
          unit={currentUnit}
          enabled={can(PermissionKeys.Analytics.ViewProducts)}
          canEdit={can(PermissionKeys.Accounting.Edit) && !product.isArchived}
        />
        <div className="product-related-links">
          {can(PermissionKeys.Analytics.ViewProducts) && (
            <Button component={Link} to={'/analytics/products?source=dntrade&product=' + product.id}
              variant="default" radius="xl" size="xs" leftSection={<IconChartHistogram size={15} />}>
              Аналітика товару
            </Button>
          )}
          <Button component="a" href={siteUrl('/product/' + product.slug)} target="_blank" rel="noopener"
            variant="default" radius="xl" size="xs" leftSection={<IconExternalLink size={15} />}>
            Відкрити на сайті
          </Button>
        </div>
      </aside>
    </div>
  )
}

type ProductSupplierOfferItem = {
  offerId: string
  partnerId: string
  partnerTitle: string
  supplierSku: string | null
  purchasePrice: number
  stockQuantity: number
  leadTimeDays: number | null
  updatedAt: string
  shopEnabled?: boolean
  isStale?: boolean
  isDisabled?: boolean
}

type ProductSupplierStockItem = {
  productId: string
  totalSupplierStock: number
  offers: ProductSupplierOfferItem[]
}

const supplierQtyFmt = new Intl.NumberFormat('uk-UA', { maximumFractionDigits: 3 })
const supplierPriceFmt = new Intl.NumberFormat('uk-UA', { minimumFractionDigits: 2, maximumFractionDigits: 2 })

const ProductSupplierStockCard = memo(function ProductSupplierStockCard({
  productId,
  unit,
  enabled,
  canEdit,
}: {
  productId: string
  unit: string
  enabled: boolean
  canEdit: boolean
}) {
  const { can } = usePermissions()
  const canViewAccounting = can(PermissionKeys.Analytics.ViewProducts)
  const location = useLocation()
  const query = useRegister<ProductSupplierStockItem[]>(`products/supplier-stock?ids=${productId}`, enabled)
  const [editingOffer, setEditingOffer] = useState<ProductSupplierOfferItem | 'new' | null>(null)
  if (!enabled) return null
  const item = query.data?.[0]
  return (
    <section className="catalog-card" aria-labelledby="supplier-stock-title">
      <Group justify="space-between" align="center" mb={6} gap="xs" wrap="wrap">
        <CatalogSectionTitle id="supplier-stock-title" icon={IconTruckDelivery}>У постачальників</CatalogSectionTitle>
        <Group gap={6} align="center">
          {item && item.totalSupplierStock > 0 && (
            <Badge size="sm" color="teal" variant="light">
              +{supplierQtyFmt.format(item.totalSupplierStock)} {unit}
            </Badge>
          )}
          {canEdit && (
            <Button
              type="button"
              size="compact-xs"
              variant="default"
              radius="xl"
              leftSection={<IconPlus size={12} />}
              onClick={() => setEditingOffer('new')}
            >
              Пропозиція
            </Button>
          )}
        </Group>
      </Group>
      {!item || item.offers.length === 0 ? (
        <Text size="xs" c="dimmed">
          У прайсах постачальників поки немає залишків.{' '}
          {canEdit ? (
            <>Натисніть «Пропозиція» або імпортуйте прайс у «Контрагенти → Постачальники».</>
          ) : (
            <>Перегляньте «Контрагенти → Постачальники».</>
          )}
        </Text>
      ) : (
        <Stack gap={6}>
          {item.offers.map((offer) => (
            <Group
              key={offer.offerId}
              justify="space-between"
              align="center"
              wrap="nowrap"
              gap="xs"
              style={offer.isDisabled ? { opacity: 0.6 } : undefined}
            >
              <div style={{ minWidth: 0, flex: 1 }}>
                <Group gap={6} align="center" wrap="nowrap">
                  {canViewAccounting ? (
                    <Link
                      to={`/finance/partners/${offer.partnerId}?section=offers`}
                      state={{ documentBackground: location }}
                      style={{ fontSize: 13, fontWeight: 500, overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' }}
                    >
                      {offer.partnerTitle}
                    </Link>
                  ) : (
                    <span style={{ fontSize: 13, fontWeight: 500, overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' }}>
                      {offer.partnerTitle}
                    </span>
                  )}
                  {offer.shopEnabled && !offer.isDisabled && !offer.isStale && (
                    <Badge size="xs" variant="light" color="teal">На сайті</Badge>
                  )}
                  {offer.isStale && !offer.isDisabled && (
                    <Badge size="xs" variant="light" color="orange">Застарів</Badge>
                  )}
                  {offer.isDisabled && (
                    <Badge size="xs" variant="light" color="gray">Вимкнено</Badge>
                  )}
                </Group>
                <Text size="xs" c="dimmed">
                  Закупівля: {supplierPriceFmt.format(offer.purchasePrice)} ₴
                  {offer.leadTimeDays != null ? ` · ${offer.leadTimeDays} дн.` : ''}
                </Text>
              </div>
              <Group gap={4} wrap="nowrap">
                <Badge size="sm" variant="light" color={!offer.isDisabled && offer.stockQuantity > 0 ? 'teal' : 'gray'}>
                  {supplierQtyFmt.format(offer.stockQuantity)} {unit}
                </Badge>
                {canEdit && (
                  <ActionIcon
                    type="button"
                    size="sm"
                    variant="subtle"
                    aria-label={`Редагувати пропозицію ${offer.partnerTitle}`}
                    onClick={() => setEditingOffer(offer)}
                  >
                    <IconPencil size={13} />
                  </ActionIcon>
                )}
              </Group>
            </Group>
          ))}
        </Stack>
      )}
      {editingOffer !== null && (
        <QuickProductSupplierOfferModal
          productId={productId}
          unit={unit}
          initial={editingOffer === 'new' ? null : editingOffer}
          onClose={() => setEditingOffer(null)}
          onSaved={() => {
            setEditingOffer(null)
            query.reload()
          }}
        />
      )}
    </section>
  )
})

function QuickProductSupplierOfferModal({
  productId,
  unit,
  initial,
  onClose,
  onSaved,
}: {
  productId: string
  unit: string
  initial: ProductSupplierOfferItem | null
  onClose: () => void
  onSaved: () => void
}) {
  const [partnerId, setPartnerId] = useState<string | null>(initial?.partnerId ?? null)
  const [selectedPartner, setSelectedPartner] = useState<{ id: string; title: string } | null>(
    initial ? { id: initial.partnerId, title: initial.partnerTitle } : null,
  )
  const [purchasePrice, setPurchasePrice] = useState<number | string>(initial?.purchasePrice ?? 0)
  const [stockQuantity, setStockQuantity] = useState<number | string>(initial?.stockQuantity ?? 1)
  const [supplierSku, setSupplierSku] = useState(initial?.supplierSku ?? '')
  const [leadTimeDays, setLeadTimeDays] = useState<number | string>(initial?.leadTimeDays ?? '')
  const [isDisabled, setIsDisabled] = useState(Boolean(initial?.isDisabled))
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')

  const searchPartners = useCallback(async (q: string, signal: AbortSignal) => {
    const qs = new URLSearchParams({ role: 'supplier', pageSize: '50' })
    if (q) qs.set('q', q)
    const res = await readAccounting<Page<Partner>>(`partners?${qs.toString()}`, { signal })
    if (!res.response.ok || !res.data) {
      throw new Error(problemMessage(res.error, 'Не вдалося завантажити постачальників.'))
    }
    return res.data.items.map((p) => ({ id: p.id, title: p.title }))
  }, [])

  const partnerSearch = useAsyncSelectSearch({
    search: searchPartners,
    enabled: !initial,
    fetchWhenEmpty: true,
    debounceMs: 200,
  })

  const partnerOptions = useMemo(() => {
    const map = new Map<string, string>()
    if (selectedPartner) map.set(selectedPartner.id, selectedPartner.title)
    for (const p of partnerSearch.items) map.set(p.id, p.title)
    return Array.from(map, ([value, label]) => ({ value, label }))
  }, [partnerSearch.items, selectedPartner])

  async function submit(e: FormEvent) {
    e.preventDefault()
    if (!partnerId) {
      setError('Оберіть постачальника.')
      return
    }
    const priceNum = typeof purchasePrice === 'number' ? purchasePrice : Number(purchasePrice)
    const stockNum = typeof stockQuantity === 'number' ? stockQuantity : Number(stockQuantity)
    if (!Number.isFinite(priceNum) || priceNum < 0) {
      setError('Вкажіть коректну закупівельну ціну.')
      return
    }
    if (!Number.isFinite(stockNum) || stockNum < 0) {
      setError('Вкажіть коректний залишок у постачальника.')
      return
    }
    const leadNum = leadTimeDays === '' ? null : Number(leadTimeDays)
    setBusy(true)
    setError('')
    try {
      const res = await saveAccounting(
        `partners/${partnerId}/offers`,
        {
          productId,
          purchasePrice: Math.round(priceNum * 100) / 100,
          stockQuantity: Math.round(stockNum * 1000) / 1000,
          supplierSku: supplierSku.trim() || null,
          leadTimeDays: leadNum != null && Number.isFinite(leadNum) && leadNum > 0 ? Math.round(leadNum) : null,
          isDisabled,
        },
        'PUT',
      )
      if (!res.response.ok) {
        setError(problemMessage(res.error, 'Не вдалося зберегти пропозицію постачальника.'))
        return
      }
      notifySuccess(initial ? 'Пропозицію постачальника оновлено.' : 'Пропозицію постачальника додано.')
      onSaved()
    } catch {
      setError(NETWORK_ERROR)
    } finally {
      setBusy(false)
    }
  }

  return (
    <Modal
      opened
      onClose={busy ? () => {} : onClose}
      title={initial ? `Пропозиція · ${initial.partnerTitle}` : 'Додати пропозицію постачальника'}
      size="sm"
    >
      <form onSubmit={submit}>
        <Stack gap="sm">
          {!initial && (
            <Select
              label="Постачальник"
              placeholder="Пошук постачальника…"
              searchable
              filter={serverPassthroughFilter}
              value={partnerId}
              searchValue={partnerSearch.query}
              onSearchChange={partnerSearch.onSearchChange}
              data={partnerOptions}
              rightSection={partnerSearch.loading ? <Loader size={14} /> : undefined}
              error={partnerSearch.error || undefined}
              onChange={(value, option) => {
                setPartnerId(value)
                if (value && option) {
                  setSelectedPartner({ id: value, title: option.label })
                  partnerSearch.suppressNextLabelSearch(option.label)
                } else {
                  setSelectedPartner(null)
                }
              }}
              nothingFoundMessage={partnerSearch.loading ? 'Пошук…' : 'Постачальників не знайдено'}
              required
            />
          )}
          <Group grow>
            <NumberInput
              label="Закупівельна ціна, ₴"
              min={0}
              decimalScale={2}
              value={purchasePrice}
              onChange={setPurchasePrice}
              required
            />
            <NumberInput
              label={`Залишок (${unit})`}
              min={0}
              decimalScale={3}
              value={stockQuantity}
              onChange={setStockQuantity}
              required
            />
          </Group>
          <Group grow>
            <TextInput
              label="Код у постачальника"
              maxLength={120}
              value={supplierSku}
              onChange={(e) => setSupplierSku(e.currentTarget.value)}
            />
            <NumberInput
              label="Термін (днів)"
              min={1}
              max={365}
              allowDecimal={false}
              value={leadTimeDays}
              onChange={setLeadTimeDays}
            />
          </Group>
          <Switch
            label="Враховувати позицію на сайті та під час дозакупівлі"
            checked={!isDisabled}
            onChange={(e) => setIsDisabled(!e.currentTarget.checked)}
          />
          {error && <Alert color="red">{error}</Alert>}
          <Group justify="flex-end">
            <Button variant="default" disabled={busy} onClick={onClose}>
              Скасувати
            </Button>
            <Button type="submit" loading={busy}>
              Зберегти
            </Button>
          </Group>
        </Stack>
      </form>
    </Modal>
  )
}
