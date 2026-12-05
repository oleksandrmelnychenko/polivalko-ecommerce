import { siteUrl } from '@/shared/lib/siteUrl'
import { CatalogSectionTitle } from './CatalogSectionTitle'
import { RichTextField } from '@/shared/ui/RichTextField'
import { SeoSnippetFields } from '@/shared/ui/site/SeoSnippetFields'
import { Alert, Badge, Button, Group, Select, SimpleGrid, Stack, Switch, Text, TextInput } from '@mantine/core'
import { IconAlertCircle, IconBuildingStore, IconAlignLeft, IconSearch, IconBarcode, IconChartHistogram, IconExternalLink, IconPrinter, IconSparkles, IconTruckDelivery } from '@tabler/icons-react'
import { useMemo, useState, type ReactNode, type FormEvent } from 'react'
import { Link } from 'react-router-dom'
import { isBarcodeAttribute } from '@polivalko/shared/lib/gtin'
import { usePermissions } from '@/features/auth'
import { useRegister } from '@/shared/api/accounting'
import { generateInternalEan13, renderBarcodeSvg } from '@/shared/lib/barcodes'
import { useReportDirty } from '@/shared/lib/useReportDirty'
import { withCsrf } from '@/shared/api/csrf'
import { fieldErrors, NETWORK_ERROR, problemMessage } from '@/shared/api/problem'
import { PermissionKeys } from '@/shared/auth/permissionKeys'
import { LabelPrintModal } from '@/shared/ui/LabelPrintModal'
import { LeaveGuard } from '@/shared/ui/LeaveGuard'
import { notifyError, notifySuccess } from '@/shared/ui/notify'
import { updateProduct, type Product, type UpdateProductRequest } from '../api/catalogApi'
import type { Brand, ProductLabel } from '../api/dictionariesApi'
import type { CategoryOption } from '../lib/categoryTree'
import { attributeRows, newAttributeRow, type AttributeRow } from '../lib/attributeRows'
import { cleanProductName } from '@/shared/lib/cleanProductName'
import { ProductEditorAttributes } from './ProductEditorAttributes'
import { ProductEditorLabels } from './ProductEditorLabels'

type Fields = {
  displayName: string
  slug: string
  categoryId: string
  brand: string
  isVisible: boolean
  seoTitle: string
  seoDescription: string
}

type ProductEditorFormProps = {
  gallery: ReactNode
  formId: string
  product: Product
  categories: CategoryOption[]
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

function editorSnapshot(fields: Fields, description: string, attributes: AttributeRow[], labelIds: string[]): string {
  return JSON.stringify({ fields, description, attributes: filledAttributes(attributes), labelIds })
}

export function ProductEditorForm({ gallery, formId, product, categories, brands, labels, readOnly, disabled, onBusy, onDirty, onSaved }: ProductEditorFormProps) {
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
  const [errors, setErrors] = useState<Record<string, string>>({})
  const [formError, setFormError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const [labelsOpen, setLabelsOpen] = useState(false)
  const pristine = useMemo(() => editorSnapshot(start.fields, start.description, start.attributes, start.labelIds), [start])
  const dirty = !readOnly && (accountChanged || editorSnapshot(fields, description, attributes, labelIds) !== pristine)
  useReportDirty(dirty, onDirty)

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
  const brandData = useMemo(() => {
    const names = [...(brands ?? [])].sort((a, b) => a.name.localeCompare(b.name, 'uk')).map((brand) => ({ value: brand.name, label: brand.name }))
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
        },
        accounting: accountChanged ? { expected: start.accounting, value: account } : undefined,
        displayName: orNull(fields.displayName),
        slug: orNull(fields.slug),
        categoryId: orNull(fields.categoryId),
        brand: fields.brand === start.fields.brand ? initial.brand : orNull(fields.brand),
        descriptionHtml: orNull(description),
        isVisible: fields.isVisible,
        seoTitle: orNull(fields.seoTitle),
        seoDescription: orNull(fields.seoDescription),
        attributes: filledAttributes(attributes),
        labelIds: labels === null ? undefined : labelIds,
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
                nothingFoundMessage="Нічого не знайдено"
                error={errors.categoryId}
                onChange={(value) => set('categoryId', value ?? product.categoryId)}
              />
              {brands === null ? (
                <TextInput label="Бренд" value={fields.brand} maxLength={200} error={errors.brand} onChange={(event) => set('brand', event.currentTarget.value)} />
              ) : (
                <Select
                  label="Бренд"
                  description={
                    <>
                      {can(PermissionKeys.Catalog.ManageBrands) ? (
                        <Link to="/catalog/brands" className="catalog-link">
                          Довідник брендів
                        </Link>
                      ) : null}
                    </>
                  }
                  inputWrapperOrder={['label', 'input', 'description', 'error']}
                  placeholder="Без бренду"
                  data={brandData}
                  value={fields.brand.trim() || null}
                  searchable
                  clearable
                  nothingFoundMessage="Немає в довіднику брендів"
                  error={errors.brand}
                  onChange={(value) => set('brand', value ?? '')}
                />
              )}
            </SimpleGrid>
            <Switch
              mt="xs"
              label="Показувати на сайті"
              checked={fields.isVisible}
              onChange={(event) => set('isVisible', event.currentTarget.checked)}
            />
          </section>

          <section className="catalog-card" aria-labelledby="description-title">
            <CatalogSectionTitle id="description-title" icon={IconAlignLeft}>Опис</CatalogSectionTitle>
            <RichTextField
              label="Опис товару"
              value={description}
              error={errors.descriptionHtml}
              hint="Абзаци, списки й підзаголовки так і з’являться на сторінці товару."
              onChange={setDescription}
            />
          </section>

          <ProductEditorAttributes attributes={attributes} setAttributes={setAttributes} categoryId={fields.categoryId} readOnly={readOnly} error={errors.attributes} />

          <section className="catalog-card" aria-labelledby="seo-title">
            <CatalogSectionTitle id="seo-title" icon={IconSearch}>SEO</CatalogSectionTitle>
            <SeoSnippetFields
              path={`/product/${fields.slug || product.slug}`}
              seoTitle={fields.seoTitle}
              seoDescription={fields.seoDescription}
              fallbackTitle={fields.displayName || account.name}
              fallbackDescription={plainText(description)}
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
            <CatalogSectionTitle id="accounting-title" icon={IconBarcode}>Облікові дані</CatalogSectionTitle>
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
        ) : null}
        <ProductSupplierStockCard productId={product.id} unit={currentUnit} enabled={can(PermissionKeys.Accounting.View)} />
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

function plainText(html: string): string {
  return html.replace(/<[^>]+>/g, ' ').replace(/&nbsp;/g, ' ').replace(/\s+/g, ' ').trim().slice(0, 160)
}

type ProductSupplierStockItem = {
  productId: string
  totalSupplierStock: number
  offers: Array<{
    offerId: string
    partnerId: string
    partnerTitle: string
    supplierSku: string | null
    purchasePrice: number
    stockQuantity: number
    leadTimeDays: number | null
    updatedAt: string
  }>
}

const supplierQtyFmt = new Intl.NumberFormat('uk-UA', { maximumFractionDigits: 3 })
const supplierPriceFmt = new Intl.NumberFormat('uk-UA', { minimumFractionDigits: 2, maximumFractionDigits: 2 })

function ProductSupplierStockCard({ productId, unit, enabled }: { productId: string; unit: string; enabled: boolean }) {
  const query = useRegister<ProductSupplierStockItem[]>(`products/supplier-stock?ids=${productId}`, enabled)
  if (!enabled) return null
  const item = query.data?.[0]
  return (
    <section className="catalog-card" aria-labelledby="supplier-stock-title">
      <Group justify="space-between" align="center" mb={6}>
        <CatalogSectionTitle id="supplier-stock-title" icon={IconTruckDelivery}>У постачальників</CatalogSectionTitle>
        {item && item.totalSupplierStock > 0 && (
          <Badge size="sm" color="teal" variant="light">
            +{supplierQtyFmt.format(item.totalSupplierStock)} {unit}
          </Badge>
        )}
      </Group>
      {!item || item.offers.length === 0 ? (
        <Text size="xs" c="dimmed">
          У прайсах постачальників поки немає залишків. Додайте їх у{' '}
          <Link to="/finance/partners?role=supplier">Контрагенти → Постачальники</Link>.
        </Text>
      ) : (
        <Stack gap={6}>
          {item.offers.map((offer) => (
            <Group key={offer.offerId} justify="space-between" align="center" wrap="nowrap" gap="xs">
              <div style={{ minWidth: 0 }}>
                <Link
                  to={`/finance/partners/${offer.partnerId}?section=offers`}
                  style={{ fontSize: 13, fontWeight: 500, display: 'block', overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' }}
                >
                  {offer.partnerTitle}
                </Link>
                <Text size="xs" c="dimmed">
                  Закупка: {supplierPriceFmt.format(offer.purchasePrice)} ₴
                  {offer.leadTimeDays != null ? ` · ${offer.leadTimeDays} дн.` : ''}
                </Text>
              </div>
              <Badge size="sm" variant="light" color={offer.stockQuantity > 0 ? 'teal' : 'gray'}>
                {supplierQtyFmt.format(offer.stockQuantity)} {unit}
              </Badge>
            </Group>
          ))}
        </Stack>
      )}
    </section>
  )
}
