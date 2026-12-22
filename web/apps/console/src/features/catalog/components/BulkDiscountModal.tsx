import {
  Alert,
  Badge,
  Button,
  Checkbox,
  Group,
  NumberInput,
  Pagination,
  Select,
  SimpleGrid,
  Stack,
  Switch,
  Table,
  Text,
} from '@mantine/core'
import { IconCheck, IconPercentage } from '@tabler/icons-react'
import { useState } from 'react'
import { withCsrf } from '@/shared/api/csrf'
import { problemMessage } from '@/shared/api/problem'
import { AppDateInput } from '@/shared/ui/AppDateInput'
import { AppModal, AppModalFooter } from '@/shared/ui/AppModal'
import { notifyError, notifySuccess } from '@/shared/ui/notify'
import type { ConsoleCategory } from '../api/catalogApi'
import {
  applyBulkDiscount,
  previewBulkDiscount,
  type BulkDiscountPreview,
  type BulkDiscountPreviewItem,
  type BulkDiscountRequest,
  type PromotionCategoryRule,
} from '../api/promotionsApi'
import { CategoryTreePicker } from './CategoryTreePicker'
import '../pages/promotions-page.css'

type Props = {
  opened: boolean
  onClose: () => void
  categories: ConsoleCategory[]
  initialCategories?: PromotionCategoryRule[]
  initialProductIds?: string[]
  initialExcludedProductIds?: string[]
  onApplied?: () => void
}

const PAGE_SIZE = 100

function isEligible(item: BulkDiscountPreviewItem) {
  return item.status === 'apply' || item.status === 'clamped'
}

const ROUNDING_OPTIONS = [
  { value: 'int', label: 'До цілих (1 грн)' },
  { value: '5', label: 'До 5 грн' },
  { value: '10', label: 'До 10 грн' },
  { value: '9', label: 'До ...9 (199, 249)' },
  { value: 'none', label: 'Без округлення' },
]

const moneyFmt = new Intl.NumberFormat('uk-UA', { minimumFractionDigits: 0, maximumFractionDigits: 2 })

function fmtMoney(v: number | null | undefined) {
  return v == null ? '—' : `${moneyFmt.format(v)} ₴`
}

export function BulkDiscountModal({
  opened,
  onClose,
  categories,
  initialCategories = [],
  initialProductIds = [],
  initialExcludedProductIds = [],
  onApplied,
}: Props) {
  const [selectedCats, setSelectedCats] = useState<PromotionCategoryRule[]>(initialCategories)
  const [discountPercent, setDiscountPercent] = useState<number | string>(15)
  const [baseMode, setBaseMode] = useState<'compare_or_current' | 'current'>('compare_or_current')
  const [floorMode, setFloorMode] = useState<'markup' | 'margin' | 'none'>('markup')
  const [floorPercent, setFloorPercent] = useState<number | string>(25)
  const [floorAction, setFloorAction] = useState<'clamp' | 'skip'>('clamp')
  const [rounding, setRounding] = useState<'none' | 'int' | '5' | '10' | '9'>('int')
  const [saleUntil, setSaleUntil] = useState<string>('')
  const [onlyVisible, setOnlyVisible] = useState(true)
  const [onlyInStock, setOnlyInStock] = useState(false)

  const [preview, setPreview] = useState<BulkDiscountPreview | null>(null)
  const [excludedInPreview, setExcludedInPreview] = useState<Set<string>>(new Set())
  const [previewPage, setPreviewPage] = useState(1)
  const [loadingPreview, setLoadingPreview] = useState(false)
  const [applying, setApplying] = useState(false)
  const [error, setError] = useState<string | null>(null)

  // The parent may recreate its category array on each render. Reset only on opening.
  const [wasOpened, setWasOpened] = useState(opened)
  if (opened !== wasOpened) {
    setWasOpened(opened)
    if (opened) {
      setSelectedCats(initialCategories)
      setPreview(null)
      setExcludedInPreview(new Set())
      setPreviewPage(1)
      setError(null)
    }
  }

  function handleCategoriesChange(next: PromotionCategoryRule[]) {
    setSelectedCats(next)
    setPreview(null)
  }

  function buildRequest(override?: Partial<BulkDiscountRequest>): BulkDiscountRequest {
    const disc = Number(discountPercent)
    const floor = Number(floorPercent)
    return {
      categories: selectedCats,
      productIds: initialProductIds,
      excludedProductIds: initialExcludedProductIds,
      discountPercent: Number.isFinite(disc) ? disc : 0,
      baseMode,
      floorMode,
      floorPercent: floorMode === 'none' ? null : floor,
      floorAction,
      missingCostAction: 'skip',
      rounding,
      saleUntil: saleUntil.trim() || null,
      onlyVisible,
      onlyInStock,
      ...override,
    }
  }

  async function runPreview() {
    setPreview(null)
    setPreviewPage(1)
    if (floorMode !== 'none' && (String(floorPercent).trim() === '' || !Number.isFinite(Number(floorPercent)))) {
      setError('Укажіть мінімальну маржу або націнку.')
      return
    }
    setLoadingPreview(true)
    setError(null)
    try {
      const res = await withCsrf((headers) => previewBulkDiscount(headers, buildRequest()))
      if (res.error || !res.data) {
        setError(problemMessage(res.error, 'Не вдалося розрахувати знижки.'))
        return
      }
      if (res.data.truncated || res.data.items.length !== res.data.totalMatched) {
        setError('Отримано неповний розрахунок. Звузьте вибірку й повторіть перевірку.')
        return
      }
      setPreview(res.data)
    } finally {
      setLoadingPreview(false)
    }
  }

  async function handleApply() {
    if (busy || !preview || !selected.length) return
    setApplying(true)
    setError(null)
    try {
      const request = buildRequest({
        excludedProductIds: Array.from(new Set([...initialExcludedProductIds, ...excludedInPreview])),
        customPrices: Object.fromEntries(selected.map((item) => [item.productId, item.proposedPrice])),
      })
      const res = await withCsrf((headers) => applyBulkDiscount(headers, request))
      if (res.error || !res.data) {
        setPreview(null)
        setError(problemMessage(res.error, 'Не вдалося застосувати знижки.'))
        notifyError('Не вдалося застосувати знижки')
        return
      }
      notifySuccess(
        `Знижки застосовано: оновлено ${res.data.updated}` +
          (res.data.clamped > 0 ? ` (обмежено порогом: ${res.data.clamped})` : '') +
          (res.data.skipped > 0 ? `, пропущено: ${res.data.skipped}` : ''),
      )
      onApplied?.()
      onClose()
    } finally {
      setApplying(false)
    }
  }

  const hasScope = selectedCats.length > 0 || initialProductIds.length > 0
  const busy = loadingPreview || applying
  const eligible = preview?.items.filter(isEligible) ?? []
  const selected = eligible.filter((item) => !excludedInPreview.has(item.productId))
  const effectiveApplyCount = selected.length

  return (
    <AppModal
      opened={opened}
      onClose={() => { if (!busy) onClose() }}
      size="min(96vw, 1240px)"
      className="promo-wide-modal promo-discount-modal"
      title={
        <Group gap={8}>
          <IconPercentage size={18} stroke={1.9} />
          <span>{preview ? 'Перевірка цін' : 'Нова знижка'}</span>
        </Group>
      }
    >
      <Stack gap="sm">
        <div className="promo-wizard-top-grid" hidden={!!preview} inert={busy}>
          {/* Scope selection */}
          <div className="promo-wizard-block">
            <CategoryTreePicker
              categories={categories}
              value={selectedCats}
              onChange={handleCategoriesChange}
              label="Групи та підгрупи"
              maxHeight={200}
            />
            {initialProductIds.length > 0 ? (
              <Group gap={6} mt={6}>
                <Badge variant="light" color="teal" size="sm">
                  + вибрані окремі товари: {initialProductIds.length}
                </Badge>
              </Group>
            ) : null}
          </div>

          {/* Right column: parameters + margin/markup floor guard */}
          <Stack gap="xs">
            <SimpleGrid cols={{ base: 2, xs: 3 }} spacing="xs" className="promo-input-grid">
              <NumberInput
                size="xs"
                label="Знижка, %"
                value={discountPercent}
                min={0.1}
                max={95}
                decimalScale={1}
                suffix="%"
                onChange={(v) => {
                  setDiscountPercent(v)
                  setPreview(null)
                }}
              />
              <Select
                size="xs"
                label="Округлення"
                value={rounding}
                data={ROUNDING_OPTIONS}
                onChange={(v) => {
                  if (v) setRounding(v as typeof rounding)
                  setPreview(null)
                }}
              />
              <div className="promo-full-input">
                <AppDateInput
                  label="Діє до включно"
                  value={saleUntil}
                  onChange={(v) => {
                    setSaleUntil(v)
                    setPreview(null)
                  }}
                />
              </div>
            </SimpleGrid>

            <div className="promo-wizard-block">
              <SimpleGrid cols={{ base: 2, xs: 3 }} spacing="xs" className="promo-input-grid" style={{ alignItems: 'end' }}>
                <Select
                  label="Захист ціни"
                  size="xs"
                  allowDeselect={false}
                  value={floorMode}
                  data={[
                    { value: 'markup', label: 'Націнка' },
                    { value: 'margin', label: 'Маржа' },
                    { value: 'none', label: 'Без порогу' },
                  ]}
                  onChange={(v) => {
                    if (v) setFloorMode(v as typeof floorMode)
                    setPreview(null)
                  }}
                />
                <NumberInput
                  size="xs"
                  label="Мінімум, %"
                  disabled={floorMode === 'none'}
                  value={floorPercent}
                  min={0}
                  max={floorMode === 'margin' ? 98.9 : 1000}
                  decimalScale={1}
                  suffix="%"
                  onChange={(v) => {
                    setFloorPercent(v)
                    setPreview(null)
                  }}
                />
                <Select
                  size="xs"
                  className="promo-full-input"
                  label="Нижче порогу"
                  disabled={floorMode === 'none'}
                  value={floorAction}
                  data={[
                    { value: 'clamp', label: 'Обмежити знижку' },
                    { value: 'skip', label: 'Пропустити' },
                  ]}
                  onChange={(v) => {
                    if (v) {
                      setFloorAction(v as 'clamp' | 'skip')
                    }
                  }}
                />
              </SimpleGrid>

              <SimpleGrid cols={{ base: 1, xs: 2 }} spacing="xs" mt="xs" style={{ alignItems: 'center' }}>
                <Text size="xs" c={floorMode === 'none' ? 'red' : 'dimmed'}>
                  {floorMode === 'none'
                    ? 'Поріг вимкнено. Ціна може бути нижчою за закупівельну.'
                    : 'Товари без закупівельної ціни буде пропущено.'}
                </Text>
                <Select
                  size="xs"
                  label="Від якої ціни"
                  value={baseMode}
                  data={[
                    { value: 'compare_or_current', label: 'Від ціни до знижки' },
                    { value: 'current', label: 'Від поточної ціни' },
                  ]}
                  onChange={(v) => {
                    if (v) setBaseMode(v as typeof baseMode)
                    setPreview(null)
                  }}
                />
              </SimpleGrid>

              <Group gap="xs" mt="xs">
                <Switch
                  size="xs"
                  label="Видимі на сайті"
                  checked={onlyVisible}
                  onChange={(e) => {
                    setOnlyVisible(e.currentTarget.checked)
                    setPreview(null)
                  }}
                />
                <Switch
                  size="xs"
                  label="У наявності"
                  checked={onlyInStock}
                  onChange={(e) => {
                    setOnlyInStock(e.currentTarget.checked)
                    setPreview(null)
                  }}
                />
              </Group>
            </div>
          </Stack>
        </div>

        {error ? (
          <Alert color="red" variant="light" title="Помилка">
            {error}
          </Alert>
        ) : null}

        {/* Preview section */}
        {preview ? (
          <Stack gap="xs">
            <div className="promo-preview-summary">
              <strong>Знижка {discountPercent}% {baseMode === 'current' ? 'від поточної ціни' : 'від ціни до знижки'}</strong>
              {floorMode === 'none'
                ? <Text size="xs" c="red">Без захисту ціни</Text>
                : <span>{floorMode === 'margin' ? 'Маржа' : 'Націнка'} ≥ {floorPercent}%</span>}
              <span>{saleUntil ? `До ${saleUntil.split('-').reverse().join('.')} включно` : 'Без дати завершення'}</span>
            </div>
            <Group gap={6} wrap="wrap" className="promo-counts">
              <span>Усього {preview.totalMatched}</span>
              <Badge variant="light" color="green" size="sm">Повна знижка {preview.willApplyFull}</Badge>
              {preview.willClampToFloor > 0 && (
                <Badge variant="light" color="orange" size="sm">Обмежено {preview.willClampToFloor}</Badge>
              )}
              {preview.willSkipFloor > 0 && (
                <Badge variant="light" color="red" size="sm">Нижче порогу {preview.willSkipFloor}</Badge>
              )}
              {preview.willSkipNoCost > 0 && (
                <Badge variant="light" color="yellow" size="sm">Без закупівельної ціни {preview.willSkipNoCost}</Badge>
              )}
              {preview.willSkipUnchanged + preview.willSkipZeroPrice > 0 && (
                <Badge variant="default" size="sm">Без змін {preview.willSkipUnchanged + preview.willSkipZeroPrice}</Badge>
              )}
            </Group>
            <Group justify="space-between" gap="xs">
              <Text size="xs" fw={600}>
                Вибрано {selected.length} із {eligible.length} на всіх сторінках
              </Text>
              {preview.items.length > PAGE_SIZE ? (
                <Pagination
                  size="xs"
                  siblings={0}
                  total={Math.ceil(preview.items.length / PAGE_SIZE)}
                  value={previewPage}
                  onChange={setPreviewPage}
                  disabled={busy}
                />
              ) : null}
            </Group>
            <div key={previewPage} className="promo-preview-scroll" inert={busy}>
              <Table className="promo-table" striped={false} highlightOnHover>
                <Table.Thead>
                  <Table.Tr>
                    <Table.Th style={{ width: 28 }}>
                      <Checkbox
                        size="xs"
                        aria-label="Вибрати всі доступні товари на всіх сторінках"
                        disabled={!eligible.length}
                        checked={eligible.length > 0 && selected.length === eligible.length}
                        indeterminate={selected.length > 0 && selected.length < eligible.length}
                        onChange={(event) => {
                          setExcludedInPreview(event.currentTarget.checked
                            ? new Set()
                            : new Set(eligible.map((item) => item.productId)))
                        }}
                      />
                    </Table.Th>
                    <Table.Th>Товар</Table.Th>
                    <Table.Th style={{ textAlign: 'right' }}>Закупівля</Table.Th>
                    <Table.Th style={{ textAlign: 'right' }}>Зараз</Table.Th>
                    <Table.Th style={{ textAlign: 'right' }}>Стане</Table.Th>
                    <Table.Th style={{ textAlign: 'right' }}>Знижка</Table.Th>
                    <Table.Th style={{ textAlign: 'right' }}>{floorMode === 'margin' ? 'Маржа' : 'Націнка'}</Table.Th>
                    <Table.Th>Статус</Table.Th>
                  </Table.Tr>
                </Table.Thead>
                <Table.Tbody>
                  {preview.items.slice((previewPage - 1) * PAGE_SIZE, previewPage * PAGE_SIZE).map((item) => {
                    const canToggle = isEligible(item)
                    const checked = canToggle && !excludedInPreview.has(item.productId)
                    const shownDiscPct = item.effectiveDiscountPct
                    const profitPct = floorMode === 'margin' ? item.resultMarginPct : item.resultMarkupPct
                    return (
                      <Table.Tr key={item.productId} data-warn={item.warning ? 'true' : undefined}>
                        <Table.Td>
                          <Checkbox
                            size="xs"
                            aria-label={`Вибрати ${item.name}`}
                            disabled={!canToggle}
                            checked={checked}
                            onChange={(e) => {
                              const next = new Set(excludedInPreview)
                              if (e.currentTarget.checked) next.delete(item.productId)
                              else next.add(item.productId)
                              setExcludedInPreview(next)
                            }}
                          />
                        </Table.Td>
                        <Table.Td>
                          <div className="promo-prod-name">{item.name}</div>
                          <div className="promo-prod-sub">{item.sku}{item.categoryName ? ` · ${item.categoryName}` : ''}</div>
                        </Table.Td>
                        <Table.Td className="promo-num" data-label="Закупівля">{fmtMoney(item.lastPurchasePrice)}</Table.Td>
                        <Table.Td className="promo-num" data-label="Зараз">
                          {fmtMoney(item.currentPrice)}
                          {item.currentOldPrice != null && (
                            <div className="promo-prod-sub"><s>{fmtMoney(item.currentOldPrice)}</s></div>
                          )}
                        </Table.Td>
                        <Table.Td className="promo-num" data-label="Стане">
                          <strong>{fmtMoney(item.proposedPrice)}</strong>
                        </Table.Td>
                        <Table.Td className="promo-num" data-label="Знижка">
                          {shownDiscPct != null ? (
                            <Badge size="xs" variant="light" color={item.status === 'clamped' ? 'orange' : 'green'}>
                              −{shownDiscPct}%
                            </Badge>
                          ) : '—'}
                        </Table.Td>
                        <Table.Td className="promo-num" data-label={floorMode === 'margin' ? 'Маржа' : 'Націнка'}>
                          {profitPct != null ? `${profitPct}%` : '—'}
                        </Table.Td>
                        <Table.Td className="promo-status">
                          {item.warning ? (
                            <span className="promo-warn-text">{item.warning}</span>
                          ) : (
                            <Badge size="xs" variant="light" color="green">ОК</Badge>
                          )}
                        </Table.Td>
                      </Table.Tr>
                    )
                  })}
                </Table.Tbody>
              </Table>
            </div>
          </Stack>
        ) : null}

        <AppModalFooter>
          {!preview && (
            <Button variant="default" size="xs" onClick={onClose} disabled={busy}>
              Закрити
            </Button>
          )}
          <Button
            variant={preview ? 'default' : 'filled'}
            size="xs"
            disabled={!hasScope || busy}
            loading={loadingPreview}
            onClick={() => preview ? setPreview(null) : void runPreview()}
          >
            {preview ? 'Змінити умови' : 'Розрахувати'}
          </Button>
          {preview && effectiveApplyCount > 0 ? (
            <Button
              size="xs"
              disabled={busy}
              color="green"
              leftSection={<IconCheck size={14} />}
              loading={applying}
              onClick={() => void handleApply()}
            >
              Застосувати ({effectiveApplyCount})
            </Button>
          ) : null}
        </AppModalFooter>
      </Stack>
    </AppModal>
  )
}
