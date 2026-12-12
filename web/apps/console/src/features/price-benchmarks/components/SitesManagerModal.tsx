import { safeHttpUrl } from '@polivalko/shared/lib/safe-url'
import {
  ActionIcon,
  Alert,
  Badge,
  Button,
  Collapse,
  Group,
  NumberInput,
  Stack,
  Switch,
  Tabs,
  Text,
  Textarea,
  TextInput,
} from '@mantine/core'
import {
  IconAlertTriangle,
  IconCheck,
  IconCode,
  IconExternalLink,
  IconFlask,
  IconPlus,
  IconTrash,
  IconWorld,
} from '@tabler/icons-react'
import { useState } from 'react'
import { problemMessage } from '@/shared/api/problem'
import { AppEditorModal } from '@/shared/ui/AppEditorModal'
import { notifyError, notifySuccess } from '@/shared/ui/notify'
import {
  deleteBenchmarkSite,
  previewOfferParse,
  saveBenchmarkSite,
} from '../api/priceBenchmarksApi'
import type {
  DomainParserProfileDto,
  ParsedOfferPreviewDto,
  PriceBenchmarkSiteDto,
  UpsertPriceBenchmarkSiteRequest,
} from '../api/types'
import { formatMoneyCompact } from '../lib/formulaEngine'

const SITE_COLORS = [
  '#00a046',
  '#2563eb',
  '#d97706',
  '#7c3aed',
  '#e03131',
  '#0891b2',
  '#db2777',
  '#4f46e5',
]

const EMPTY_PROFILE: DomainParserProfileDto = {
  priceSelector: '',
  oldPriceSelector: '',
  availabilitySelector: '',
  titleSelector: '',
  skuSelector: '',
  catalogItemSelector: '',
  catalogLinkSelector: '',
  catalogPriceSelector: '',
  catalogTitleSelector: '',
  inStockPatterns: '',
  outOfStockPatterns: '',
}

const PLATFORM_PRESETS: {
  label: string
  name?: string
  baseUrl?: string
  color: string
  profile: Partial<DomainParserProfileDto>
}[] = [
  {
    label: 'Авто (JSON-LD / Microdata)',
    color: '#00a046',
    profile: {},
  },
  {
    label: 'Шаблон Prom.ua',
    color: '#7c3aed',
    profile: {
      priceSelector: '[data-qaid="product_price"]',
      oldPriceSelector: '[data-qaid="old_price"]',
      availabilitySelector: '[data-qaid="presence_data"]',
      titleSelector: '[data-qaid="product_name"]',
      skuSelector: '[data-qaid="product_code"]',
      catalogItemSelector: '[data-qaid="product_block"]',
      catalogLinkSelector: '[data-qaid="product_link"]',
      catalogPriceSelector: '[data-qaid="product_price"]',
      catalogTitleSelector: '[data-qaid="product_name"]',
    },
  },
  {
    label: 'Шаблон Хорошоп',
    color: '#2563eb',
    profile: {
      priceSelector: '.product-price__item',
      oldPriceSelector: '.product-price__old',
      availabilitySelector: '.product-header__availability',
      titleSelector: 'h1.product-title',
      skuSelector: '.product-header__code',
      catalogItemSelector: '.products-layout__item',
      catalogLinkSelector: '.catalogCard-title a',
      catalogPriceSelector: '.catalogCard-price',
      catalogTitleSelector: '.catalogCard-title',
    },
  },
  {
    label: 'Rozetka',
    name: 'Rozetka',
    baseUrl: 'https://rozetka.com.ua',
    color: '#00a046',
    profile: {
      priceSelector: '.product-price__big',
      oldPriceSelector: '.product-price__small',
      availabilitySelector: '.status-label',
    },
  },
  {
    label: 'Епіцентр',
    name: 'Епіцентр',
    baseUrl: 'https://epicentrk.ua',
    color: '#1d4ed8',
    profile: {},
  },
]

function cleanNullable(value: string | null | undefined): string | null {
  const trimmed = (value ?? '').trim()
  return trimmed ? trimmed : null
}

function normalizeProfileForSend(profile: DomainParserProfileDto): DomainParserProfileDto | null {
  const cleaned: DomainParserProfileDto = {
    priceSelector: cleanNullable(profile.priceSelector),
    oldPriceSelector: cleanNullable(profile.oldPriceSelector),
    availabilitySelector: cleanNullable(profile.availabilitySelector),
    titleSelector: cleanNullable(profile.titleSelector),
    skuSelector: cleanNullable(profile.skuSelector),
    catalogItemSelector: cleanNullable(profile.catalogItemSelector),
    catalogLinkSelector: cleanNullable(profile.catalogLinkSelector),
    catalogPriceSelector: cleanNullable(profile.catalogPriceSelector),
    catalogTitleSelector: cleanNullable(profile.catalogTitleSelector),
    inStockPatterns: cleanNullable(profile.inStockPatterns),
    outOfStockPatterns: cleanNullable(profile.outOfStockPatterns),
  }
  const hasAny = Object.values(cleaned).some((v) => v !== null)
  return hasAny ? cleaned : null
}

export type SitesManagerModalProps = {
  opened: boolean
  sites: readonly PriceBenchmarkSiteDto[]
  canEdit: boolean
  hasActiveWorkspace: boolean
  onClose: () => void
  onSitesChanged: (createdAndAttachSiteId?: string) => void
}

export function SitesManagerModal({
  opened,
  sites,
  canEdit,
  hasActiveWorkspace,
  onClose,
  onSitesChanged,
}: SitesManagerModalProps) {
  const firstSite = sites[0] ?? null
  const [selectedSiteId, setSelectedSiteId] = useState<string | null>(() => firstSite?.id ?? null)
  const [name, setName] = useState(() => firstSite?.name ?? '')
  const [baseUrl, setBaseUrl] = useState(() => firstSite?.baseUrl ?? '')
  const [color, setColor] = useState(() => firstSite?.color ?? SITE_COLORS[0]!)
  const [isEnabled, setIsEnabled] = useState(() => firstSite?.isEnabled ?? true)
  const [sortOrder, setSortOrder] = useState<number>(() => firstSite?.sortOrder ?? 10)
  const [profile, setProfile] = useState<DomainParserProfileDto>(() => ({
    ...EMPTY_PROFILE,
    ...(firstSite?.parserProfile ?? {}),
  }))
  const [attachToWorkspace, setAttachToWorkspace] = useState(true)

  const [saving, setSaving] = useState(false)
  const [deleting, setDeleting] = useState(false)
  const [confirmDelete, setConfirmDelete] = useState(false)
  const [formError, setFormError] = useState<string | null>(null)

  // Live parser tester state
  const [testUrl, setTestUrl] = useState('')
  const [showRawHtml, setShowRawHtml] = useState(false)
  const [rawHtml, setRawHtml] = useState('')
  const [testing, setTesting] = useState(false)
  const [testResult, setTestResult] = useState<ParsedOfferPreviewDto | null>(null)

  function loadSiteIntoForm(site: PriceBenchmarkSiteDto | null) {
    setConfirmDelete(false)
    setFormError(null)
    setTestResult(null)
    if (!site) {
      setSelectedSiteId(null)
      setName('')
      setBaseUrl('')
      setColor(SITE_COLORS[sites.length % SITE_COLORS.length]!)
      setIsEnabled(true)
      setSortOrder((sites.length + 1) * 10)
      setProfile({ ...EMPTY_PROFILE })
      return
    }
    setSelectedSiteId(site.id)
    setName(site.name)
    setBaseUrl(site.baseUrl)
    setColor(site.color || SITE_COLORS[0]!)
    setIsEnabled(site.isEnabled)
    setSortOrder(site.sortOrder)
    setProfile({
      ...EMPTY_PROFILE,
      ...(site.parserProfile ?? {}),
    })
  }

  function patchProfile(partial: Partial<DomainParserProfileDto>) {
    setProfile((prev) => ({ ...prev, ...partial }))
  }

  async function handleSaveSite() {
    const cleanName = name.trim()
    const cleanUrl = baseUrl.trim()
    if (!cleanName || !cleanUrl) {
      setFormError('Вкажіть назву сайту та базову адресу (https://...).')
      return
    }
    setSaving(true)
    setFormError(null)
    try {
      const isCreating = selectedSiteId === null
      const payload: UpsertPriceBenchmarkSiteRequest = {
        name: cleanName,
        baseUrl: cleanUrl.startsWith('http') ? cleanUrl : `https://${cleanUrl}`,
        color,
        isEnabled,
        sortOrder,
        parserProfile: normalizeProfileForSend(profile),
      }
      const res = await saveBenchmarkSite(selectedSiteId, payload)
      if (!res.response.ok || !res.data) {
        setFormError(problemMessage(res.error, 'Не вдалося зберегти сайт конкурента.'))
        return
      }
      notifySuccess(isCreating ? `Сайт «${res.data.name}» додано` : `Сайт «${res.data.name}» оновлено`)
      loadSiteIntoForm(res.data)
      onSitesChanged(isCreating && attachToWorkspace && hasActiveWorkspace ? res.data.id : undefined)
    } catch {
      setFormError('Помилка з’єднання із сервером.')
    } finally {
      setSaving(false)
    }
  }

  async function handleDeleteSite() {
    if (!selectedSiteId) return
    setDeleting(true)
    setFormError(null)
    try {
      const res = await deleteBenchmarkSite(selectedSiteId)
      if (!res.response.ok) {
        setFormError(problemMessage(res.error, 'Не вдалося видалити сайт.'))
        return
      }
      notifySuccess('Сайт конкурента видалено')
      const remaining = sites.filter((s) => s.id !== selectedSiteId)
      loadSiteIntoForm(remaining[0] ?? null)
      onSitesChanged()
    } catch {
      notifyError('Не вдалося видалити сайт.')
    } finally {
      setDeleting(false)
    }
  }

  async function handleRunLiveTest() {
    if (!testUrl.trim() && !rawHtml.trim()) return
    setTesting(true)
    setTestResult(null)
    try {
      const res = await previewOfferParse({
        url: testUrl.trim() || null,
        rawContent: rawHtml.trim() || null,
        siteId: selectedSiteId,
        parserProfile: normalizeProfileForSend(profile),
      })
      if (!res.response.ok || !res.data) {
        setTestResult({
          success: false,
          url: testUrl.trim() || null,
          domain: null,
          title: null,
          externalSku: null,
          price: null,
          oldPrice: null,
          currency: 'UAH',
          inStock: null,
          sourceMethod: null,
          error: problemMessage(res.error, 'Не вдалося виконати перевірку зчитування.'),
        })
        return
      }
      setTestResult(res.data)
    } catch {
      setTestResult({
        success: false,
        url: testUrl.trim() || null,
        domain: null,
        title: null,
        externalSku: null,
        price: null,
        oldPrice: null,
        currency: 'UAH',
        inStock: null,
        sourceMethod: null,
        error: 'Помилка з’єднання під час перевірки зчитування.',
      })
    } finally {
      setTesting(false)
    }
  }

  return (
    <AppEditorModal
      opened={opened}
      onClose={onClose}
      size="wide"
      title="Сайти конкурентів і правила зчитування цін"
      footer={
        <Group justify="space-between" w="100%">
          <div>
            {canEdit && selectedSiteId ? (
              confirmDelete ? (
                <Group gap={6}>
                  <Button size="xs" color="red" loading={deleting} onClick={() => void handleDeleteSite()}>
                    Так, видалити сайт і прив’язки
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
                  Видалити сайт
                </Button>
              )
            ) : null}
          </div>
          <Group gap={8}>
            <Button variant="default" onClick={onClose}>
              Закрити
            </Button>
            {canEdit ? (
              <Button
                color="brand"
                leftSection={<IconCheck size={16} />}
                loading={saving}
                onClick={() => void handleSaveSite()}
              >
                {selectedSiteId ? 'Зберегти налаштування сайту' : 'Додати сайт конкурента'}
              </Button>
            ) : null}
          </Group>
        </Group>
      }
    >
      <div className="pb-sites-modal-layout">
        <aside className="pb-sites-sidebar">
          <Group justify="space-between" mb={8}>
            <Text size="xs" fw={700} c="dimmed">
              САЙТИ ({sites.length})
            </Text>
            {canEdit ? (
              <Button
                size="compact-xs"
                color="brand"
                variant="light"
                leftSection={<IconPlus size={12} />}
                onClick={() => loadSiteIntoForm(null)}
              >
                Новий сайт
              </Button>
            ) : null}
          </Group>

          <div className="pb-sites-nav-list">
            {sites.map((site) => (
              <button
                key={site.id}
                type="button"
                className={`pb-sites-nav-item ${selectedSiteId === site.id ? 'is-active' : ''}`}
                onClick={() => loadSiteIntoForm(site)}
              >
                <span className="pb-site-dot" style={{ backgroundColor: site.color || '#00a046' }} />
                <div className="pb-sites-nav-meta">
                  <strong>{site.name}</strong>
                  <span>{site.domain}</span>
                </div>
                <Badge size="xs" variant="light" color={site.isEnabled ? 'gray' : 'orange'} ml="auto">
                  {site.linksCount}
                </Badge>
              </button>
            ))}

            {sites.length === 0 ? (
              <div className="pb-sites-empty-hint">
                <IconWorld size={20} color="var(--mantine-color-gray-5)" />
                <Text size="xs" c="dimmed" ta="center">
                  Додайте першого конкурента праворуч або скористайтесь готовим шаблоном платформи
                </Text>
              </div>
            ) : null}
          </div>
        </aside>

        <div className="pb-sites-editor-pane">
          <Stack gap={14}>
            {formError ? (
              <Alert color="red" role="alert">
                {formError}
              </Alert>
            ) : null}

            {canEdit ? (
              <div className="pb-preset-chips-wrap">
                <Text size="xs" c="dimmed" fw={600} mr={4}>
                  Шаблон платформи:
                </Text>
                {PLATFORM_PRESETS.map((preset) => (
                  <button
                    key={preset.label}
                    type="button"
                    className="pb-preset-chip"
                    onClick={() => {
                      if (!selectedSiteId && preset.name && !name.trim()) setName(preset.name)
                      if (!selectedSiteId && preset.baseUrl && !baseUrl.trim()) setBaseUrl(preset.baseUrl)
                      setColor(preset.color)
                      setProfile({ ...EMPTY_PROFILE, ...preset.profile })
                    }}
                  >
                    {preset.label}
                  </button>
                ))}
              </div>
            ) : null}

            <div className="pb-modal-three-col">
              <TextInput
                label="Назва конкурента"
                placeholder="Напр., Santehrai або Rozetka"
                required
                disabled={!canEdit}
                value={name}
                onChange={(e) => setName(e.currentTarget.value)}
              />
              <TextInput
                label="Базова адреса сайту"
                placeholder="https://example.com.ua"
                required
                disabled={!canEdit}
                value={baseUrl}
                onChange={(e) => setBaseUrl(e.currentTarget.value)}
              />
              <NumberInput
                label="Порядок колонки"
                min={0}
                max={999}
                disabled={!canEdit}
                value={sortOrder}
                onChange={(v) => setSortOrder(typeof v === 'number' ? v : 10)}
              />
            </div>

            <Group justify="space-between" wrap="wrap" gap={12}>
              <Group gap={8} align="center">
                <Text size="xs" fw={600}>
                  Колір мітки:
                </Text>
                {SITE_COLORS.map((swatch) => (
                  <button
                    key={swatch}
                    type="button"
                    aria-label={`Колір ${swatch}`}
                    className={`pb-color-swatch ${color === swatch ? 'is-selected' : ''}`}
                    style={{ backgroundColor: swatch }}
                    disabled={!canEdit}
                    onClick={() => setColor(swatch)}
                  />
                ))}
              </Group>

              <Group gap={16}>
                <Switch
                  color="brand"
                  size="xs"
                  label="Сайт активний для автооновлення"
                  disabled={!canEdit}
                  checked={isEnabled}
                  onChange={(e) => setIsEnabled(e.currentTarget.checked)}
                />
                {!selectedSiteId && hasActiveWorkspace ? (
                  <Switch
                    color="brand"
                    size="xs"
                    label="Одразу додати колонку в поточну таблицю"
                    checked={attachToWorkspace}
                    onChange={(e) => setAttachToWorkspace(e.currentTarget.checked)}
                  />
                ) : null}
              </Group>
            </Group>

            <Tabs defaultValue="product" variant="outline" radius="md">
              <Tabs.List>
                <Tabs.Tab value="product">Селектори картки товару (необов’язково)</Tabs.Tab>
                <Tabs.Tab value="catalog">Селектори списку категорії</Tabs.Tab>
              </Tabs.List>

              <Tabs.Panel value="product" pt={10}>
                <Text size="xs" c="dimmed" mb={8}>
                  Система автоматично зчитує дані зі сторінок популярних платформ (JSON-LD, Microdata, OpenGraph). Вказуйте власні CSS-селектори (напр. <code>.price-current</code>, <code>[itemprop=&quot;price&quot;]@content</code> або <code>regex:...</code>) лише якщо сайт має нестандартну верстку.
                </Text>
                <div className="pb-modal-three-col">
                  <TextInput
                    label="Селектор актуальної ціни"
                    size="xs"
                    placeholder=".product-price__item"
                    disabled={!canEdit}
                    value={profile.priceSelector ?? ''}
                    onChange={(e) => patchProfile({ priceSelector: e.currentTarget.value })}
                  />
                  <TextInput
                    label="Селектор старої ціни"
                    size="xs"
                    placeholder=".product-price__old"
                    disabled={!canEdit}
                    value={profile.oldPriceSelector ?? ''}
                    onChange={(e) => patchProfile({ oldPriceSelector: e.currentTarget.value })}
                  />
                  <TextInput
                    label="Селектор наявності"
                    size="xs"
                    placeholder=".availability-status"
                    disabled={!canEdit}
                    value={profile.availabilitySelector ?? ''}
                    onChange={(e) => patchProfile({ availabilitySelector: e.currentTarget.value })}
                  />
                  <TextInput
                    label="Селектор назви товару"
                    size="xs"
                    placeholder="h1.product-title"
                    disabled={!canEdit}
                    value={profile.titleSelector ?? ''}
                    onChange={(e) => patchProfile({ titleSelector: e.currentTarget.value })}
                  />
                  <TextInput
                    label="Селектор артикулу"
                    size="xs"
                    placeholder=".product-sku"
                    disabled={!canEdit}
                    value={profile.skuSelector ?? ''}
                    onChange={(e) => patchProfile({ skuSelector: e.currentTarget.value })}
                  />
                  <TextInput
                    label="Фрази «Немає в наявності» (через кому)"
                    size="xs"
                    placeholder="немає в наявності, під замовлення"
                    disabled={!canEdit}
                    value={profile.outOfStockPatterns ?? ''}
                    onChange={(e) => patchProfile({ outOfStockPatterns: e.currentTarget.value })}
                  />
                </div>
              </Tabs.Panel>

              <Tabs.Panel value="catalog" pt={10}>
                <Text size="xs" c="dimmed" mb={8}>
                  Використовується для масового сканування HTML-сторінки категорії конкурента (XML/YML прайси розпізнаються автоматично без селекторів).
                </Text>
                <div className="pb-modal-two-col">
                  <TextInput
                    label="Картка товару в списку"
                    size="xs"
                    placeholder=".catalog-grid__item"
                    disabled={!canEdit}
                    value={profile.catalogItemSelector ?? ''}
                    onChange={(e) => patchProfile({ catalogItemSelector: e.currentTarget.value })}
                  />
                  <TextInput
                    label="Посилання всередині картки"
                    size="xs"
                    placeholder="a.goods-tile__heading"
                    disabled={!canEdit}
                    value={profile.catalogLinkSelector ?? ''}
                    onChange={(e) => patchProfile({ catalogLinkSelector: e.currentTarget.value })}
                  />
                  <TextInput
                    label="Ціна всередині картки"
                    size="xs"
                    placeholder=".goods-tile__price-value"
                    disabled={!canEdit}
                    value={profile.catalogPriceSelector ?? ''}
                    onChange={(e) => patchProfile({ catalogPriceSelector: e.currentTarget.value })}
                  />
                  <TextInput
                    label="Назва всередині картки"
                    size="xs"
                    placeholder=".goods-tile__title"
                    disabled={!canEdit}
                    value={profile.catalogTitleSelector ?? ''}
                    onChange={(e) => patchProfile({ catalogTitleSelector: e.currentTarget.value })}
                  />
                </div>
              </Tabs.Panel>
            </Tabs>

            <div className="pb-live-tester">
              <Group justify="space-between" mb={8}>
                <Group gap={6}>
                  <IconFlask size={16} color="var(--brand-accent)" />
                  <Text size="sm" fw={700}>
                    Перевірка зчитування картки товару
                  </Text>
                </Group>
                <Button
                  size="compact-xs"
                  variant="subtle"
                  color="gray"
                  leftSection={<IconCode size={13} />}
                  onClick={() => setShowRawHtml((v) => !v)}
                >
                  {showRawHtml ? 'Сховати HTML-поле' : 'Тестувати на вставленому HTML'}
                </Button>
              </Group>

              <Group gap={8} align="flex-end" wrap="nowrap">
                <TextInput
                  style={{ flex: 1 }}
                  size="xs"
                  placeholder="Вставте посилання на конкретний товар конкурента (https://...)"
                  value={testUrl}
                  onChange={(e) => setTestUrl(e.currentTarget.value)}
                  onKeyDown={(e) => {
                    if (e.key === 'Enter') void handleRunLiveTest()
                  }}
                />
                <Button
                  size="xs"
                  color="dark"
                  loading={testing}
                  disabled={!testUrl.trim() && !rawHtml.trim()}
                  onClick={() => void handleRunLiveTest()}
                >
                  Перевірити
                </Button>
              </Group>

              <Collapse expanded={showRawHtml}>
                <Textarea
                  mt={8}
                  size="xs"
                  minRows={3}
                  maxRows={6}
                  autosize
                  placeholder="Необов’язково: вставте вихідний HTML-код сторінки товару (Ctrl+U), якщо сайт захищений Cloudflare..."
                  value={rawHtml}
                  onChange={(e) => setRawHtml(e.currentTarget.value)}
                />
              </Collapse>

              {testResult ? (
                <div className={`pb-test-result ${testResult.success ? 'is-ok' : 'is-fail'}`}>
                  <Group justify="space-between" wrap="wrap" gap={8}>
                    <Group gap={8}>
                      <Badge color={testResult.success ? 'brand' : 'red'} variant="filled" size="sm">
                        {testResult.success ? 'Успішно розпізнано' : 'Не вдалося зчитати'}
                      </Badge>
                      {testResult.sourceMethod ? (
                        <Badge color="gray" variant="light" size="sm">
                          Метод: {testResult.sourceMethod}
                        </Badge>
                      ) : null}
                      {testResult.inStock !== null ? (
                        <Badge color={testResult.inStock ? 'teal' : 'orange'} variant="light" size="sm">
                          {testResult.inStock ? 'У наявності' : 'Немає в наявності'}
                        </Badge>
                      ) : null}
                    </Group>
                    {safeHttpUrl(testResult.url) ? (
                      <ActionIcon
                        component="a"
                        href={safeHttpUrl(testResult.url)!}
                        target="_blank"
                        rel="noopener noreferrer"
                        size="sm"
                        variant="subtle"
                        color="gray"
                        aria-label="Відкрити тестове посилання"
                      >
                        <IconExternalLink size={14} />
                      </ActionIcon>
                    ) : null}
                  </Group>

                  {testResult.success ? (
                    <div className="pb-test-result-grid">
                      <div>
                        <span>Назва товару</span>
                        <strong>{testResult.title || '—'}</strong>
                      </div>
                      <div>
                        <span>Ціна</span>
                        <strong className="app-money">{formatMoneyCompact(testResult.price)}</strong>
                      </div>
                      <div>
                        <span>Стара ціна</span>
                        <strong className="app-money">{formatMoneyCompact(testResult.oldPrice)}</strong>
                      </div>
                      <div>
                        <span>Артикул конкурента</span>
                        <strong className="app-number">{testResult.externalSku || '—'}</strong>
                      </div>
                    </div>
                  ) : (
                    <Group gap={6} mt={6}>
                      <IconAlertTriangle size={15} color="var(--mantine-color-red-7)" />
                      <Text size="xs" c="red.8">
                        {testResult.error || 'Не вдалося знайти ціну за поточними правилами.'}
                      </Text>
                    </Group>
                  )}
                </div>
              ) : null}
            </div>
          </Stack>
        </div>
      </div>
    </AppEditorModal>
  )
}
