import {
  ActionIcon,
  Alert,
  Badge,
  Button,
  CloseButton,
  FileInput,
  Group,
  Loader,
  Modal,
  NumberInput,
  Select,
  SimpleGrid,
  Stack,
  Switch,
  Table,
  Text,
  TextInput,
} from '@mantine/core'
import {
  IconArrowsSort,
  IconBuildingStore,
  IconCheck,
  IconClockExclamation,
  IconFileSpreadsheet,
  IconFilterOff,
  IconPackage,
  IconPencil,
  IconPlus,
  IconRefresh,
  IconSearch,
  IconTrash,
  IconUpload,
} from '@tabler/icons-react'
import { useCallback, useEffect, useMemo, useState, type FormEvent } from 'react'
import { Link } from 'react-router-dom'
import { usePermissions } from '@/features/auth'
import { PermissionKeys } from '@/shared/auth/permissionKeys'
import { problemMessage } from '@/shared/api/problem'
import { serverPassthroughFilter } from '@/shared/lib/smartSelect'
import { useDebouncedSearch } from '@/shared/lib/useDebouncedSearch'
import { MetricLabel } from '@/shared/ui/MetricCard'
import { notifyError, notifySuccess } from '@/shared/ui/notify'
import { PageState } from '@/shared/ui/PageState'
import { compareDirectional, useAccountingAsyncSelect } from './lib/accountingSearch'
import { money, read, remove, save, uploadForm, useRegister } from './api'

export type SupplierOfferRow = {
  id: string
  partnerId: string
  partnerTitle: string
  productId: string
  productName: string
  sku: string
  barcode: string | null
  unit: string | null
  retailPrice: number | null
  ourStock: number
  supplierSku: string | null
  supplierName: string | null
  purchasePrice: number
  stockQuantity: number
  leadTimeDays: number | null
  note: string | null
  updatedAt: string
  isDisabled?: boolean
  isStale?: boolean
}

type SupplierOffersListDto = {
  partnerId: string
  partnerTitle: string
  totalCount: number
  inStockCount: number
  lastUpdatedAt: string | null
  items: SupplierOfferRow[]
}

export type SupplierShopSettingsDto = {
  partnerId: string
  partnerTitle: string
  shopEnabled: boolean
  minStockQuantity: number
  freshnessDays: number | null
  defaultLeadTimeDays: number | null
  activeOffersCount: number
  staleOffersCount: number
  lastOfferUpdatedAt: string | null
  updatedAt: string | null
}

type TouchSupplierOffersResult = {
  touchedCount: number
  updatedAt: string
}

type SupplierOfferImportResult = {
  dryRun: boolean
  totalRows: number
  matchedCount: number
  unmatchedCount: number
  createdCount: number
  updatedCount: number
  zeroedCount: number
  matchedPreview: Array<{
    rowNumber: number
    matchedBy: string
    productId: string
    productName: string
    sku: string
    supplierSku: string | null
    purchasePrice: number
    stockQuantity: number
    isNew: boolean
  }>
  unmatchedPreview: Array<{
    rowNumber: number
    code: string | null
    barcode: string | null
    name: string | null
    reason: string
  }>
}

type ProductLookupOption = {
  id: string
  name: string
  sku: string
  barcode: string | null
  unit: string
  retailPrice: number | null
  lastPurchasePrice: number | null
}

const qtyFmt = new Intl.NumberFormat('uk-UA', { maximumFractionDigits: 3 })
const dateFmt = new Intl.DateTimeFormat('uk-UA', { dateStyle: 'short', timeStyle: 'short' })

function formatPriceNum(val: number | null | undefined) {
  if (val == null || !Number.isFinite(val)) return '—'
  return money(val.toFixed(2), 'UAH')
}

function marginLabel(purchase: number, retail: number | null): string | null {
  if (retail == null || retail <= 0 || purchase <= 0) return null
  const pct = Math.round(((retail - purchase) / retail) * 100)
  return `${pct >= 0 ? '+' : ''}${pct}%`
}

const offerSortOptions = [
  { value: 'default', label: 'За замовчуванням (активні)' },
  { value: 'name_asc', label: 'Товар (А → Я)' },
  { value: 'name_desc', label: 'Товар (Я → А)' },
  { value: 'sku_asc', label: 'Артикул (А → Я)' },
  { value: 'price_asc', label: 'Закупівля: дешевші спочатку' },
  { value: 'price_desc', label: 'Закупівля: дорожчі спочатку' },
  { value: 'stock_desc', label: 'У постачальника: більше → менше' },
  { value: 'stock_asc', label: 'У постачальника: менше → більше' },
  { value: 'our_stock_desc', label: 'Наш склад: більше → менше' },
]

export function SupplierOffersPanel({
  partnerId,
  disabled = false,
  onDialogChange,
}: {
  partnerId: string
  disabled?: boolean
  onDialogChange?: (opened: boolean) => void
}) {
  const { can } = usePermissions()
  const canEdit = can(PermissionKeys.Accounting.Edit) && !disabled
  const [committedSearch, setCommittedSearch] = useState('')
  const [inStockOnly, setInStockOnly] = useState(false)
  const [sort, setSort] = useState('default')
  const [editing, setEditing] = useState<SupplierOfferRow | 'new' | null>(null)
  const [importing, setImporting] = useState(false)
  const [confirmDelete, setConfirmDelete] = useState<SupplierOfferRow | null>(null)
  const [deletingId, setDeletingId] = useState<string | null>(null)
  const [togglingId, setTogglingId] = useState<string | null>(null)
  const [touching, setTouching] = useState(false)
  const [error, setError] = useState('')

  const commitSearch = useCallback((nextQuery: string) => {
    setCommittedSearch(nextQuery.trim())
  }, [])
  const searchInput = useDebouncedSearch(committedSearch, commitSearch, 300)

  const params = new URLSearchParams()
  if (committedSearch) params.set('q', committedSearch)
  if (inStockOnly) params.set('inStockOnly', 'true')
  if (sort !== 'default') params.set('sort', sort)
  const qs = params.toString()
  const query = useRegister<SupplierOffersListDto>(`partners/${partnerId}/offers${qs ? `?${qs}` : ''}`)
  const shopSettingsQuery = useRegister<SupplierShopSettingsDto>(`partners/${partnerId}/shop-settings`)

  useEffect(() => {
    onDialogChange?.(editing !== null || importing || confirmDelete !== null)
    return () => onDialogChange?.(false)
  }, [editing, importing, confirmDelete, onDialogChange])

  function reloadAll() {
    query.reload()
    shopSettingsQuery.reload()
  }

  async function handleTouchOffers() {
    if (touching || !canEdit) return
    setTouching(true)
    setError('')
    try {
      const res = await save<TouchSupplierOffersResult>(`partners/${partnerId}/offers/touch`, {})
      if (!res.response.ok || !res.data) {
        setError(problemMessage(res.error, 'Не вдалося підтвердити актуальність прайсу.'))
        return
      }
      notifySuccess(`Актуальність прайсу підтверджено (${res.data.touchedCount} поз.).`)
      reloadAll()
    } catch {
      setError('Немає зв’язку із сервером.')
    } finally {
      setTouching(false)
    }
  }

  async function handleToggleOfferDisabled(offer: SupplierOfferRow, nextDisabled: boolean) {
    if (togglingId || !canEdit) return
    setTogglingId(offer.id)
    setError('')
    try {
      const res = await save<SupplierOfferRow>(
        `partners/${partnerId}/offers`,
        {
          productId: offer.productId,
          purchasePrice: offer.purchasePrice,
          stockQuantity: offer.stockQuantity,
          supplierSku: offer.supplierSku,
          supplierName: offer.supplierName,
          leadTimeDays: offer.leadTimeDays,
          note: offer.note,
          isDisabled: nextDisabled,
        },
        'PUT',
      )
      if (!res.response.ok) {
        const msg = problemMessage(res.error, 'Не вдалося змінити стан позиції.')
        setError(msg)
        notifyError(msg)
        return
      }
      notifySuccess(nextDisabled ? `Позицію «${offer.productName}» вимкнено для вітрини.` : `Позицію «${offer.productName}» увімкнено.`)
      reloadAll()
    } catch {
      setError('Немає зв’язку із сервером.')
    } finally {
      setTogglingId(null)
    }
  }

  async function handleDelete(offer: SupplierOfferRow) {
    if (deletingId) return
    setDeletingId(offer.id)
    setError('')
    try {
      const res = await remove(`partners/${partnerId}/offers/${offer.id}`)
      if (!res.response.ok) {
        setError(problemMessage(res.error, 'Не вдалося видалити позицію прайсу.'))
        return
      }
      setConfirmDelete(null)
      notifySuccess(`Позицію «${offer.productName}» видалено з прайсу постачальника.`)
      reloadAll()
    } catch {
      setError('Немає зв’язку із сервером.')
    } finally {
      setDeletingId(null)
    }
  }

  const data = query.data
  const shopSettings = shopSettingsQuery.data
  const sortedItems = useMemo(() => {
    const list = data?.items ?? []
    if (sort === 'default' || list.length <= 1) return list
    return [...list].sort((a, b) => {
      switch (sort) {
        case 'name_asc':
          return compareDirectional(a.productName, b.productName, 'asc') || a.id.localeCompare(b.id)
        case 'name_desc':
          return compareDirectional(a.productName, b.productName, 'desc') || a.id.localeCompare(b.id)
        case 'sku_asc':
          return compareDirectional(a.sku, b.sku, 'asc') || compareDirectional(a.productName, b.productName, 'asc')
        case 'price_asc':
          return compareDirectional(a.purchasePrice, b.purchasePrice, 'asc') || compareDirectional(a.productName, b.productName, 'asc')
        case 'price_desc':
          return compareDirectional(a.purchasePrice, b.purchasePrice, 'desc') || compareDirectional(a.productName, b.productName, 'asc')
        case 'stock_desc':
          return compareDirectional(a.stockQuantity, b.stockQuantity, 'desc') || compareDirectional(a.productName, b.productName, 'asc')
        case 'stock_asc':
          return compareDirectional(a.stockQuantity, b.stockQuantity, 'asc') || compareDirectional(a.productName, b.productName, 'asc')
        case 'our_stock_desc':
          return compareDirectional(a.ourStock, b.ourStock, 'desc') || compareDirectional(a.productName, b.productName, 'asc')
        default:
          return 0
      }
    })
  }, [data?.items, sort])
  const hasFilters = Boolean(searchInput.text.trim() || committedSearch || inStockOnly || sort !== 'default')

  return (
    <Stack gap="sm">
      <Group justify="space-between" align="center" wrap="wrap">
        <div>
          <h2>
            <MetricLabel icon={IconFileSpreadsheet}>Прайс і залишки постачальника</MetricLabel>
          </h2>
          {data && (
            <Text size="xs" c="dimmed">
              Позицій у прайсі: <strong>{data.totalCount}</strong> · Активних у наявності: <strong>{data.inStockCount}</strong>
              {data.lastUpdatedAt ? ` · Оновлено ${dateFmt.format(new Date(data.lastUpdatedAt))}` : ''}
            </Text>
          )}
        </div>
        {canEdit && (
          <Group gap="xs" wrap="wrap">
            {data && data.totalCount > 0 && (
              <Button
                size="xs"
                variant={shopSettings && shopSettings.staleOffersCount > 0 ? 'light' : 'default'}
                color={shopSettings && shopSettings.staleOffersCount > 0 ? 'orange' : undefined}
                radius="xl"
                leftSection={<IconRefresh size={14} />}
                loading={touching}
                onClick={() => void handleTouchOffers()}
              >
                Підтвердити актуальність прайсу
              </Button>
            )}
            <Button
              size="xs"
              variant="default"
              radius="xl"
              leftSection={<IconUpload size={14} />}
              onClick={() => setImporting(true)}
            >
              Імпорт прайсу (.xlsx / .csv / .xml)
            </Button>
            <Button
              size="xs"
              radius="xl"
              leftSection={<IconPlus size={14} />}
              onClick={() => setEditing('new')}
            >
              Додати позицію
            </Button>
          </Group>
        )}
      </Group>

      {shopSettings && (
        <PartnerShopSettingsCard
          key={`${shopSettings.partnerId}:${shopSettings.updatedAt ?? 'default'}`}
          partnerId={partnerId}
          settings={shopSettings}
          canEdit={canEdit}
          touching={touching}
          onTouch={() => void handleTouchOffers()}
          onSaved={reloadAll}
        />
      )}

      <Group gap="sm" align="center" wrap="wrap">
        <TextInput
          style={{ flex: '1 1 240px' }}
          size="xs"
          leftSection={<IconSearch size={14} />}
          rightSection={
            searchInput.text ? (
              <CloseButton size="xs" aria-label="Очистити пошук" onClick={searchInput.clear} />
            ) : undefined
          }
          placeholder="Пошук за назвою, артикулом або кодом постачальника…"
          value={searchInput.text}
          onChange={(e) => searchInput.changeText(e.currentTarget.value)}
          onKeyDown={(e) => {
            if (e.key === 'Enter') searchInput.flush()
          }}
        />
        <Select
          size="xs"
          w={235}
          aria-label="Сортування позицій прайсу"
          leftSection={<IconArrowsSort size={14} />}
          allowDeselect={false}
          data={offerSortOptions}
          value={sort}
          onChange={(v) => {
            searchInput.flush()
            setSort(v || 'default')
          }}
        />
        <Switch
          size="xs"
          label="Тільки в наявності"
          checked={inStockOnly}
          onChange={(e) => {
            searchInput.flush()
            setInStockOnly(e.currentTarget.checked)
          }}
        />
        {hasFilters && (
          <Button
            size="compact-xs"
            variant="subtle"
            leftSection={<IconFilterOff size={14} />}
            onClick={() => {
              searchInput.clear()
              setCommittedSearch('')
              setInStockOnly(false)
              setSort('default')
            }}
          >
            Скинути
          </Button>
        )}
      </Group>

      {error && <Alert color="red">{error}</Alert>}

      {!data ? (
        <PageState kind={query.status === 'ready' ? 'empty' : query.status} onRetry={query.reload} />
      ) : data.items.length === 0 ? (
        committedSearch || inStockOnly ? (
          <Alert color="gray" variant="light">
            <Group justify="space-between" align="center" gap="xs" wrap="wrap">
              <Text size="sm">За обраними фільтрами позицій не знайдено.</Text>
              <Button
                size="compact-xs"
                variant="default"
                onClick={() => {
                  searchInput.clear()
                  setCommittedSearch('')
                  setInStockOnly(false)
                }}
              >
                Скинути фільтри
              </Button>
            </Group>
          </Alert>
        ) : (
          <Alert color="gray" variant="light">
            {canEdit
              ? <>У цього постачальника ще немає завантажених залишків. Натисніть <strong>«Імпорт прайсу»</strong> (Excel, CSV або XML/YML) або додайте позицію вручну — після цього залишки постачальника автоматично з’являться в картці товару та у формі прямої поставки.</>
              : 'У цього постачальника ще немає завантажених залишків.'}
          </Alert>
        )
      ) : (
        <div className="register-scroll">
          <Table striped highlightOnHover verticalSpacing="xs">
            <Table.Thead>
              <Table.Tr>
                <Table.Th>Товар</Table.Th>
                <Table.Th style={{ textAlign: 'right' }}>Наш склад</Table.Th>
                <Table.Th style={{ textAlign: 'right' }}>У постачальника</Table.Th>
                <Table.Th style={{ textAlign: 'right' }}>Закупівля</Table.Th>
                <Table.Th style={{ textAlign: 'right' }}>Роздріб / Маржа</Table.Th>
                <Table.Th>Термін</Table.Th>
                <Table.Th>На сайті</Table.Th>
                {canEdit && <Table.Th style={{ width: 84 }} />}
              </Table.Tr>
            </Table.Thead>
            <Table.Tbody>
              {sortedItems.map((row) => {
                const margin = marginLabel(row.purchasePrice, row.retailPrice)
                const negativeMargin = row.retailPrice != null && row.purchasePrice >= row.retailPrice
                const isDisabled = Boolean(row.isDisabled)
                const isStale = Boolean(row.isStale)
                const effectiveLead = row.leadTimeDays ?? shopSettings?.defaultLeadTimeDays ?? null
                return (
                  <Table.Tr key={row.id} style={isDisabled ? { opacity: 0.6 } : undefined}>
                    <Table.Td>
                      {can(PermissionKeys.Catalog.ViewProducts) ? (
                        <Link to={`/catalog/products/${row.productId}`} style={{ fontWeight: 500 }}>
                          {row.productName}
                        </Link>
                      ) : (
                        <span style={{ fontWeight: 500 }}>{row.productName}</span>
                      )}
                      <Text size="xs" c="dimmed">
                        Арт.: {row.sku}
                        {row.supplierSku ? ` · Код пост.: ${row.supplierSku}` : ''}
                        {row.note ? ` · ${row.note}` : ''}
                      </Text>
                    </Table.Td>
                    <Table.Td style={{ textAlign: 'right', whiteSpace: 'nowrap' }}>
                      {qtyFmt.format(row.ourStock)} {row.unit || 'шт'}
                    </Table.Td>
                    <Table.Td style={{ textAlign: 'right', whiteSpace: 'nowrap' }}>
                      <Badge
                        size="sm"
                        variant="light"
                        color={isDisabled ? 'gray' : row.stockQuantity > 0 ? 'teal' : 'gray'}
                      >
                        {qtyFmt.format(row.stockQuantity)} {row.unit || 'шт'}
                      </Badge>
                    </Table.Td>
                    <Table.Td style={{ textAlign: 'right', whiteSpace: 'nowrap', fontWeight: 600 }}>
                      {formatPriceNum(row.purchasePrice)}
                    </Table.Td>
                    <Table.Td style={{ textAlign: 'right', whiteSpace: 'nowrap' }}>
                      <span>{formatPriceNum(row.retailPrice)}</span>
                      {margin && (
                        <Text span size="xs" c={negativeMargin ? 'red' : 'teal'} ml={6} fw={600}>
                          {margin}
                        </Text>
                      )}
                    </Table.Td>
                    <Table.Td style={{ whiteSpace: 'nowrap' }}>
                      <Text size="xs" c="dimmed">
                        {effectiveLead != null ? `${effectiveLead} дн.` : '—'}
                      </Text>
                    </Table.Td>
                    <Table.Td style={{ whiteSpace: 'nowrap' }}>
                      <Group gap={6} wrap="nowrap">
                        {canEdit ? (
                          <Switch
                            size="xs"
                            checked={!isDisabled}
                            disabled={togglingId === row.id}
                            aria-label={isDisabled ? `Увімкнути ${row.productName}` : `Вимкнути ${row.productName}`}
                            onChange={(e) => void handleToggleOfferDisabled(row, !e.currentTarget.checked)}
                          />
                        ) : (
                          <Badge size="xs" variant="light" color={isDisabled ? 'gray' : 'teal'}>
                            {isDisabled ? 'Вимкнено' : 'Активно'}
                          </Badge>
                        )}
                        {isStale && !isDisabled && (
                          <Badge size="xs" variant="light" color="orange">
                            Застарів
                          </Badge>
                        )}
                      </Group>
                    </Table.Td>
                    {canEdit && (
                      <Table.Td>
                        <Group gap={4} justify="flex-end" wrap="nowrap">
                          <ActionIcon
                            size="sm"
                            variant="subtle"
                            aria-label="Редагувати позицію"
                            onClick={() => setEditing(row)}
                          >
                            <IconPencil size={14} />
                          </ActionIcon>
                          <ActionIcon
                            size="sm"
                            variant="subtle"
                            color="red"
                            aria-label="Видалити позицію"
                            loading={deletingId === row.id}
                            onClick={() => setConfirmDelete(row)}
                          >
                            <IconTrash size={14} />
                          </ActionIcon>
                        </Group>
                      </Table.Td>
                    )}
                  </Table.Tr>
                )
              })}
            </Table.Tbody>
          </Table>
        </div>
      )}

      <Modal
        opened={confirmDelete !== null}
        onClose={() => { if (!deletingId) setConfirmDelete(null) }}
        title="Видалити позицію прайсу?"
        size="sm"
      >
        <Stack gap="sm">
          {confirmDelete && (
            <Text size="sm">
              Видалити <b>{confirmDelete.productName}</b> ({confirmDelete.sku}) із прайсу постачальника?
            </Text>
          )}
          <Group justify="flex-end">
            <Button variant="default" disabled={Boolean(deletingId)} onClick={() => setConfirmDelete(null)}>
              Скасувати
            </Button>
            <Button color="red" loading={Boolean(deletingId)} onClick={() => confirmDelete && void handleDelete(confirmDelete)}>
              Видалити
            </Button>
          </Group>
        </Stack>
      </Modal>

      {editing !== null && (
        <OfferEditModal
          partnerId={partnerId}
          initial={editing === 'new' ? null : editing}
          onClose={() => setEditing(null)}
          onSaved={() => {
            setEditing(null)
            reloadAll()
          }}
        />
      )}

      {importing && (
        <OfferImportModal
          partnerId={partnerId}
          onClose={() => setImporting(false)}
          onImported={() => {
            setImporting(false)
            reloadAll()
          }}
        />
      )}
    </Stack>
  )
}

function PartnerShopSettingsCard({
  partnerId,
  settings,
  canEdit,
  touching,
  onTouch,
  onSaved,
}: {
  partnerId: string
  settings: SupplierShopSettingsDto
  canEdit: boolean
  touching: boolean
  onTouch: () => void
  onSaved: () => void
}) {
  const [shopEnabled, setShopEnabled] = useState(settings.shopEnabled)
  const [minStockQuantity, setMinStockQuantity] = useState<number | string>(settings.minStockQuantity)
  const [freshnessDays, setFreshnessDays] = useState<number | string>(settings.freshnessDays ?? '')
  const [defaultLeadTimeDays, setDefaultLeadTimeDays] = useState<number | string>(settings.defaultLeadTimeDays ?? '')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')

  const parsedMinStock = typeof minStockQuantity === 'number' ? minStockQuantity : Number(minStockQuantity)
  const parsedFreshness = freshnessDays === '' ? null : Number(freshnessDays)
  const parsedLeadTime = defaultLeadTimeDays === '' ? null : Number(defaultLeadTimeDays)

  const dirty =
    shopEnabled !== settings.shopEnabled
    || (Number.isFinite(parsedMinStock) ? parsedMinStock : -1) !== settings.minStockQuantity
    || (parsedFreshness != null && Number.isFinite(parsedFreshness) && parsedFreshness > 0 ? Math.round(parsedFreshness) : null) !== (settings.freshnessDays ?? null)
    || (parsedLeadTime != null && Number.isFinite(parsedLeadTime) && parsedLeadTime > 0 ? Math.round(parsedLeadTime) : null) !== (settings.defaultLeadTimeDays ?? null)

  async function handleSave(e: FormEvent) {
    e.preventDefault()
    if (!canEdit || busy) return
    if (!Number.isFinite(parsedMinStock) || parsedMinStock < 0) {
      setError('Вкажіть коректний мінімальний запас залишку (від 0).')
      return
    }
    const nextFreshness = parsedFreshness != null && Number.isFinite(parsedFreshness) && parsedFreshness > 0 ? Math.round(parsedFreshness) : null
    const nextLeadTime = parsedLeadTime != null && Number.isFinite(parsedLeadTime) && parsedLeadTime > 0 ? Math.round(parsedLeadTime) : null

    setBusy(true)
    setError('')
    try {
      const res = await save<SupplierShopSettingsDto>(
        `partners/${partnerId}/shop-settings`,
        {
          shopEnabled,
          minStockQuantity: Math.round(parsedMinStock * 1000) / 1000,
          freshnessDays: nextFreshness,
          defaultLeadTimeDays: nextLeadTime,
        },
        'PUT',
      )
      if (!res.response.ok || !res.data) {
        setError(problemMessage(res.error, 'Не вдалося зберегти налаштування наявності на сайті.'))
        return
      }
      notifySuccess('Налаштування наявності постачальника на сайті збережено.')
      onSaved()
    } catch {
      setError('Немає зв’язку із сервером.')
    } finally {
      setBusy(false)
    }
  }

  return (
    <section
      className="ledger-form-block"
      aria-label="Налаштування наявності на сайті"
      style={{
        border: '1px solid var(--app-line)',
        borderRadius: 12,
        padding: '12px 14px',
      }}
    >
      <form onSubmit={handleSave}>
        <Stack gap="xs">
          <Group justify="space-between" align="center" wrap="wrap" gap="xs">
            <Group gap="xs" align="center" wrap="wrap">
              <Text fw={600} size="sm">
                <MetricLabel icon={IconBuildingStore}>Налаштування наявності на сайті</MetricLabel>
              </Text>
              <Badge size="sm" variant="light" color={shopEnabled ? 'teal' : 'gray'}>
                {shopEnabled ? 'Враховується на сайті' : 'Лише довідково в консолі'}
              </Badge>
              {settings.staleOffersCount > 0 && (
                <Badge size="sm" variant="light" color="orange" leftSection={<IconClockExclamation size={12} />}>
                  Прайс застарів ({settings.staleOffersCount} поз.)
                </Badge>
              )}
            </Group>
            {canEdit && settings.staleOffersCount > 0 && (
              <Button
                type="button"
                size="compact-xs"
                color="orange"
                variant="light"
                leftSection={<IconRefresh size={13} />}
                loading={touching}
                onClick={onTouch}
              >
                Підтвердити актуальність прайсу
              </Button>
            )}
          </Group>

          <Switch
            size="sm"
            label="Враховувати на сайті"
            description="Коли на власному складі товару 0, активні позиції цього постачальника даватимуть статус «У наявності» (під дозакупівлю)."
            checked={shopEnabled}
            disabled={!canEdit || busy}
            onChange={(e) => setShopEnabled(e.currentTarget.checked)}
          />

          <SimpleGrid cols={{ base: 1, sm: 3 }} spacing="sm">
            <NumberInput
              size="xs"
              label="Мін. запас залишку"
              description="У наявності, якщо у прайсі ≥ N"
              min={0}
              decimalScale={3}
              value={minStockQuantity}
              disabled={!canEdit || busy}
              onChange={setMinStockQuantity}
            />
            <NumberInput
              size="xs"
              label="Термін актуальності прайсу (днів)"
              description="Автоматично вимикати застарілий прайс"
              placeholder="Без обмеження"
              min={1}
              max={3650}
              allowDecimal={false}
              value={freshnessDays}
              disabled={!canEdit || busy}
              onChange={setFreshnessDays}
            />
            <NumberInput
              size="xs"
              label="Термін поставки (днів)"
              description="Напр. 2 → «відправка 1–2 дн.»"
              placeholder="За глобальним шаблоном"
              min={1}
              max={365}
              allowDecimal={false}
              value={defaultLeadTimeDays}
              disabled={!canEdit || busy}
              onChange={setDefaultLeadTimeDays}
            />
          </SimpleGrid>

          {error && <Alert color="red">{error}</Alert>}

          {canEdit && dirty && (
            <Group justify="flex-end">
              <Button type="submit" size="xs" radius="xl" leftSection={<IconCheck size={14} />} loading={busy}>
                Зберегти налаштування
              </Button>
            </Group>
          )}
        </Stack>
      </form>
    </section>
  )
}

function OfferEditModal({
  partnerId,
  initial,
  onClose,
  onSaved,
}: {
  partnerId: string
  initial: SupplierOfferRow | null
  onClose: () => void
  onSaved: () => void
}) {
  const [productId, setProductId] = useState<string | null>(initial?.productId ?? null)
  const [selectedOption, setSelectedOption] = useState<ProductLookupOption | null>(
    initial
      ? {
          id: initial.productId,
          name: initial.productName,
          sku: initial.sku,
          barcode: initial.barcode,
          unit: initial.unit || 'шт',
          retailPrice: initial.retailPrice,
          lastPurchasePrice: initial.purchasePrice,
        }
      : null,
  )
  const [purchasePrice, setPurchasePrice] = useState<number | string>(initial?.purchasePrice ?? 0)
  const [stockQuantity, setStockQuantity] = useState<number | string>(initial?.stockQuantity ?? 0)
  const [supplierSku, setSupplierSku] = useState(initial?.supplierSku ?? '')
  const [leadTimeDays, setLeadTimeDays] = useState<number | string>(initial?.leadTimeDays ?? '')
  const [note, setNote] = useState(initial?.note ?? '')
  const [isDisabled, setIsDisabled] = useState(Boolean(initial?.isDisabled))
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')

  const searchProducts = useCallback(async (q: string, signal: AbortSignal) => {
    const res = await read<ProductLookupOption[]>(`products?search=${encodeURIComponent(q)}`, { signal })
    return res.response.ok && res.data ? res.data : []
  }, [])
  const productSearch = useAccountingAsyncSelect<ProductLookupOption>({
    search: searchProducts,
    minLength: 2,
    debounceMs: 250,
    enabled: !initial,
  })
  const options = useMemo(() => {
    const list = [...productSearch.items]
    if (selectedOption && !list.some((o) => o.id === selectedOption.id)) {
      list.unshift(selectedOption)
    }
    return list
  }, [productSearch.items, selectedOption])

  async function handleSubmit(e: FormEvent) {
    e.preventDefault()
    if (!productId) {
      setError('Оберіть товар із каталогу.')
      return
    }
    const priceNum = typeof purchasePrice === 'number' ? purchasePrice : Number(purchasePrice)
    const stockNum = typeof stockQuantity === 'number' ? stockQuantity : Number(stockQuantity)
    if (!Number.isFinite(priceNum) || priceNum < 0) {
      setError('Вкажіть коректну закупівельну ціну.')
      return
    }
    if (!Number.isFinite(stockNum) || stockNum < 0) {
      setError('Вкажіть коректний залишок постачальника.')
      return
    }
    const leadNum = leadTimeDays === '' ? null : Number(leadTimeDays)

    setBusy(true)
    setError('')
    try {
      const res = await save<SupplierOfferRow>(
        `partners/${partnerId}/offers`,
        {
          productId,
          purchasePrice: Math.round(priceNum * 100) / 100,
          stockQuantity: Math.round(stockNum * 1000) / 1000,
          supplierSku: supplierSku.trim() || null,
          leadTimeDays: leadNum != null && Number.isFinite(leadNum) && leadNum > 0 ? Math.round(leadNum) : null,
          note: note.trim() || null,
          isDisabled,
        },
        'PUT',
      )
      if (!res.response.ok) {
        setError(problemMessage(res.error, 'Не вдалося зберегти позицію прайсу.'))
        return
      }
      notifySuccess(initial ? 'Позицію прайсу оновлено.' : 'Позицію додано до прайсу постачальника.')
      onSaved()
    } catch {
      setError('Немає зв’язку із сервером.')
    } finally {
      setBusy(false)
    }
  }

  return (
    <Modal
      opened
      onClose={busy ? () => {} : onClose}
      title={initial ? `Редагування · ${initial.productName}` : 'Додати товар у прайс постачальника'}
      size="md"
    >
      <form onSubmit={handleSubmit}>
        <Stack gap="sm">
          {!initial && (
            <Select
              label="Товар із каталогу"
              placeholder="Почніть вводити назву, артикул або штрихкод…"
              searchable
              clearable
              filter={serverPassthroughFilter}
              rightSection={productSearch.loading ? <Loader size={14} /> : undefined}
              value={productId}
              searchValue={productSearch.searchValue}
              onSearchChange={productSearch.onSearchChange}
              data={options.map((o) => ({
                value: o.id,
                label: `${o.name} (${o.sku}${o.barcode ? ` · ${o.barcode}` : ''})`,
              }))}
              onChange={(val, item) => {
                setProductId(val)
                const picked = options.find((o) => o.id === val) ?? null
                setSelectedOption(picked)
                productSearch.markSelectedLabel(item?.label ?? null)
                if (picked?.lastPurchasePrice != null && (!purchasePrice || purchasePrice === 0)) {
                  setPurchasePrice(picked.lastPurchasePrice)
                }
              }}
              nothingFoundMessage={
                productSearch.loading
                  ? 'Пошук…'
                  : productSearch.searchValue.trim().length < 2
                    ? 'Введіть мінімум 2 символи'
                    : 'Нічого не знайдено'
              }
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
              label="Залишок у постачальника"
              min={0}
              decimalScale={3}
              value={stockQuantity}
              onChange={setStockQuantity}
              required
            />
          </Group>
          <Group grow>
            <TextInput
              label="Код / артикул постачальника"
              placeholder="Для майбутніх імпортів прайсу"
              maxLength={120}
              value={supplierSku}
              onChange={(e) => setSupplierSku(e.currentTarget.value)}
            />
            <NumberInput
              label="Термін поставки (днів)"
              placeholder="Напр. 1 або 2"
              min={1}
              max={365}
              allowDecimal={false}
              value={leadTimeDays}
              onChange={setLeadTimeDays}
            />
          </Group>
          <TextInput
            label="Примітка"
            placeholder="Напр. відвантаження бухтами по 100 м"
            maxLength={500}
            value={note}
            onChange={(e) => setNote(e.currentTarget.value)}
          />
          <Switch
            label="Враховувати позицію на сайті та під час дозакупівлі"
            checked={!isDisabled}
            onChange={(e) => setIsDisabled(!e.currentTarget.checked)}
          />
          {error && <Alert color="red">{error}</Alert>}
          <Group justify="flex-end" mt="xs">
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

function OfferImportModal({
  partnerId,
  onClose,
  onImported,
}: {
  partnerId: string
  onClose: () => void
  onImported: () => void
}) {
  const [file, setFile] = useState<File | null>(null)
  const [zeroMissing, setZeroMissing] = useState(false)
  const [defaultLeadTime, setDefaultLeadTime] = useState<number | string>('')
  const [preview, setPreview] = useState<SupplierOfferImportResult | null>(null)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')

  async function runImport(dryRun: boolean) {
    if (!file) {
      setError('Оберіть файл прайсу.')
      return
    }
    setBusy(true)
    setError('')
    try {
      const form = new FormData()
      form.append('file', file)
      const qs = new URLSearchParams({
        dryRun: String(dryRun),
        zeroMissing: String(zeroMissing),
      })
      if (defaultLeadTime !== '' && Number.isFinite(Number(defaultLeadTime))) {
        qs.set('defaultLeadTimeDays', String(Math.round(Number(defaultLeadTime))))
      }
      const res = await uploadForm<SupplierOfferImportResult>(`partners/${partnerId}/offers/import-file?${qs}`, form)
      if (!res.response.ok || !res.data) {
        setError(problemMessage(res.error, 'Не вдалося обробити файл прайсу.'))
        return
      }
      if (dryRun) {
        setPreview(res.data)
      } else {
        notifySuccess(`Прайс оновлено: знайдено ${res.data.matchedCount} позицій (нових ${res.data.createdCount}, оновлено ${res.data.updatedCount}).`)
        onImported()
      }
    } catch {
      setError('Немає зв’язку із сервером.')
    } finally {
      setBusy(false)
    }
  }

  return (
    <Modal
      opened
      onClose={busy ? () => {} : onClose}
      title={<MetricLabel icon={IconUpload}>Імпорт прайсу та залишків постачальника</MetricLabel>}
      size="xl"
    >
      <Stack gap="sm">
        <Text size="sm" c="dimmed">
          Підтримуються файли <strong>Excel (.xlsx)</strong>, <strong>CSV / TSV</strong> та <strong>XML / YML</strong> (Prom/Rozetka). Система автоматично знаходить колонки <em>Артикул / Код</em>, <em>Штрихкод</em>, <em>Ціна</em> та <em>Залишок</em> і зіставляє товари з нашим каталогом.
        </Text>

        <FileInput
          label="Файл прайсу"
          placeholder="Оберіть .xlsx, .csv, .tsv або .xml/.yml"
          accept=".xlsx,.csv,.tsv,.txt,.xml,.yml"
          value={file}
          onChange={(f) => {
            setFile(f)
            setPreview(null)
            setError('')
          }}
        />

        <Group gap="md" align="end" wrap="wrap">
          <NumberInput
            label="Термін поставки за замовчуванням (днів)"
            placeholder="Необов’язково"
            min={0}
            max={365}
            allowDecimal={false}
            w={240}
            value={defaultLeadTime}
            onChange={setDefaultLeadTime}
          />
          <Switch
            pb={6}
            label="Обнулити залишок позицій, яких немає в цьому файлі"
            checked={zeroMissing}
            onChange={(e) => {
              setZeroMissing(e.currentTarget.checked)
              setPreview(null)
            }}
          />
        </Group>

        {error && <Alert color="red">{error}</Alert>}

        {preview && (
          <Stack gap="xs">
            <Alert color={preview.matchedCount > 0 ? 'teal' : 'orange'} variant="light">
              Рядків у файлі: <strong>{preview.totalRows}</strong> · Зіставлено з каталогом: <strong>{preview.matchedCount}</strong>{' '}
              (нових: {preview.createdCount}, оновиться: {preview.updatedCount}
              {preview.zeroedCount > 0 ? `, обнулиться: ${preview.zeroedCount}` : ''}) · Не знайдено: <strong>{preview.unmatchedCount}</strong>
            </Alert>

            {preview.matchedPreview.length > 0 && (
              <details open>
                <summary style={{ cursor: 'pointer', fontWeight: 600, fontSize: 13 }}>
                  Попередній перегляд зіставлених ({preview.matchedPreview.length} з {preview.matchedCount})
                </summary>
                <Table striped verticalSpacing={4} mt="xs" fz="xs">
                  <Table.Thead>
                    <Table.Tr>
                      <Table.Th>Товар у каталозі</Table.Th>
                      <Table.Th>Збіг</Table.Th>
                      <Table.Th style={{ textAlign: 'right' }}>Закупівля</Table.Th>
                      <Table.Th style={{ textAlign: 'right' }}>Залишок</Table.Th>
                    </Table.Tr>
                  </Table.Thead>
                  <Table.Tbody>
                    {preview.matchedPreview.slice(0, 15).map((m) => (
                      <Table.Tr key={`${m.rowNumber}-${m.productId}`}>
                        <Table.Td>
                          {m.productName} <Text span c="dimmed">({m.sku})</Text>
                        </Table.Td>
                        <Table.Td>
                          <Badge size="xs" variant="light" color={m.isNew ? 'blue' : 'teal'}>
                            {m.matchedBy}
                          </Badge>
                        </Table.Td>
                        <Table.Td style={{ textAlign: 'right' }}>{formatPriceNum(m.purchasePrice)}</Table.Td>
                        <Table.Td style={{ textAlign: 'right' }}>{qtyFmt.format(m.stockQuantity)}</Table.Td>
                      </Table.Tr>
                    ))}
                  </Table.Tbody>
                </Table>
              </details>
            )}

            {preview.unmatchedPreview.length > 0 && (
              <details>
                <summary style={{ cursor: 'pointer', fontWeight: 600, fontSize: 13 }}>
                  Не знайдено в каталозі ({preview.unmatchedPreview.length} з {preview.unmatchedCount})
                </summary>
                <Table striped verticalSpacing={4} mt="xs" fz="xs">
                  <Table.Thead>
                    <Table.Tr>
                      <Table.Th>Рядок</Table.Th>
                      <Table.Th>Код / штрихкод</Table.Th>
                      <Table.Th>Назва у файлі</Table.Th>
                      <Table.Th>Причина</Table.Th>
                    </Table.Tr>
                  </Table.Thead>
                  <Table.Tbody>
                    {preview.unmatchedPreview.slice(0, 15).map((u) => (
                      <Table.Tr key={u.rowNumber}>
                        <Table.Td>{u.rowNumber}</Table.Td>
                        <Table.Td>{[u.code, u.barcode].filter(Boolean).join(' / ') || '—'}</Table.Td>
                        <Table.Td>{u.name || '—'}</Table.Td>
                        <Table.Td>{u.reason}</Table.Td>
                      </Table.Tr>
                    ))}
                  </Table.Tbody>
                </Table>
              </details>
            )}
          </Stack>
        )}

        <Group justify="flex-end" mt="xs">
          <Button variant="default" disabled={busy} onClick={onClose}>
            Закрити
          </Button>
          <Button
            variant="light"
            disabled={!file}
            loading={busy && !preview}
            onClick={() => void runImport(true)}
          >
            Перевірити файл
          </Button>
          {preview && (preview.matchedCount > 0 || preview.zeroedCount > 0) && (
            <Button
              leftSection={<IconPackage size={15} />}
              loading={busy}
              onClick={() => void runImport(false)}
            >
              Застосувати ({preview.matchedCount})
            </Button>
          )}
        </Group>
      </Stack>
    </Modal>
  )
}
