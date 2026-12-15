import { safeHttpUrl } from '@polivalko/shared/lib/safe-url'
import {
  ActionIcon,
  Alert,
  Badge,
  Button,
  Group,
  Loader,
  Popover,
  Stack,
  Text,
  TextInput,
  Tooltip,
} from '@mantine/core'
import {
  IconAlertTriangle,
  IconCheck,
  IconExternalLink,
  IconInfoCircle,
  IconLinkPlus,
  IconPencil,
  IconRefresh,
  IconTrash,
} from '@tabler/icons-react'
import { useState } from 'react'
import type { CompetitorCellDto, PriceBenchmarkRowDto, PriceBenchmarkSiteDto } from '../api/types'
import {
  computeCompetitorDiffPct,
  effectiveCompetitorPrice,
  formatMoneyCompact,
  formatPriceDraft,
  formatSignedPercent,
  parsePriceDraft,
} from '../lib/formulaEngine'
import { PriceSparkline } from './PriceSparkline'

const SOURCE_METHOD_LABELS: Record<string, string> = {
  domain_profile: 'Правила сторінки',
  json_ld: 'JSON-LD',
  microdata: 'Microdata',
  opengraph: 'OpenGraph',
  heuristic: 'Евристика',
  manual: 'Вручну',
  feed: 'Прайс-лист (XML/YML)',
  bulk_feed: 'Прайс-лист (XML/YML)',
  anti_bot_challenge: 'Захист сайту від автозчитування',
  anti_bot_blocked: 'Захист сайту від автозчитування',
}

function formatDateTimeShort(iso: string | null | undefined): string {
  if (!iso) return 'Не оновлювалось'
  const date = new Date(iso)
  if (Number.isNaN(date.getTime())) return iso
  return new Intl.DateTimeFormat('uk-UA', {
    day: '2-digit',
    month: '2-digit',
    hour: '2-digit',
    minute: '2-digit',
  }).format(date)
}

function looksLikeHttpUrl(raw: string): boolean {
  const trimmed = raw.trim()
  return /^https?:\/\/[^\s]+\.[^\s]+/i.test(trimmed)
}

export type CompetitorCellViewProps = {
  row: PriceBenchmarkRowDto
  site: PriceBenchmarkSiteDto
  cell: CompetitorCellDto | undefined
  canEdit: boolean
  highlightThresholdPct: number
  showSparklines: boolean
  busy: boolean
  onSaveLink: (params: {
    productId: string
    siteId: string
    productUrl: string
    parseNow: boolean
    manualPriceOverride: number | null
  }) => Promise<boolean>
  onRefreshCell: (linkId: string) => Promise<void>
  onDeleteLink: (linkId: string, productId: string, siteId: string) => Promise<void>
}

export function CompetitorCellView({
  row,
  site,
  cell,
  canEdit,
  highlightThresholdPct,
  showSparklines,
  busy,
  onSaveLink,
  onRefreshCell,
  onDeleteLink,
}: CompetitorCellViewProps) {
  const [quickUrl, setQuickUrl] = useState('')
  const [popoverOpen, setPopoverOpen] = useState(false)
  const [editUrl, setEditUrl] = useState('')
  const [manualInput, setManualInput] = useState('')

  function openDetails() {
    setEditUrl(cell?.productUrl ?? '')
    setManualInput(formatPriceDraft(cell?.manualPriceOverride))
    setPopoverOpen(true)
  }

  async function submitQuickUrl(urlValue: string) {
    const trimmed = urlValue.trim()
    if (!looksLikeHttpUrl(trimmed) || busy) return
    const ok = await onSaveLink({
      productId: row.productId,
      siteId: site.id,
      productUrl: trimmed,
      parseNow: true,
      manualPriceOverride: null,
    })
    if (ok) setQuickUrl('')
  }

  if (!cell) {
    if (!canEdit) {
      return <span className="pb-muted-dash">—</span>
    }
    return (
      <div className="pb-empty-link-cell">
        <input
          type="url"
          className="pb-quick-url-input"
          placeholder="Вставити посилання…"
          aria-label={`Посилання ${site.name} для ${row.sku}`}
          value={quickUrl}
          disabled={busy}
          onChange={(e) => setQuickUrl(e.currentTarget.value)}
          onPaste={(e) => {
            const pasted = e.clipboardData.getData('text').trim()
            if (looksLikeHttpUrl(pasted)) {
              e.preventDefault()
              setQuickUrl(pasted)
              void submitQuickUrl(pasted)
            }
          }}
          onKeyDown={(e) => {
            if (e.key === 'Enter') {
              e.preventDefault()
              void submitQuickUrl(quickUrl)
            }
          }}
        />
        {busy ? (
          <Loader size={13} color="brand" className="pb-quick-url-spinner" />
        ) : quickUrl.trim() ? (
          <Tooltip label="Прив’язати й оновити ціну (Enter)">
            <ActionIcon
              size="xs"
              variant="filled"
              color="brand"
              radius="xl"
              aria-label="Прив’язати посилання"
              disabled={!looksLikeHttpUrl(quickUrl)}
              onClick={() => void submitQuickUrl(quickUrl)}
            >
              <IconLinkPlus size={12} />
            </ActionIcon>
          </Tooltip>
        ) : null}
      </div>
    )
  }

  const effPrice = effectiveCompetitorPrice(cell)
  const isManual = cell.manualPriceOverride !== null && cell.manualPriceOverride > 0
  const hasOld = cell.oldPrice !== null && effPrice !== null && cell.oldPrice > effPrice + 0.01
  const diffPct = computeCompetitorDiffPct(row.price, effPrice)

  // Color rule: green when we are cheaper/equal (diffPct <= 0), amber/red when competitor is cheaper (diffPct > 0)
  const diffTone =
    diffPct === null
      ? 'neutral'
      : diffPct <= 0.05
        ? 'good'
        : diffPct > highlightThresholdPct
          ? 'danger'
          : 'warn'

  const stockState =
    cell.inStock === true ? 'in' : cell.inStock === false ? 'out' : 'unknown'
  const stockLabel =
    cell.inStock === true ? 'У наявності' : cell.inStock === false ? 'Немає в наявності' : 'Наявність невідома'

  const methodLabel = cell.sourceMethod ? (SOURCE_METHOD_LABELS[cell.sourceMethod] ?? cell.sourceMethod) : 'Авто'

  async function handleSavePopover(parseNow: boolean) {
    const trimmedUrl = editUrl.trim()
    if (!looksLikeHttpUrl(trimmedUrl)) return
    const manualParsed = manualInput.trim() ? parsePriceDraft(manualInput) : null
    const ok = await onSaveLink({
      productId: row.productId,
      siteId: site.id,
      productUrl: trimmedUrl,
      parseNow,
      manualPriceOverride: manualParsed,
    })
    if (ok) setPopoverOpen(false)
  }

  return (
    <Popover
      opened={popoverOpen}
      onChange={setPopoverOpen}
      position="bottom-end"
      width={360}
      shadow="md"
      withinPortal
    >
      <Popover.Target>
        <div
          className={[
            'pb-comp-cell',
            diffTone === 'danger' ? 'is-alert-high' : '',
            cell.lastError && effPrice === null ? 'is-parse-error' : '',
          ]
            .filter(Boolean)
            .join(' ')}
        >
          <div className="pb-comp-top">
            <div className="pb-comp-price-group">
              <Tooltip label={stockLabel}>
                <span className={`pb-stock-dot is-${stockState}`} aria-label={stockLabel} />
              </Tooltip>
              {effPrice !== null ? (
                <button
                  type="button"
                  className="pb-comp-price-btn"
                  onClick={openDetails}
                  title="Деталі оновлення, історія та ручна ціна"
                >
                  <span className="pb-comp-price">{formatMoneyCompact(effPrice)}</span>
                </button>
              ) : (
                <button type="button" className="pb-comp-error-btn" onClick={openDetails}>
                  <IconAlertTriangle size={13} />
                  <span>{cell.lastError ? 'Помилка' : 'Немає ціни'}</span>
                </button>
              )}
              {isManual ? (
                <Tooltip label="Встановлено ручну ціну (має пріоритет над автооновленням)">
                  <span className="pb-manual-tag">РУЧНА</span>
                </Tooltip>
              ) : null}
            </div>

            {diffPct !== null ? (
              <Tooltip
                label={
                  diffPct <= 0
                    ? `Наша ціна нижча або на рівні з ${site.name} (${formatSignedPercent(diffPct)})`
                    : `Ми дорожчі за ${site.name} на ${formatSignedPercent(diffPct)}`
                }
              >
                <span className={`pb-diff-chip is-${diffTone}`}>{formatSignedPercent(diffPct)}</span>
              </Tooltip>
            ) : null}
          </div>

          <div className="pb-comp-bottom">
            <div className="pb-comp-meta">
              {hasOld ? <s className="pb-comp-old">{formatMoneyCompact(cell.oldPrice)}</s> : null}
              {showSparklines && cell.history?.length >= 2 ? (
                <PriceSparkline history={cell.history} currentPrice={effPrice} />
              ) : cell.lastError && effPrice !== null ? (
                <Tooltip label={cell.lastError}>
                  <span className="pb-comp-stale-warn">
                    <IconAlertTriangle size={12} /> застаріла
                  </span>
                </Tooltip>
              ) : null}
            </div>

            <div className="pb-comp-actions">
              {safeHttpUrl(cell.productUrl) ? (
                <Tooltip label={`Відкрити на ${site.name}`}>
                  <ActionIcon
                    component="a"
                    href={safeHttpUrl(cell.productUrl)!}
                    target="_blank"
                    rel="noopener noreferrer"
                    size={20}
                    variant="subtle"
                    color="gray"
                    aria-label={`Відкрити сторінку на ${site.name}`}
                  >
                    <IconExternalLink size={12} />
                  </ActionIcon>
                </Tooltip>
              ) : null}
              {canEdit ? (
                <Tooltip label="Оновити ціну зараз">
                  <ActionIcon
                    size={20}
                    variant="subtle"
                    color="gray"
                    loading={busy}
                    aria-label={`Оновити ціну з ${site.name}`}
                    onClick={() => void onRefreshCell(cell.linkId)}
                  >
                    <IconRefresh size={12} />
                  </ActionIcon>
                </Tooltip>
              ) : null}
              <Tooltip label="Деталі, ручна ціна та історія">
                <ActionIcon
                  size={20}
                  variant="subtle"
                  color="gray"
                  aria-label="Деталі прив’язки"
                  onClick={openDetails}
                >
                  {canEdit ? <IconPencil size={12} /> : <IconInfoCircle size={12} />}
                </ActionIcon>
              </Tooltip>
            </div>
          </div>
        </div>
      </Popover.Target>

      <Popover.Dropdown className="pb-cell-popover">
        <Stack gap={10}>
          <Group justify="space-between" align="flex-start" wrap="nowrap">
            <div style={{ minWidth: 0 }}>
              <Group gap={6} wrap="nowrap">
                <span className="pb-site-dot" style={{ backgroundColor: site.color || '#00a046' }} />
                <Text fw={700} size="sm" truncate>
                  {site.name}
                </Text>
                <Badge size="xs" variant="light" color={cell.inStock === false ? 'gray' : 'brand'}>
                  {stockLabel}
                </Badge>
              </Group>
              {cell.externalTitle ? (
                <Text size="xs" c="dimmed" lineClamp={2} mt={2}>
                  {cell.externalTitle}
                </Text>
              ) : null}
            </div>
            {safeHttpUrl(cell.productUrl) ? (
              <ActionIcon
                component="a"
                href={safeHttpUrl(cell.productUrl)!}
                target="_blank"
                rel="noopener noreferrer"
                size="sm"
                variant="light"
                color="gray"
                aria-label="Відкрити оригінал"
              >
                <IconExternalLink size={14} />
              </ActionIcon>
            ) : null}
          </Group>

          <div className="pb-popover-kv">
            <div>
              <span>Джерело даних</span>
              <strong>{isManual ? 'Задано вручну' : methodLabel}</strong>
            </div>
            <div>
              <span>Артикул конкурента</span>
              <strong className="app-number">{cell.externalSku || '—'}</strong>
            </div>
            <div>
              <span>Оновлено</span>
              <strong>{formatDateTimeShort(cell.lastParsedAt)}</strong>
            </div>
            <div>
              <span>Зчитана ціна</span>
              <strong className="app-money">{formatMoneyCompact(cell.price)}</strong>
            </div>
          </div>

          {cell.lastError ? (
            <Alert color="orange" p="xs" icon={<IconAlertTriangle size={15} />}>
              <Text size="xs">{cell.lastError}</Text>
            </Alert>
          ) : null}

          {canEdit ? (
            <>
              <TextInput
                label="Посилання на товар"
                size="xs"
                radius="md"
                value={editUrl}
                onChange={(e) => setEditUrl(e.currentTarget.value)}
                placeholder="https://..."
              />
              <Group align="flex-end" gap={6} wrap="nowrap">
                <TextInput
                  label="Ручна ціна, грн"
                  size="xs"
                  radius="md"
                  style={{ flex: 1 }}
                  inputMode="decimal"
                  placeholder="Автоматично із сайту"
                  value={manualInput}
                  onChange={(e) => setManualInput(e.currentTarget.value)}
                />
                {manualInput ? (
                  <Button
                    size="xs"
                    radius="xl"
                    variant="subtle"
                    color="gray"
                    onClick={() => setManualInput('')}
                  >
                    Авто
                  </Button>
                ) : null}
              </Group>
            </>
          ) : null}

          {cell.history && cell.history.length > 0 ? (
            <div className="pb-history-box">
              <Text size="xs" fw={600} mb={4}>
                Історія знімків ({cell.history.length})
              </Text>
              <div className="pb-history-list">
                {cell.history
                  .slice(-6)
                  .reverse()
                  .map((pt, idx) => (
                    <div key={`${pt.capturedAt}-${idx}`} className="pb-history-row">
                      <span>{formatDateTimeShort(pt.capturedAt)}</span>
                      <span className={`pb-stock-dot is-${pt.inStock === false ? 'out' : 'in'}`} />
                      <strong className="app-money">{formatMoneyCompact(pt.price)}</strong>
                    </div>
                  ))}
              </div>
            </div>
          ) : null}

          {canEdit ? (
            <Group justify="space-between" mt={2}>
              <Button
                size="xs"
                radius="xl"
                color="red"
                variant="subtle"
                leftSection={<IconTrash size={13} />}
                loading={busy}
                onClick={() => {
                  setPopoverOpen(false)
                  void onDeleteLink(cell.linkId, row.productId, site.id)
                }}
              >
                Відв’язати
              </Button>
              <Group gap={6}>
                <Button
                  size="xs"
                  radius="xl"
                  variant="default"
                  loading={busy}
                  disabled={!looksLikeHttpUrl(editUrl)}
                  onClick={() => void handleSavePopover(false)}
                >
                  Зберегти
                </Button>
                <Button
                  size="xs"
                  radius="xl"
                  color="brand"
                  leftSection={<IconCheck size={13} />}
                  loading={busy}
                  disabled={!looksLikeHttpUrl(editUrl)}
                  onClick={() => void handleSavePopover(true)}
                >
                  Оновити
                </Button>
              </Group>
            </Group>
          ) : null}
        </Stack>
      </Popover.Dropdown>
    </Popover>
  )
}
