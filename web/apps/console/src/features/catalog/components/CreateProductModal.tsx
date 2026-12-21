import {
  ActionIcon,
  Alert,
  Badge,
  Button,
  Group,
  MultiSelect,
  NumberInput,
  Select,
  SimpleGrid,
  Skeleton,
  Stack,
  Switch,
  Text,
  Textarea,
  TextInput,
  Tooltip,
} from '@mantine/core'
import {
  IconBarcode,
  IconCash,
  IconCheck,
  IconEye,
  IconPackage,
  IconPhoto,
  IconPlus,
  IconSparkles,
  IconStar,
  IconTrash,
  IconUpload,
} from '@tabler/icons-react'
import { isGlobalGtin } from '@polivalko/shared/lib/gtin'
import { lazy, Suspense, useEffect, useMemo, useRef, useState, type ClipboardEvent, type DragEvent, type FormEvent } from 'react'
import { withCsrf } from '@/shared/api/csrf'
import { fieldErrors, NETWORK_ERROR, problemMessage } from '@/shared/api/problem'
import { generateInternalEan13, isValidEan13, renderBarcodeSvg } from '@/shared/lib/barcodes'
import { createSmartOptionsFilter, smartOptionsFilter } from '@/shared/lib/smartSelect'
import { notifyError, notifySuccess } from '@/shared/ui/notify'
import {
  createCatalogProduct,
  PRODUCT_AVAILABILITY_MODE_OPTIONS,
  PRODUCT_DELIVERY_OPTIONS,
  uploadProductImage,
  type ProductAvailabilityMode,
} from '../api/catalogApi'
import type { CategoryOption } from '../lib/categoryTree'
import type { ProductCopyDraft } from '../lib/productCopyDraft'
import { attributeRows, type AttributeRow } from '../lib/attributeRows'
import { CatalogEditorModal } from './CatalogEditorModal'
import { CatalogSectionTitle } from './CatalogSectionTitle'
import { ProductEditorAttributes } from './ProductEditorAttributes'

const RichTextField = lazy(() =>
  import('@/shared/ui/RichTextField').then((m) => ({ default: m.RichTextField })),
)

type Option = { value: string; label: string }

type QueuedPhoto = {
  key: string
  file: File
  preview: string
}

const MAX_PHOTOS = 20
const MAX_PHOTO_BYTES = 10 * 1024 * 1024
const ACCEPTED_PHOTO_TYPES = new Set(['image/jpeg', 'image/png', 'image/webp'])

function generateQuickSku(): string {
  const num = Math.floor(100_000 + Math.random() * 900_000)
  return `PV-${num}`
}

function toNumberOrNull(value: string | number): number | null {
  if (typeof value === 'number') return Number.isFinite(value) ? value : null
  const normalized = value.trim().replace(/\s+/g, '').replace(',', '.')
  if (!normalized) return null
  const parsed = Number(normalized)
  return Number.isFinite(parsed) ? parsed : null
}

function sanitizeOptional(value: string): string | null {
  const trimmed = value.trim()
  return trimmed.length > 0 ? trimmed : null
}

export function CreateProductModal({
  opened,
  draft,
  categories,
  categoryMeta,
  brands,
  labels,
  defaultCategoryId,
  onClose,
  onCreated,
}: {
  opened: boolean
  draft?: ProductCopyDraft
  categories: CategoryOption[]
  categoryMeta?: ReadonlyMap<string, string | readonly string[]>
  brands: Option[] | null
  labels: Option[] | null
  defaultCategoryId?: string | null
  onClose: () => void
  onCreated: (id: string, options?: { keepAdding?: boolean }) => void
}) {
  const categoryFilter = useMemo(
    () => (categoryMeta ? createSmartOptionsFilter(categoryMeta) : smartOptionsFilter),
    [categoryMeta],
  )
  const [name, setName] = useState(draft?.name ?? '')
  const [displayName, setDisplayName] = useState(draft?.displayName ?? '')
  const [sku, setSku] = useState('')
  const [barcode, setBarcode] = useState('')
  const [categoryId, setCategoryId] = useState<string | null>(draft?.categoryId ?? (defaultCategoryId || null))
  const [brand, setBrand] = useState<string | null>(draft?.brand ?? null)
  const [price, setPrice] = useState<string | number>('')
  const [oldPrice, setOldPrice] = useState<string | number>('')
  const [descriptionHtml, setDescriptionHtml] = useState(draft?.descriptionHtml ?? '')
  const [attributes, setAttributes] = useState<AttributeRow[]>(() => attributeRows(draft?.attributes ?? []))
  const [availabilityMode, setAvailabilityMode] = useState<ProductAvailabilityMode>('auto')
  const [deliveryRestriction, setDeliveryRestriction] = useState(draft?.deliveryRestriction ?? 'standard')
  const [isVisible, setIsVisible] = useState(false)
  const [labelIds, setLabelIds] = useState<string[]>(draft?.labelIds ?? [])
  const [variantGroup, setVariantGroup] = useState('')
  const [variantLabel, setVariantLabel] = useState('')
  const [slug, setSlug] = useState('')
  const [seoTitle, setSeoTitle] = useState('')
  const [seoDescription, setSeoDescription] = useState('')

  const [photos, setPhotos] = useState<QueuedPhoto[]>([])
  const [photoError, setPhotoError] = useState<string | null>(null)
  const [dragging, setDragging] = useState(false)
  const [uploadStatus, setUploadStatus] = useState<string | null>(null)

  const [errors, setErrors] = useState<Record<string, string>>({})
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)
  const [submitMode, setSubmitMode] = useState<'open' | 'more'>('open')

  const fileInputRef = useRef<HTMLInputElement>(null)
  const previewUrlsRef = useRef(new Set<string>())
  const nameInputRef = useRef<HTMLInputElement>(null)

  // Sync default category when opening a fresh modal (without setState in effect).
  const [wasOpened, setWasOpened] = useState(opened)
  if (opened !== wasOpened) {
    setWasOpened(opened)
    if (opened && !categoryId && defaultCategoryId) {
      setCategoryId(defaultCategoryId)
    }
  }

  useEffect(() => {
    const urls = previewUrlsRef.current
    return () => {
      urls.forEach((url) => URL.revokeObjectURL(url))
      urls.clear()
    }
  }, [])

  function releasePhotos(list: QueuedPhoto[]) {
    for (const item of list) {
      URL.revokeObjectURL(item.preview)
      previewUrlsRef.current.delete(item.preview)
    }
  }

  function resetAll(preserveContext = false) {
    setName('')
    setDisplayName('')
    setSku('')
    setBarcode('')
    if (!preserveContext) {
      setCategoryId(defaultCategoryId || null)
      setBrand(null)
      setAvailabilityMode('auto')
    }
    setDeliveryRestriction('standard')
    setPrice('')
    setOldPrice('')
    setDescriptionHtml('')
    setAttributes([])
    setIsVisible(false)
    setLabelIds([])
    setVariantGroup('')
    setVariantLabel('')
    setSlug('')
    setSeoTitle('')
    setSeoDescription('')
    setPhotos((prev) => {
      releasePhotos(prev)
      return []
    })
    setPhotoError(null)
    setUploadStatus(null)
    setErrors({})
    setError('')
    setSubmitMode('open')
  }

  function addPhotoFiles(incoming: File[]) {
    if (busy || incoming.length === 0) return
    setPhotoError(null)
    const remaining = Math.max(0, MAX_PHOTOS - photos.length)
    if (remaining === 0) {
      setPhotoError(`Можна додати не більше ${MAX_PHOTOS} фото.`)
      return
    }

    const rejected: string[] = []
    const next: QueuedPhoto[] = []
    const stamp = Date.now()
    incoming.slice(0, remaining).forEach((file, index) => {
      if (!ACCEPTED_PHOTO_TYPES.has(file.type)) {
        rejected.push(`${file.name || 'Файл'}: лише JPEG, PNG або WebP`)
        return
      }
      if (file.size === 0 || file.size > MAX_PHOTO_BYTES) {
        rejected.push(`${file.name || 'Файл'}: розмір до 10 МБ`)
        return
      }
      const preview = URL.createObjectURL(file)
      previewUrlsRef.current.add(preview)
      next.push({ key: `${stamp}-${index}-${Math.random().toString(36).slice(2, 6)}`, file, preview })
    })

    if (incoming.length > remaining) {
      rejected.push(`Додано лише перші ${remaining} з ${incoming.length} файлів (ліміт ${MAX_PHOTOS}).`)
    }
    if (rejected.length > 0) setPhotoError(rejected.join(' · '))
    if (next.length > 0) setPhotos((prev) => [...prev, ...next])
  }

  function handleDrop(event: DragEvent<HTMLDivElement>) {
    event.preventDefault()
    setDragging(false)
    addPhotoFiles(Array.from(event.dataTransfer.files))
  }

  function handlePaste(event: ClipboardEvent<HTMLFormElement>) {
    const items = Array.from(event.clipboardData.items)
    const imageFiles = items
      .filter((item) => item.kind === 'file' && item.type.startsWith('image/'))
      .map((item) => item.getAsFile())
      .filter((file): file is File => file !== null)
    if (imageFiles.length > 0) {
      event.preventDefault()
      addPhotoFiles(imageFiles)
    }
  }

  function removePhoto(key: string) {
    setPhotos((prev) => {
      const target = prev.find((item) => item.key === key)
      if (target) releasePhotos([target])
      return prev.filter((item) => item.key !== key)
    })
  }

  function makeMainPhoto(key: string) {
    setPhotos((prev) => {
      const target = prev.find((item) => item.key === key)
      if (!target) return prev
      return [target, ...prev.filter((item) => item.key !== key)]
    })
  }

  const parsedPrice = toNumberOrNull(price)
  const parsedOldPrice = toNumberOrNull(oldPrice)
  const discountInfo = useMemo(() => {
    if (parsedPrice === null || parsedOldPrice === null || parsedPrice <= 0 || parsedOldPrice <= parsedPrice) return null
    const pct = Math.round(((parsedOldPrice - parsedPrice) / parsedOldPrice) * 100)
    const saved = parsedOldPrice - parsedPrice
    return { pct, saved }
  }, [parsedOldPrice, parsedPrice])

  const barcodeSvg = useMemo(() => {
    const trimmed = barcode.trim()
    return trimmed.length >= 4 ? renderBarcodeSvg(trimmed, { height: 28, showText: true }) : ''
  }, [barcode])

  const barcodeHint = useMemo(() => {
    const trimmed = barcode.trim()
    if (!trimmed) return null
    if (isGlobalGtin(trimmed)) return { tone: 'ok' as const, text: 'Коректний заводський GTIN/EAN — передається в Google Merchant і працює на касі.' }
    if (isValidEan13(trimmed) && trimmed.startsWith('2')) return { tone: 'muted' as const, text: 'Внутрішній штрихкод магазину (префікс 200) — працює на касі й цінниках.' }
    return { tone: 'warn' as const, text: 'Нестандартний EAN-13 (перевірте цифри або натисніть «EAN-13» для внутрішнього коду).' }
  }, [barcode])

  const readiness = useMemo(
    () => [
      { key: 'name', label: 'Назва', ok: name.trim().length > 0 },
      { key: 'sku', label: 'Артикул', ok: sku.trim().length > 0 },
      { key: 'cat', label: 'Категорія', ok: Boolean(categoryId) },
      { key: 'price', label: 'Ціна', ok: parsedPrice !== null && parsedPrice > 0 },
      { key: 'photo', label: 'Фото', ok: photos.length > 0 },
      { key: 'desc', label: 'Опис', ok: descriptionHtml.replace(/<[^>]+>/g, '').trim().length > 0 },
    ],
    [categoryId, descriptionHtml, name, parsedPrice, photos.length, sku],
  )

  const dirty = !busy && Boolean(
    name || displayName || sku || barcode || brand || price !== '' || oldPrice !== ''
    || descriptionHtml || attributes.length > 0 || photos.length > 0 || labelIds.length > 0
    || variantGroup || variantLabel || slug || seoTitle || seoDescription,
  )

  async function runCreate(keepAdding: boolean) {
    if (!categoryId || !name.trim() || !sku.trim() || busy) return
    setSubmitMode(keepAdding ? 'more' : 'open')
    setBusy(true)
    setError('')
    setErrors({})
    setUploadStatus(null)

    const filledAttributes = attributes
      .filter((a) => a.name.trim() || a.value.trim())
      .map(({ name: attrName, value }) => ({ name: attrName.trim(), value: value.trim() }))

    try {
      const result = await withCsrf((headers) =>
        createCatalogProduct(headers, {
          name: name.trim(),
          sku: sku.trim(),
          categoryId,
          displayName: sanitizeOptional(displayName),
          slug: sanitizeOptional(slug),
          brand: brand || null,
          price: parsedPrice,
          oldPrice: parsedOldPrice,
          barcode: sanitizeOptional(barcode),
          descriptionHtml: sanitizeOptional(descriptionHtml),
          variantGroup: sanitizeOptional(variantGroup),
          variantLabel: sanitizeOptional(variantLabel),
          availabilityMode,
          deliveryRestriction,
          isVisible,
          attributes: filledAttributes.length > 0 ? filledAttributes : null,
          labelIds: labelIds.length > 0 ? labelIds : null,
          seoTitle: sanitizeOptional(seoTitle),
          seoDescription: sanitizeOptional(seoDescription),
        }),
      )

      if (!result.data) {
        setErrors(fieldErrors(result.error))
        setError(problemMessage(result.error, 'Товар не створено.'))
        return
      }

      const createdId = result.data
      let failedPhotos = 0
      if (photos.length > 0) {
        for (let i = 0; i < photos.length; i++) {
          setUploadStatus(`Завантаження фото ${i + 1} з ${photos.length}…`)
          const form = new FormData()
          form.append('file', photos[i].file)
          try {
            const uploaded = await uploadProductImage(createdId, form)
            if (!uploaded.data) failedPhotos++
          } catch {
            failedPhotos++
          }
        }
        setUploadStatus(null)
      }

      if (failedPhotos > 0) {
        notifyError(`Товар створено, але не вдалося завантажити фото (${failedPhotos} з ${photos.length}). Додайте їх у картці товару.`)
      } else if (keepAdding) {
        notifySuccess(`Товар «${name.trim()}» створено. Можна додавати наступний.`)
      } else {
        notifySuccess(`Товар «${name.trim()}» створено.`)
      }

      if (keepAdding) {
        resetAll(true)
        onCreated(createdId, { keepAdding: true })
        window.setTimeout(() => nameInputRef.current?.focus(), 60)
      } else {
        onCreated(createdId, { keepAdding: false })
      }
    } catch {
      setError(NETWORK_ERROR)
    } finally {
      setBusy(false)
      setUploadStatus(null)
    }
  }

  function handleSubmit(event: FormEvent) {
    event.preventDefault()
    void runCreate(false)
  }

  const canSubmit = Boolean(name.trim() && sku.trim() && categoryId)

  return (
    <CatalogEditorModal
      icon={IconPackage}
      opened={opened}
      size="wide"
      className="create-product-modal"
      title={draft ? 'Копія товару' : 'Новий товар'}
      onClose={() => { if (!busy) onClose() }}
      dirty={dirty}
      onExitTransitionEnd={() => resetAll(false)}
      footer={
        <Group justify="space-between" w="100%" wrap="wrap" gap="xs">
          <Text size="xs" c="dimmed">
            {uploadStatus ?? 'Порада: фото можна вставляти прямо з буфера обміну (Ctrl+V).'}
          </Text>
          <Group gap="xs">
            <Button variant="default" disabled={busy} onClick={onClose}>
              Скасувати
            </Button>
            <Button
              variant="default"
              leftSection={<IconPlus size={15} />}
              loading={busy && submitMode === 'more'}
              disabled={!canSubmit || (busy && submitMode !== 'more')}
              onClick={() => void runCreate(true)}
            >
              Створити й додати ще
            </Button>
            <Button
              type="submit"
              form="new-product-form"
              loading={busy && submitMode === 'open'}
              disabled={!canSubmit || (busy && submitMode !== 'open')}
            >
              Створити товар
            </Button>
          </Group>
        </Group>
      }
    >
      <form id="new-product-form" onSubmit={handleSubmit} onPaste={handlePaste} className="create-product-form">
        {draft && (
          <Text size="xs" c="dimmed" mb="sm">
            Введіть новий артикул і перевірте назву. Код товару присвоїмо автоматично під час збереження.
            Ціну, фото, штрихкод та залишки задайте окремо.
          </Text>
        )}
        {error ? <Alert color="red" role="alert" mb="sm">{error}</Alert> : null}

        <div className="create-product-grid">
          {/* LEFT COLUMN */}
          <div className="create-product-main">
            <section className="catalog-card" aria-labelledby="create-basic-title">
              <CatalogSectionTitle id="create-basic-title" icon={IconPackage}>Основна інформація</CatalogSectionTitle>
              <Stack gap="xs">
                <TextInput
                  ref={nameInputRef}
                  required
                  data-autofocus
                  label="Назва товару"
                  placeholder="Наприклад: Добриво для хвойних рослин 1 кг"
                  maxLength={500}
                  value={name}
                  onChange={(e) => setName(e.currentTarget.value)}
                  error={errors.name}
                />

                <TextInput
                  label="Назва для вітрини (необов’язково)"
                  placeholder="Якщо порожньо — на сайті показуватиметься основна назва"
                  maxLength={500}
                  value={displayName}
                  onChange={(e) => setDisplayName(e.currentTarget.value)}
                  error={errors.displayName}
                />

                <SimpleGrid cols={{ base: 1, sm: 2 }} spacing="xs">
                  <TextInput
                    required
                    className="product-sku"
                    label="Артикул"
                    placeholder="Наприклад: PV-104250"
                    maxLength={100}
                    value={sku}
                    onChange={(e) => setSku(e.currentTarget.value)}
                    error={errors.sku}
                    rightSectionWidth={96}
                    rightSection={
                      <Button
                        size="compact-xs"
                        variant="subtle"
                        color="gray"
                        leftSection={<IconSparkles size={13} />}
                        onClick={() => setSku(generateQuickSku())}
                      >
                        Авто
                      </Button>
                    }
                  />

                  <TextInput
                    className="product-sku"
                    label="Штрихкод (EAN-13 / заводський)"
                    placeholder="Зі сканера або згенеруйте"
                    maxLength={100}
                    value={barcode}
                    leftSection={<IconBarcode size={15} stroke={1.7} />}
                    onChange={(e) => setBarcode(e.currentTarget.value)}
                    error={errors.barcode}
                    rightSectionWidth={82}
                    rightSection={
                      <Button
                        size="compact-xs"
                        variant="subtle"
                        color="gray"
                        onClick={() => setBarcode(generateInternalEan13(sku))}
                      >
                        EAN-13
                      </Button>
                    }
                  />
                </SimpleGrid>

                {barcodeSvg ? (
                  <div className="create-barcode-preview">
                    <div className="create-barcode-svg" dangerouslySetInnerHTML={{ __html: barcodeSvg }} />
                    {barcodeHint ? (
                      <Text size="xs" c={barcodeHint.tone === 'warn' ? 'orange.8' : 'dimmed'}>
                        {barcodeHint.text}
                      </Text>
                    ) : null}
                  </div>
                ) : null}

                <SimpleGrid cols={{ base: 1, sm: 2 }} spacing="xs">
                  <Select
                    required
                    searchable
                    filter={categoryFilter}
                    label="Категорія"
                    placeholder="Оберіть категорію…"
                    data={categories}
                    value={categoryId}
                    nothingFoundMessage="Категорію не знайдено"
                    comboboxProps={{ withinPortal: true }}
                    onChange={setCategoryId}
                    error={errors.categoryId}
                  />

                  <Select
                    searchable
                    clearable
                    filter={smartOptionsFilter}
                    label="Бренд"
                    placeholder={brands ? 'Оберіть бренд…' : 'Завантаження…'}
                    data={brand && !brands?.some((item) => item.value === brand)
                      ? [{ value: brand, label: brand }, ...(brands ?? [])] : brands ?? []}
                    value={brand}
                    disabled={!brands}
                    nothingFoundMessage="Бренд не знайдено"
                    comboboxProps={{ withinPortal: true }}
                    onChange={setBrand}
                    error={errors.brand}
                  />
                </SimpleGrid>
              </Stack>
            </section>

            <section className="catalog-card" aria-labelledby="create-price-title">
              <CatalogSectionTitle id="create-price-title" icon={IconCash}>Ціна</CatalogSectionTitle>
              <SimpleGrid cols={{ base: 1, sm: 2 }} spacing="xs">
                <NumberInput
                  label="Ціна продажу, ₴"
                  placeholder="0.00"
                  min={0}
                  max={10_000_000}
                  decimalScale={2}
                  thousandSeparator=" "
                  value={price}
                  onChange={setPrice}
                  error={errors.price}
                />
                <NumberInput
                  label="Стара ціна (для акції), ₴"
                  placeholder="Необов’язково"
                  min={0}
                  max={10_000_000}
                  decimalScale={2}
                  thousandSeparator=" "
                  value={oldPrice}
                  onChange={setOldPrice}
                  error={errors.oldPrice}
                />
              </SimpleGrid>
              {discountInfo ? (
                <Group gap="xs" mt="xs">
                  <Badge color="dark" variant="light" size="sm">
                    Знижка −{discountInfo.pct}%
                  </Badge>
                  <Text size="xs" c="dimmed">
                    Економія покупця: {discountInfo.saved.toLocaleString('uk-UA', { maximumFractionDigits: 2 })} ₴ (мітка «Акція» з’явиться автоматично)
                  </Text>
                </Group>
              ) : null}
            </section>

            <section className="catalog-card">
              <Suspense fallback={<Skeleton height={180} radius="sm" />}>
                <RichTextField
                  label="Опис товару"
                  value={descriptionHtml}
                  onChange={setDescriptionHtml}
                  error={errors.descriptionHtml}
                  minRows={5}
                />
              </Suspense>
            </section>

            <ProductEditorAttributes
              attributes={attributes}
              setAttributes={setAttributes}
              categoryId={categoryId ?? ''}
              readOnly={busy}
              error={errors.attributes}
            />
          </div>

          {/* RIGHT COLUMN */}
          <div className="create-product-side">
            <section
              className="catalog-card create-photo-card"
              data-dragging={dragging || undefined}
              onDragOver={(e) => { e.preventDefault(); setDragging(true) }}
              onDragLeave={() => setDragging(false)}
              onDrop={handleDrop}
            >
              <div className="catalog-card-head">
                <CatalogSectionTitle
                  id="create-photos-title"
                  icon={IconPhoto}
                  count={photos.length > 0 ? `${photos.length} / ${MAX_PHOTOS}` : undefined}
                >
                  Фото товару
                </CatalogSectionTitle>
                <Button
                  size="xs"
                  variant="default"
                  leftSection={<IconUpload size={14} />}
                  disabled={busy || photos.length >= MAX_PHOTOS}
                  onClick={() => fileInputRef.current?.click()}
                >
                  Додати
                </Button>
              </div>

              <input
                ref={fileInputRef}
                type="file"
                accept="image/jpeg,image/png,image/webp"
                multiple
                hidden
                onChange={(e) => {
                  addPhotoFiles(Array.from(e.currentTarget.files ?? []))
                  e.currentTarget.value = ''
                }}
              />

              {photos.length === 0 ? (
                <button
                  type="button"
                  className="create-photo-dropzone"
                  onClick={() => fileInputRef.current?.click()}
                >
                  <IconUpload size={20} stroke={1.6} />
                  <span>Перетягніть фото сюди, оберіть файли або натисніть Ctrl+V</span>
                  <small>JPEG, PNG або WebP · до 10 МБ</small>
                </button>
              ) : (
                <div className="create-photo-grid">
                  {photos.map((photo, index) => (
                    <div key={photo.key} className="create-photo-tile">
                      <img src={photo.preview} alt={photo.file.name} />
                      {index === 0 ? (
                        <span className="create-photo-badge">Головне</span>
                      ) : (
                        <Tooltip label="Зробити головним">
                          <ActionIcon
                            className="create-photo-star"
                            size={24}
                            radius="xl"
                            variant="filled"
                            color="dark"
                            aria-label="Зробити головним фото"
                            onClick={() => makeMainPhoto(photo.key)}
                          >
                            <IconStar size={13} />
                          </ActionIcon>
                        </Tooltip>
                      )}
                      <Tooltip label="Прибрати">
                        <ActionIcon
                          className="create-photo-remove"
                          size={24}
                          radius="xl"
                          variant="filled"
                          color="dark"
                          aria-label="Прибрати фото"
                          onClick={() => removePhoto(photo.key)}
                        >
                          <IconTrash size={13} />
                        </ActionIcon>
                      </Tooltip>
                    </div>
                  ))}
                </div>
              )}

              {photoError ? <Text size="xs" c="red" mt="xs">{photoError}</Text> : null}
            </section>

            <section className="catalog-card" aria-labelledby="create-publish-title">
              <CatalogSectionTitle id="create-publish-title" icon={IconEye}>Публікація та наявність</CatalogSectionTitle>
              <Stack gap="xs">
                <div className="create-readiness-list" aria-label="Готовність картки">
                  {readiness.map((item) => (
                    <span key={item.key} className="create-readiness-chip" data-done={item.ok || undefined}>
                      {item.ok ? <IconCheck size={12} stroke={2.4} /> : null}
                      {item.label}
                    </span>
                  ))}
                </div>

                <Switch
                  label="Показувати на сайті одразу"
                  description="Якщо вимкнено — товар створиться прихованим, доки ви не заповните картку."
                  checked={isVisible}
                  onChange={(e) => setIsVisible(e.currentTarget.checked)}
                />

                <Select
                  label="Режим наявності на вітрині"
                  data={PRODUCT_AVAILABILITY_MODE_OPTIONS}
                  value={availabilityMode}
                  comboboxProps={{ withinPortal: true }}
                  onChange={(value) => setAvailabilityMode((value as ProductAvailabilityMode) || 'auto')}
                  error={errors.availabilityMode}
                />

                <Select
                  label="Доставка товару"
                  data={PRODUCT_DELIVERY_OPTIONS}
                  value={deliveryRestriction}
                  allowDeselect={false}
                  onChange={(value) => { if (value) setDeliveryRestriction(value) }}
                  error={errors.deliveryRestriction}
                />
                {labels ? (
                  <MultiSelect
                    label="Мітки"
                    placeholder="Без міток"
                    data={labels}
                    value={labelIds}
                    searchable
                    clearable
                    filter={smartOptionsFilter}
                    nothingFoundMessage={labels.length ? 'Нічого не знайдено' : 'Ручних міток ще немає'}
                    comboboxProps={{ withinPortal: true }}
                    onChange={setLabelIds}
                    error={errors.labelIds}
                  />
                ) : null}
              </Stack>
            </section>

            <details className="catalog-card create-product-more">
              <summary>Варіанти та SEO (необов’язково)</summary>
              <Stack gap="xs" mt="xs">
                <SimpleGrid cols={{ base: 1, sm: 2 }} spacing="xs">
                  <TextInput
                    label="Група варіантів"
                    placeholder="Спільний код для розмірів/кольорів"
                    maxLength={100}
                    value={variantGroup}
                    onChange={(e) => setVariantGroup(e.currentTarget.value)}
                    error={errors.variantGroup}
                  />
                  <TextInput
                    label="Назва варіанта"
                    placeholder="Наприклад: 1 кг або 25 мм"
                    maxLength={100}
                    value={variantLabel}
                    onChange={(e) => setVariantLabel(e.currentTarget.value)}
                    error={errors.variantLabel}
                  />
                </SimpleGrid>

                <TextInput
                  label="Адреса сторінки"
                  placeholder="Згенерується автоматично з назви"
                  maxLength={300}
                  value={slug}
                  onChange={(e) => setSlug(e.currentTarget.value)}
                  error={errors.slug}
                />

                <TextInput
                  label="SEO-заголовок"
                  placeholder="Якщо порожньо — використається назва товару"
                  maxLength={200}
                  value={seoTitle}
                  onChange={(e) => setSeoTitle(e.currentTarget.value)}
                  error={errors.seoTitle}
                />

                <Textarea
                  label="SEO-опис"
                  placeholder="Короткий опис для пошуку Google"
                  autosize
                  minRows={2}
                  maxLength={500}
                  value={seoDescription}
                  onChange={(e) => setSeoDescription(e.currentTarget.value)}
                  error={errors.seoDescription}
                />
              </Stack>
            </details>
          </div>
        </div>
      </form>
    </CatalogEditorModal>
  )
}
