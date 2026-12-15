import { ProductCode } from '@/shared/ui/ProductCode'
import { safeHttpUrl } from '@polivalko/shared/lib/safe-url'
import {
  ActionIcon,
  Alert,
  Badge,
  Button,
  Checkbox,
  CloseButton,
  Group,
  Loader,
  Popover,
  SegmentedControl,
  Select,
  Stack,
  Text,
  Textarea,
  TextInput,
} from '@mantine/core'
import {
  IconCheck,
  IconExternalLink,
  IconLinkPlus,
  IconRadar,
  IconSearch,
  IconSwitchHorizontal,
  IconX,
} from '@tabler/icons-react'
import { useCallback, useMemo, useState } from 'react'
import { compareSortableValues, searchRecords, ukCompare } from '@polivalko/shared/lib/searchEngine'
import { problemMessage } from '@/shared/api/problem'
import { createSmartOptionsFilter, smartOptionsFilter, useAsyncSelectSearch } from '@/shared/lib/smartSelect'
import { AppEditorModal } from '@/shared/ui/AppEditorModal'
import { notifySuccess } from '@/shared/ui/notify'
import {
  discoverCompetitorMatches,
  saveBulkCompetitorLinks,
  searchCatalogProducts,
} from '../api/priceBenchmarksApi'
import type {
  CatalogCategoryDto,
  CatalogProductListItemDto,
  DiscoveredCatalogMatchDto,
  PriceBenchmarkSiteDto,
  ProductMatchCandidateDto,
} from '../api/types'
import { formatMoneyCompact } from '../lib/formulaEngine'
import { buildCategoryFilterMeta, buildCategoryOptions } from '../lib/tableLayout'

type AssignedProduct = {
  productId: string
  sku: string
  name: string
  currentPrice: number
  confidence: number
  matchReason: string
}

function ProductAssignPopover({
  candidates,
  assigned,
  onAssign,
}: {
  candidates: readonly ProductMatchCandidateDto[]
  assigned: AssignedProduct | null
  onAssign: (next: AssignedProduct | null) => void
}) {
  const [opened, setOpened] = useState(false)
  const searchProducts = useCallback(async (q: string, signal: AbortSignal) => {
    const res = await searchCatalogProducts(q, signal)
    return res.data?.items ?? []
  }, [])
  const catalogSearch = useAsyncSelectSearch<CatalogProductListItemDto>({
    search: searchProducts,
    debounceMs: 250,
    minLength: 1,
    fetchWhenEmpty: true,
    enabled: opened,
  })

  return (
    <Popover opened={opened} onChange={setOpened} position="bottom-start" width={380} shadow="md" withinPortal>
      <Popover.Target>
        <Button
          size="compact-xs"
          variant="light"
          color={assigned ? 'gray' : 'brand'}
          leftSection={<IconSwitchHorizontal size={12} />}
          onClick={() => setOpened((prev) => !prev)}
        >
          {assigned ? 'Змінити' : 'Підібрати товар'}
        </Button>
      </Popover.Target>
      <Popover.Dropdown>
        <Stack gap={8}>
          <TextInput
            size="xs"
            placeholder="Пошук у нашому каталозі за назвою або артикулом…"
            leftSection={<IconSearch size={13} />}
            rightSection={
              catalogSearch.loading ? (
                <Loader size={12} />
              ) : catalogSearch.query ? (
                <CloseButton
                  size="xs"
                  aria-label="Очистити пошук"
                  onClick={() => catalogSearch.onSearchChange('')}
                />
              ) : null
            }
            value={catalogSearch.query}
            onChange={(e) => catalogSearch.onSearchChange(e.currentTarget.value)}
          />

          {candidates.length > 0 && !catalogSearch.query.trim() ? (
            <div>
              <Text size="xs" fw={700} c="dimmed" mb={4}>
                Автоматичні кандидати
              </Text>
              <div className="pb-candidate-list">
                {candidates.map((cand) => (
                  <button
                    key={cand.productId}
                    type="button"
                    className="pb-candidate-option"
                    onClick={() => {
                      onAssign(cand)
                      setOpened(false)
                    }}
                  >
                    <div className="pb-candidate-option-main">
                      <strong>{cand.name}</strong>
                      <span>
                        <ProductCode id={cand.productId} />Арт. {cand.sku} · {formatMoneyCompact(cand.currentPrice)} · {cand.matchReason}
                      </span>
                    </div>
                    <Badge size="xs" color={cand.confidence >= 0.75 ? 'brand' : 'yellow'}>
                      {Math.round(cand.confidence * 100)}%
                    </Badge>
                  </button>
                ))}
              </div>
            </div>
          ) : null}

          <div>
            <Text size="xs" fw={700} c="dimmed" mb={4}>
              Товари каталогу
            </Text>
            <div className="pb-candidate-list">
              {catalogSearch.items.map((hit) => {
                const hitPrice = Number(String(hit.price.value).replace(',', '.')) || 0
                const hitTitle = hit.displayName || hit.name
                return (
                  <button
                    key={hit.id}
                    type="button"
                    className="pb-candidate-option"
                    onClick={() => {
                      onAssign({
                        productId: hit.id,
                        sku: hit.sku,
                        name: hitTitle,
                        currentPrice: hitPrice,
                        confidence: 1,
                        matchReason: 'Обрано вручну',
                      })
                      setOpened(false)
                    }}
                  >
                    <div className="pb-candidate-option-main">
                      <strong>{hitTitle}</strong>
                      <span>
                        <ProductCode id={hit.id} />Арт. {hit.sku} · {formatMoneyCompact(hitPrice)}
                      </span>
                    </div>
                  </button>
                )
              })}
              {catalogSearch.error ? (
                <Text size="xs" c="red" py={6} ta="center">
                  {catalogSearch.error}
                </Text>
              ) : !catalogSearch.loading && catalogSearch.items.length === 0 ? (
                <Text size="xs" c="dimmed" py={6} ta="center">
                  Нічого не знайдено
                </Text>
              ) : null}
            </div>
          </div>

          {assigned ? (
            <Button
              size="xs"
              variant="subtle"
              color="red"
              leftSection={<IconX size={13} />}
              onClick={() => {
                onAssign(null)
                setOpened(false)
              }}
            >
              Зняти відповідність
            </Button>
          ) : null}
        </Stack>
      </Popover.Dropdown>
    </Popover>
  )
}

export type BulkMatcherModalProps = {
  opened: boolean
  workspaceId: string | null
  defaultCategoryId: string | null
  sites: readonly PriceBenchmarkSiteDto[]
  categories: readonly CatalogCategoryDto[]
  onClose: () => void
  onLinksSaved: () => void
}

type BulkSort = 'confidence_desc' | 'confidence_asc' | 'price_asc' | 'price_desc' | 'name_asc' | 'name_desc'

const BULK_SORT_OPTIONS: { value: BulkSort; label: string }[] = [
  { value: 'confidence_desc', label: 'Точність: спочатку вища' },
  { value: 'confidence_asc', label: 'Точність: спочатку нижча' },
  { value: 'price_asc', label: 'Ціна: від меншої' },
  { value: 'price_desc', label: 'Ціна: від більшої' },
  { value: 'name_asc', label: 'Назва: А → Я' },
  { value: 'name_desc', label: 'Назва: Я → А' },
]

export function BulkMatcherModal({
  opened,
  workspaceId,
  defaultCategoryId,
  sites,
  categories,
  onClose,
  onLinksSaved,
}: BulkMatcherModalProps) {
  const [siteId, setSiteId] = useState<string | null>(() => sites[0]?.id ?? null)
  const [categoryId, setCategoryId] = useState<string | null>(() => defaultCategoryId)
  const [seenOpened, setSeenOpened] = useState(opened)
  const [seenDefaultCat, setSeenDefaultCat] = useState(defaultCategoryId)

  if (opened && (!seenOpened || seenDefaultCat !== defaultCategoryId)) {
    setSeenOpened(true)
    setSeenDefaultCat(defaultCategoryId)
    setCategoryId(defaultCategoryId)
    if (!siteId || !sites.some((s) => s.id === siteId)) {
      setSiteId(sites[0]?.id ?? null)
    }
  } else if (!opened && seenOpened) {
    setSeenOpened(false)
  } else if (!siteId && sites.length > 0) {
    setSiteId(sites[0]!.id)
  }

  const [inputMode, setInputMode] = useState<'url' | 'raw'>('url')
  const [sourceUrl, setSourceUrl] = useState('')
  const [rawContent, setRawContent] = useState('')

  const [scanning, setScanning] = useState(false)
  const [saving, setSaving] = useState(false)
  const [error, setError] = useState<string | null>(null)

  const [discovered, setDiscovered] = useState<DiscoveredCatalogMatchDto[]>([])
  const [assignments, setAssignments] = useState<Record<string, AssignedProduct | null>>({})
  const [checkedUrls, setCheckedUrls] = useState<Set<string>>(() => new Set())
  const [confidenceFilter, setConfidenceFilter] = useState<'all' | 'high' | 'matched'>('all')
  const [searchFilter, setSearchFilter] = useState('')
  const [sortOrder, setSortOrder] = useState<BulkSort>('confidence_desc')

  const categoryOptions = useMemo(() => buildCategoryOptions(categories), [categories])
  const categoryFilter = useMemo(
    () => createSmartOptionsFilter(buildCategoryFilterMeta(categoryOptions)),
    [categoryOptions],
  )
  const siteOptions = useMemo(() => sites.map((s) => ({ value: s.id, label: `${s.name} (${s.domain})` })), [sites])

  async function handleDiscover() {
    if (!siteId) {
      setError('Оберіть сайт конкурента.')
      return
    }
    if (inputMode === 'url' && !sourceUrl.trim()) {
      setError('Вкажіть посилання на категорію або прайс-лист (XML/YML) конкурента.')
      return
    }
    if (inputMode === 'raw' && !rawContent.trim()) {
      setError('Вставте HTML, XML/YML або CSV-вміст.')
      return
    }

    setScanning(true)
    setError(null)
    try {
      const res = await discoverCompetitorMatches({
        siteId,
        workspaceId,
        categoryId,
        sourceUrl: inputMode === 'url' ? sourceUrl.trim() : null,
        rawContent: inputMode === 'raw' ? rawContent.trim() : null,
      })
      if (!res.response.ok || !res.data) {
        setError(problemMessage(res.error, 'Не вдалося просканувати джерело конкурента.'))
        return
      }

      const items = res.data.items ?? []
      setDiscovered(items)

      const nextAssign: Record<string, AssignedProduct | null> = {}
      const autoChecked = new Set<string>()
      for (const item of items) {
        const best = item.candidates?.[0]
        if (best && best.confidence >= 0.45) {
          nextAssign[item.externalUrl] = best
          if (best.confidence >= 0.72) {
            autoChecked.add(item.externalUrl)
          }
        } else {
          nextAssign[item.externalUrl] = null
        }
      }
      setAssignments(nextAssign)
      setCheckedUrls(autoChecked)
    } catch {
      setError('Помилка з’єднання під час сканування.')
    } finally {
      setScanning(false)
    }
  }

  const filteredItems = useMemo(() => {
    const byConfidence = discovered.filter((item) => {
      const assigned = assignments[item.externalUrl]
      if (confidenceFilter === 'high' && (!assigned || assigned.confidence < 0.75)) return false
      if (confidenceFilter === 'matched' && !assigned) return false
      return true
    })

    const matched = searchFilter.trim()
      ? searchRecords(byConfidence, searchFilter, {
          fields: [
            { name: 'extSku', weight: 10, isCode: true, value: (item) => item.externalSku },
            { name: 'ourSku', weight: 10, isCode: true, value: (item) => assignments[item.externalUrl]?.sku },
            { name: 'extTitle', weight: 9, value: (item) => item.externalTitle },
            { name: 'ourName', weight: 8, value: (item) => assignments[item.externalUrl]?.name },
          ],
        }).map((hit) => hit.item)
      : byConfidence

    const [field, dir] = sortOrder.split('_') as ['confidence' | 'price' | 'name', 'asc' | 'desc']
    const factor = dir === 'desc' ? -1 : 1
    return [...matched].sort((a, b) => {
      const av =
        field === 'confidence'
          ? (assignments[a.externalUrl]?.confidence ?? -1)
          : field === 'price'
            ? a.price
            : a.externalTitle
      const bv =
        field === 'confidence'
          ? (assignments[b.externalUrl]?.confidence ?? -1)
          : field === 'price'
            ? b.price
            : b.externalTitle
      const aEmpty = av === null || av === undefined || av === ''
      const bEmpty = bv === null || bv === undefined || bv === ''
      if (aEmpty && bEmpty) return ukCompare(a.externalTitle, b.externalTitle)
      if (aEmpty) return 1
      if (bEmpty) return -1
      return compareSortableValues(av, bv) * factor || ukCompare(a.externalTitle, b.externalTitle)
    })
  }, [assignments, confidenceFilter, discovered, searchFilter, sortOrder])

  const readySelectedItems = useMemo(
    () =>
      discovered.filter(
        (item) => checkedUrls.has(item.externalUrl) && Boolean(assignments[item.externalUrl]),
      ),
    [assignments, checkedUrls, discovered],
  )

  function selectHighConfidence() {
    const next = new Set<string>()
    for (const item of discovered) {
      const assigned = assignments[item.externalUrl]
      if (assigned && assigned.confidence >= 0.75) {
        next.add(item.externalUrl)
      }
    }
    setCheckedUrls(next)
  }

  async function handleBulkSave() {
    if (!siteId || readySelectedItems.length === 0) return
    setSaving(true)
    setError(null)
    try {
      const payload = readySelectedItems.map((item) => {
        const assigned = assignments[item.externalUrl]!
        return {
          productId: assigned.productId,
          siteId,
          productUrl: item.externalUrl,
          externalTitle: item.externalTitle,
          externalSku: item.externalSku,
          initialPrice: item.price,
          initialOldPrice: item.oldPrice,
          initialInStock: item.inStock,
        }
      })
      const res = await saveBulkCompetitorLinks(payload)
      if (!res.response.ok || !res.data) {
        setError(problemMessage(res.error, 'Не вдалося зберегти масові прив’язки.'))
        return
      }
      notifySuccess(`Прив’язано ${res.data.saved} товарів до конкурента`)
      onLinksSaved()
      onClose()
    } catch {
      setError('Помилка з’єднання під час збереження прив’язок.')
    } finally {
      setSaving(false)
    }
  }

  return (
    <AppEditorModal
      opened={opened}
      onClose={onClose}
      size="wide"
      title="Масове завантаження категорії або прайс-листа та автопідбір товарів"
      footer={
        <Group justify="space-between" w="100%">
          <Text size="xs" c="dimmed">
            Знайдено пропозицій: <b>{discovered.length}</b> · Обрано до прив’язки: <b>{readySelectedItems.length}</b>
          </Text>
          <Group gap={8}>
            <Button variant="default" onClick={onClose}>
              Закрити
            </Button>
            <Button
              color="brand"
              leftSection={<IconLinkPlus size={16} />}
              loading={saving}
              disabled={readySelectedItems.length === 0 || !siteId}
              onClick={() => void handleBulkSave()}
            >
              Прив’язати обрані ({readySelectedItems.length})
            </Button>
          </Group>
        </Group>
      }
    >
      <Stack gap={14}>
        {error ? (
          <Alert color="red" role="alert">
            {error}
          </Alert>
        ) : null}

        <div className="pb-bulk-scanner-controls">
          <div className="pb-modal-three-col">
            <Select
              label="Цільовий сайт конкурента"
              placeholder="Оберіть сайт"
              searchable
              filter={smartOptionsFilter}
              data={siteOptions}
              value={siteId}
              onChange={setSiteId}
            />
            <Select
              label="Обмежити пошук категорією (необов’язково)"
              placeholder="Усі товари поточної таблиці"
              clearable
              searchable
              filter={categoryFilter}
              data={categoryOptions.map((c) => ({ value: c.value, label: c.label }))}
              value={categoryId}
              onChange={setCategoryId}
            />
            <div>
              <Text size="xs" fw={600} mb={4}>
                Джерело даних конкурента
              </Text>
              <SegmentedControl
                fullWidth
                size="xs"
                value={inputMode}
                onChange={(v) => setInputMode(v as 'url' | 'raw')}
                data={[
                  { value: 'url', label: 'Посилання на категорію / прайс' },
                  { value: 'raw', label: 'Вставити HTML / XML / CSV' },
                ]}
              />
            </div>
          </div>

          {inputMode === 'url' ? (
            <Group gap={8} align="flex-end" mt={10} wrap="nowrap">
              <TextInput
                style={{ flex: 1 }}
                label="Посилання на сторінку категорії або прайс-лист (XML / YML)"
                placeholder="https://competitor.ua/ua/poliv/ або https://competitor.ua/price.xml"
                value={sourceUrl}
                onChange={(e) => setSourceUrl(e.currentTarget.value)}
                onKeyDown={(e) => {
                  if (e.key === 'Enter') void handleDiscover()
                }}
              />
              <Button
                color="dark"
                leftSection={<IconRadar size={16} />}
                loading={scanning}
                onClick={() => void handleDiscover()}
              >
                Сканувати та зіставити
              </Button>
            </Group>
          ) : (
            <Stack gap={8} mt={10}>
              <Textarea
                label="Вміст сторінки категорії (HTML), прайс-листа Prom/Rozetka (XML/YML) або таблиці (CSV: посилання;назва;ціна)"
                placeholder="Вставте код сюди..."
                minRows={4}
                maxRows={7}
                autosize
                value={rawContent}
                onChange={(e) => setRawContent(e.currentTarget.value)}
              />
              <Group justify="flex-end">
                <Button
                  color="dark"
                  leftSection={<IconRadar size={16} />}
                  loading={scanning}
                  onClick={() => void handleDiscover()}
                >
                  Розпізнати та зіставити
                </Button>
              </Group>
            </Stack>
          )}
        </div>

        {discovered.length > 0 ? (
          <>
            <Group justify="space-between" wrap="wrap" gap={8}>
              <Group gap={8} wrap="wrap">
                <TextInput
                  size="xs"
                  w={240}
                  leftSection={<IconSearch size={14} />}
                  rightSection={
                    searchFilter ? (
                      <CloseButton size="xs" aria-label="Очистити фільтр" onClick={() => setSearchFilter('')} />
                    ) : null
                  }
                  placeholder="Фільтр у результатах..."
                  value={searchFilter}
                  onChange={(e) => setSearchFilter(e.currentTarget.value)}
                />
                <SegmentedControl
                  size="xs"
                  value={confidenceFilter}
                  onChange={(v) => setConfidenceFilter(v as 'all' | 'high' | 'matched')}
                  data={[
                    { value: 'all', label: `Усі (${discovered.length})` },
                    { value: 'matched', label: 'З парою' },
                    { value: 'high', label: 'Точність ≥ 75%' },
                  ]}
                />
                <Select
                  size="xs"
                  w={195}
                  aria-label="Сортування результатів"
                  allowDeselect={false}
                  filter={smartOptionsFilter}
                  value={sortOrder}
                  data={BULK_SORT_OPTIONS}
                  onChange={(v) => { if (v) setSortOrder(v as BulkSort) }}
                />
              </Group>

              <Group gap={6}>
                <Button size="xs" variant="light" color="brand" onClick={selectHighConfidence}>
                  Обрати точні збіги (≥ 75%)
                </Button>
                <Button size="xs" variant="subtle" color="gray" onClick={() => setCheckedUrls(new Set())}>
                  Зняти вибір
                </Button>
              </Group>
            </Group>

            <div className="pb-discover-table-wrap">
              <table className="pb-discover-table">
                <thead>
                  <tr>
                    <th style={{ width: 38 }} />
                    <th>Пропозиція конкурента</th>
                    <th style={{ width: 110, textAlign: 'right' }}>Ціна</th>
                    <th>Підібраний товар Poli-Valko</th>
                    <th style={{ width: 130, textAlign: 'right' }}>Дія</th>
                  </tr>
                </thead>
                <tbody>
                  {filteredItems.map((item) => {
                    const assigned = assignments[item.externalUrl] ?? null
                    const isChecked = checkedUrls.has(item.externalUrl) && Boolean(assigned)
                    const confPct = assigned ? Math.round(assigned.confidence * 100) : 0

                    return (
                      <tr key={item.externalUrl} className={isChecked ? 'is-selected' : undefined}>
                        <td>
                          <Checkbox
                            size="xs"
                            checked={isChecked}
                            disabled={!assigned}
                            aria-label={`Обрати ${item.externalTitle}`}
                            onChange={(e) => {
                              const nextChecked = e.currentTarget.checked
                              setCheckedUrls((prev) => {
                                const copy = new Set(prev)
                                if (nextChecked) copy.add(item.externalUrl)
                                else copy.delete(item.externalUrl)
                                return copy
                              })
                            }}
                          />
                        </td>
                        <td>
                          <div className="pb-discover-ext">
                            <Group gap={6} wrap="nowrap">
                              <span
                                className={`pb-stock-dot is-${item.inStock === false ? 'out' : 'in'}`}
                              />
                              <Text size="xs" fw={600} lineClamp={2}>
                                {item.externalTitle}
                              </Text>
                              {safeHttpUrl(item.externalUrl) ? (
                                <ActionIcon
                                  component="a"
                                  href={safeHttpUrl(item.externalUrl)!}
                                  target="_blank"
                                  rel="noopener noreferrer"
                                  size="xs"
                                  variant="subtle"
                                  color="gray"
                                  aria-label="Відкрити товар конкурента"
                                >
                                  <IconExternalLink size={12} />
                                </ActionIcon>
                              ) : null}
                            </Group>
                            {item.externalSku ? (
                              <span className="pb-discover-sub">Артикул конкурента: {item.externalSku}</span>
                            ) : null}
                          </div>
                        </td>
                        <td style={{ textAlign: 'right' }}>
                          <strong className="app-money">{formatMoneyCompact(item.price)}</strong>
                          {item.oldPrice && item.price && item.oldPrice > item.price ? (
                            <div>
                              <s className="pb-comp-old">{formatMoneyCompact(item.oldPrice)}</s>
                            </div>
                          ) : null}
                        </td>
                        <td>
                          {assigned ? (
                            <div className="pb-discover-match">
                              <Group gap={6} wrap="wrap">
                                <Badge
                                  size="xs"
                                  color={confPct >= 75 ? 'brand' : confPct >= 50 ? 'yellow' : 'gray'}
                                  variant="light"
                                >
                                  <IconCheck size={10} style={{ marginRight: 3 }} />
                                  {confPct}% · {assigned.matchReason}
                                </Badge>
                                <span className="pb-discover-sub">
                                  Наша ціна: {formatMoneyCompact(assigned.currentPrice)}
                                </span>
                              </Group>
                              <Text size="xs" fw={600} mt={2} lineClamp={1}>
                                <ProductCode id={assigned.productId} />{assigned.name} <span className="pb-discover-sub">({assigned.sku})</span>
                              </Text>
                            </div>
                          ) : (
                            <Text size="xs" c="dimmed">
                              Автоматичну пару не знайдено — підберіть вручну →
                            </Text>
                          )}
                        </td>
                        <td style={{ textAlign: 'right' }}>
                          <ProductAssignPopover
                            candidates={item.candidates ?? []}
                            assigned={assigned}
                            onAssign={(next) => {
                              setAssignments((prev) => ({ ...prev, [item.externalUrl]: next }))
                              setCheckedUrls((prev) => {
                                const copy = new Set(prev)
                                if (next) copy.add(item.externalUrl)
                                else copy.delete(item.externalUrl)
                                return copy
                              })
                            }}
                          />
                        </td>
                      </tr>
                    )
                  })}
                </tbody>
              </table>
            </div>
          </>
        ) : null}
      </Stack>
    </AppEditorModal>
  )
}
