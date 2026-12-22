import {
  Alert,
  Badge,
  Button,
  Checkbox,
  Group,
  NumberInput,
  SegmentedControl,
  Select,
  SimpleGrid,
  Stack,
  Switch,
  Table,
  Text,
  Tooltip,
} from '@mantine/core'
import { IconAlertTriangle, IconCheck, IconPercentage } from '@tabler/icons-react'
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

const ROUNDING_OPTIONS = [
  { value: 'int', label: 'До цілих (1 грн)' },
  { value: '5', label: 'До 5 грн' },
  { value: '10', label: 'До 10 грн' },
  { value: '9', label: 'До ...9 (199, 249)' },
  { value: 'none', label: 'Без округлення' },
]

const moneyFmt = new Intl.NumberFormat('uk-UA', { minimumFractionDigits: 2, maximumFractionDigits: 2 })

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
  const [missingCostAction, setMissingCostAction] = useState<'skip' | 'apply'>('skip')
  const [rounding, setRounding] = useState<'none' | 'int' | '5' | '10' | '9'>('int')
  const [saleUntil, setSaleUntil] = useState<string>('')
  const [onlyVisible, setOnlyVisible] = useState(true)
  const [onlyInStock, setOnlyInStock] = useState(false)

  const [preview, setPreview] = useState<BulkDiscountPreview | null>(null)
  const [excludedInPreview, setExcludedInPreview] = useState<Set<string>>(new Set())
  const [customPrices, setCustomPrices] = useState<Record<string, number>>({})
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
      setCustomPrices({})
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
    const mergedExcl = Array.from(new Set([...initialExcludedProductIds, ...Array.from(excludedInPreview)]))
    return {
      categories: selectedCats,
      productIds: initialProductIds,
      excludedProductIds: mergedExcl,
      discountPercent: Number.isFinite(disc) ? disc : 0,
      baseMode,
      floorMode,
      floorPercent: floorMode === 'none' ? null : Number.isFinite(floor) ? floor : 25,
      floorAction,
      missingCostAction,
      rounding,
      saleUntil: saleUntil.trim() || null,
      onlyVisible,
      onlyInStock,
      customPrices: Object.keys(customPrices).length > 0 ? customPrices : undefined,
      ...override,
    }
  }

  async function runPreview(override?: Partial<BulkDiscountRequest>) {
    setLoadingPreview(true)
    setError(null)
    try {
      const res = await withCsrf((headers) => previewBulkDiscount(headers, buildRequest(override)))
      if (res.error || !res.data) {
        setError(problemMessage(res.error, 'Не вдалося розрахувати знижки.'))
        return
      }
      setPreview(res.data)
    } finally {
      setLoadingPreview(false)
    }
  }

  async function handleApply() {
    setApplying(true)
    setError(null)
    try {
      const res = await withCsrf((headers) => applyBulkDiscount(headers, buildRequest()))
      if (res.error || !res.data) {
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
  const warningCount = preview
    ? preview.willClampToFloor + preview.willSkipFloor + preview.willSkipNoCost
    : 0
  const forcedCount = preview
    ? preview.items.filter((i) => i.status !== 'apply' && i.status !== 'clamped' && customPrices[i.productId] != null).length
    : 0
  const effectiveApplyCount = preview
    ? Math.max(
        0,
        preview.willApplyTotal
          - preview.items.filter((i) => excludedInPreview.has(i.productId) && (i.status === 'apply' || i.status === 'clamped')).length
          + forcedCount,
      )
    : 0

  function computeManualDiscountedPrice(base: number): number {
    const disc = Number(discountPercent)
    const raw = base * (1 - (Number.isFinite(disc) ? disc : 0) / 100)
    const clamped = Math.max(0.01, raw)
    switch (rounding) {
      case 'int':
        return Math.round(clamped)
      case '5':
        return Math.max(1, Math.round(clamped / 5) * 5)
      case '10':
        return Math.max(1, Math.round(clamped / 10) * 10)
      case '9': {
        const r10 = Math.round(clamped / 10) * 10
        return r10 >= 10 ? r10 - 1 : Math.max(1, Math.round(clamped))
      }
      default:
        return Math.round(clamped * 100) / 100
    }
  }

  return (
    <AppModal
      opened={opened}
      onClose={onClose}
      size="94vw"
      className="promo-wide-modal"
      title={
        <Group gap={8}>
          <IconPercentage size={18} stroke={1.9} />
          <span>Масова знижка на групу / підгрупу з контролем маржі</span>
        </Group>
      }
    >
      <Stack gap="sm">
        <div className="promo-wizard-top-grid">
          {/* Scope selection */}
          <div className="promo-wizard-block">
            <CategoryTreePicker
              categories={categories}
              value={selectedCats}
              onChange={handleCategoriesChange}
              label="Групи та підгрупи товарів"
              maxHeight={225}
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
            <SimpleGrid cols={{ base: 1, sm: 3 }} spacing="xs">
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
                label="Округлення ціни"
                value={rounding}
                data={ROUNDING_OPTIONS}
                onChange={(v) => {
                  if (v) setRounding(v as typeof rounding)
                  setPreview(null)
                }}
              />
              <AppDateInput
                label="Акція діє до (необов’язково)"
                value={saleUntil}
                onChange={(v) => setSaleUntil(v)}
              />
            </SimpleGrid>

            <div className="promo-wizard-block">
              <SimpleGrid cols={{ base: 1, sm: 3 }} spacing="xs" style={{ alignItems: 'end' }}>
                <div>
                  <Text size="xs" fw={600} mb={4}>Захист прибутковості</Text>
                  <SegmentedControl
                    fullWidth
                    size="xs"
                    value={floorMode}
                    data={[
                      { value: 'markup', label: 'Націнка ≥' },
                      { value: 'margin', label: 'Маржа ≥' },
                      { value: 'none', label: 'Без порогу' },
                    ]}
                    onChange={(v) => {
                      setFloorMode(v as typeof floorMode)
                      setPreview(null)
                    }}
                  />
                </div>
                <NumberInput
                  size="xs"
                  label={floorMode === 'margin' ? 'Мінімальна маржа, %' : 'Мінімальна націнка, %'}
                  disabled={floorMode === 'none'}
                  value={floorPercent}
                  min={0}
                  max={floorMode === 'margin' ? 98 : 1000}
                  decimalScale={1}
                  suffix="%"
                  onChange={(v) => {
                    setFloorPercent(v)
                    setPreview(null)
                  }}
                />
                <Select
                  size="xs"
                  label="Якщо знижка пробиває поріг"
                  disabled={floorMode === 'none'}
                  value={floorAction}
                  data={[
                    { value: 'clamp', label: 'Обмежити знижку до порогу' },
                    { value: 'skip', label: 'Пропустити такий товар' },
                  ]}
                  onChange={(v) => {
                    if (v) {
                      setFloorAction(v as 'clamp' | 'skip')
                      if (preview) void runPreview({ floorAction: v as 'clamp' | 'skip' })
                    }
                  }}
                />
              </SimpleGrid>

              <SimpleGrid cols={{ base: 1, sm: 2 }} spacing="xs" mt="xs">
                <Select
                  size="xs"
                  label="Якщо немає закупівельної ціни"
                  disabled={floorMode === 'none'}
                  value={missingCostAction}
                  data={[
                    { value: 'skip', label: 'Пропустити (безпечно)' },
                    { value: 'apply', label: 'Застосувати без перевірки' },
                  ]}
                  onChange={(v) => {
                    if (v) {
                      setMissingCostAction(v as 'skip' | 'apply')
                      if (preview) void runPreview({ missingCostAction: v as 'skip' | 'apply' })
                    }
                  }}
                />
                <Select
                  size="xs"
                  label="База для розрахунку знижки"
                  value={baseMode}
                  data={[
                    { value: 'compare_or_current', label: 'Від старої ціни (не накладати знижку на знижку)' },
                    { value: 'current', label: 'Від поточної ціни' },
                  ]}
                  onChange={(v) => {
                    if (v) setBaseMode(v as typeof baseMode)
                    setPreview(null)
                  }}
                />
              </SimpleGrid>

              <Group gap="md" mt="xs">
                <Switch
                  size="xs"
                  label="Лише видимі на сайті"
                  checked={onlyVisible}
                  onChange={(e) => {
                    setOnlyVisible(e.currentTarget.checked)
                    setPreview(null)
                  }}
                />
                <Switch
                  size="xs"
                  label="Лише в наявності"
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
            <Group gap={6} wrap="wrap">
              <Badge variant="default" size="sm">Усього знайдено: {preview.totalMatched}</Badge>
              <Badge variant="light" color="green" size="sm">Повна знижка: {preview.willApplyFull}</Badge>
              {preview.willClampToFloor > 0 ? (
                <Badge variant="light" color="orange" size="sm">Обмежено порогом: {preview.willClampToFloor}</Badge>
              ) : null}
              {preview.willSkipFloor > 0 ? (
                <Badge variant="light" color="red" size="sm">Пропущено (поріг): {preview.willSkipFloor}</Badge>
              ) : null}
              {preview.willSkipNoCost > 0 ? (
                <Badge variant="light" color="yellow" size="sm">Без закупки: {preview.willSkipNoCost}</Badge>
              ) : null}
            </Group>

            {warningCount > 0 ? (
              <div className="promo-warn-bar" role="status">
                <div className="promo-warn-bar-text">
                  <IconAlertTriangle size={15} stroke={2} />
                  <span>
                    Попередження по <strong>{warningCount}</strong> позиціях ({floorMode === 'margin' ? 'маржа' : 'націнка'} ≥ {floorPercent}%)
                  </span>
                </div>
                <div className="promo-warn-bar-actions">
                  <Button
                    size="compact-xs"
                    variant={floorAction === 'clamp' ? 'filled' : 'default'}
                    onClick={() => {
                      setFloorAction('clamp')
                      void runPreview({ floorAction: 'clamp' })
                    }}
                  >
                    Обмежити до {floorPercent}%
                  </Button>
                  <Button
                    size="compact-xs"
                    variant={floorAction === 'skip' ? 'filled' : 'default'}
                    onClick={() => {
                      setFloorAction('skip')
                      void runPreview({ floorAction: 'skip' })
                    }}
                  >
                    Пропустити
                  </Button>
                  {preview.willSkipNoCost > 0 ? (
                    <Button
                      size="compact-xs"
                      variant="default"
                      onClick={() => {
                        setMissingCostAction('apply')
                        setCustomPrices({})
                        void runPreview({ missingCostAction: 'apply', customPrices: undefined })
                      }}
                    >
                      Застосувати без закупки ({preview.willSkipNoCost})
                    </Button>
                  ) : null}
                </div>
              </div>
            ) : null}

            <div className="promo-preview-scroll">
              <Table className="promo-table" striped={false} highlightOnHover>
                <Table.Thead>
                  <Table.Tr>
                    <Table.Th style={{ width: 28 }}>
                      <Checkbox
                        size="xs"
                        aria-label="Вибрати всі в прев’ю"
                        checked={
                          preview.items.some((i) => i.status !== 'skipped_zero_price') &&
                          preview.items
                            .filter((i) => i.status !== 'skipped_zero_price')
                            .every((i) =>
                              i.status === 'apply' || i.status === 'clamped'
                                ? !excludedInPreview.has(i.productId)
                                : customPrices[i.productId] != null,
                            )
                        }
                        indeterminate={(() => {
                          const selectable = preview.items.filter((i) => i.status !== 'skipped_zero_price')
                          const checkedCnt = selectable.filter((i) =>
                            i.status === 'apply' || i.status === 'clamped'
                              ? !excludedInPreview.has(i.productId)
                              : customPrices[i.productId] != null,
                          ).length
                          return checkedCnt > 0 && checkedCnt < selectable.length
                        })()}
                        onChange={(e) => {
                          const checkAll = e.currentTarget.checked
                          const selectable = preview.items.filter((i) => i.status !== 'skipped_zero_price')
                          if (checkAll) {
                            setExcludedInPreview(new Set())
                            const nextCustom: Record<string, number> = { ...customPrices }
                            for (const item of selectable) {
                              if (item.status !== 'apply' && item.status !== 'clamped') {
                                const base = item.proposedOldPrice ?? item.currentPrice
                                if (base > 0) nextCustom[item.productId] = computeManualDiscountedPrice(base)
                              }
                            }
                            setCustomPrices(nextCustom)
                          } else {
                            const actionableIds = selectable
                              .filter((i) => i.status === 'apply' || i.status === 'clamped')
                              .map((i) => i.productId)
                            setExcludedInPreview(new Set(actionableIds))
                            setCustomPrices({})
                          }
                        }}
                      />
                    </Table.Th>
                    <Table.Th>Товар</Table.Th>
                    <Table.Th style={{ textAlign: 'right' }}>Закупка</Table.Th>
                    <Table.Th style={{ textAlign: 'right' }}>Було</Table.Th>
                    <Table.Th style={{ textAlign: 'right' }}>Стане</Table.Th>
                    <Table.Th style={{ textAlign: 'right' }}>Знижка</Table.Th>
                    <Table.Th style={{ textAlign: 'right' }}>{floorMode === 'margin' ? 'Маржа' : 'Націнка'}</Table.Th>
                    <Table.Th>Статус / Попередження</Table.Th>
                  </Table.Tr>
                </Table.Thead>
                <Table.Tbody>
                  {preview.items.map((item) => {
                    const isDefaultActionable = item.status === 'apply' || item.status === 'clamped'
                    const canToggle = item.status !== 'skipped_zero_price'
                    const forcedPrice = customPrices[item.productId]
                    const checked = isDefaultActionable
                      ? !excludedInPreview.has(item.productId)
                      : forcedPrice != null
                    const basePrice = item.proposedOldPrice ?? item.currentPrice
                    const shownNextPrice = forcedPrice ?? item.proposedPrice
                    const shownDiscPct =
                      forcedPrice != null && basePrice > 0
                        ? Math.round(((basePrice - forcedPrice) / basePrice) * 1000) / 10
                        : item.effectiveDiscountPct
                    const profitPct = floorMode === 'margin' ? item.resultMarginPct : item.resultMarkupPct
                    return (
                      <Table.Tr key={item.productId} data-warn={item.warning && forcedPrice == null ? 'true' : undefined}>
                        <Table.Td>
                          <Checkbox
                            size="xs"
                            disabled={!canToggle}
                            checked={checked}
                            onChange={(e) => {
                              const nextChecked = e.currentTarget.checked
                              if (isDefaultActionable) {
                                const next = new Set(excludedInPreview)
                                if (nextChecked) next.delete(item.productId)
                                else next.add(item.productId)
                                setExcludedInPreview(next)
                              } else {
                                setCustomPrices((prev) => {
                                  const next = { ...prev }
                                  if (nextChecked && basePrice > 0) {
                                    next[item.productId] = computeManualDiscountedPrice(basePrice)
                                  } else {
                                    delete next[item.productId]
                                  }
                                  return next
                                })
                              }
                            }}
                          />
                        </Table.Td>
                        <Table.Td>
                          <div className="promo-prod-name">{item.name}</div>
                          <div className="promo-prod-sub">{item.sku}{item.categoryName ? ` · ${item.categoryName}` : ''}</div>
                        </Table.Td>
                        <Table.Td className="promo-num">{fmtMoney(item.lastPurchasePrice)}</Table.Td>
                        <Table.Td className="promo-num">{fmtMoney(basePrice)}</Table.Td>
                        <Table.Td className="promo-num">
                          <strong>{fmtMoney(shownNextPrice)}</strong>
                        </Table.Td>
                        <Table.Td className="promo-num">
                          {shownDiscPct != null ? (
                            <Badge size="xs" variant="light" color={item.status === 'clamped' ? 'orange' : 'green'}>
                              −{shownDiscPct}%
                            </Badge>
                          ) : '—'}
                        </Table.Td>
                        <Table.Td className="promo-num">
                          {profitPct != null ? `${profitPct}%` : '—'}
                        </Table.Td>
                        <Table.Td>
                          {forcedPrice != null ? (
                            <Badge size="xs" variant="light" color="teal">Обрано вручну</Badge>
                          ) : item.warning ? (
                            <Tooltip label={item.warning} multiline maw={320}>
                              <span className="promo-warn-text">{item.warning}</span>
                            </Tooltip>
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
            {preview.truncated ? (
              <Text size="xs" c="dimmed">
                У таблиці показано перші {preview.items.length} позицій із {preview.totalMatched} (проблемні показані вгорі). Застосування охопить усі {effectiveApplyCount} позицій.
              </Text>
            ) : null}
          </Stack>
        ) : null}

        <AppModalFooter>
          <Button variant="default" size="xs" onClick={onClose} disabled={applying}>
            Закрити
          </Button>
          <Button
            variant={preview ? 'default' : 'filled'}
            size="xs"
            disabled={!hasScope || applying}
            loading={loadingPreview}
            onClick={() => void runPreview()}
          >
            {preview ? 'Перерахувати' : 'Розрахувати і перевірити'}
          </Button>
          {preview && effectiveApplyCount > 0 ? (
            <Button
              size="xs"
              color="green"
              leftSection={<IconCheck size={14} />}
              loading={applying}
              onClick={() => void handleApply()}
            >
              Застосувати знижку ({effectiveApplyCount})
            </Button>
          ) : null}
        </AppModalFooter>
      </Stack>
    </AppModal>
  )
}
