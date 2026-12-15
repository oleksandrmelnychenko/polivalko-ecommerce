import { ProductCode } from '@/shared/ui/ProductCode'
import {
  Alert,
  Badge,
  Button,
  Group,
  Progress,
  Stack,
  Text,
} from '@mantine/core'
import {
  IconAlertTriangle,
  IconArrowRight,
  IconCheck,
  IconRefresh,
} from '@tabler/icons-react'
import { useMemo, useState } from 'react'
import { fieldErrors, NETWORK_ERROR, problemMessage } from '@/shared/api/problem'
import { AppEditorModal } from '@/shared/ui/AppEditorModal'
import { notifyError, notifySuccess } from '@/shared/ui/notify'
import { applyUpstreamPriceChanges } from '../api/priceBenchmarksApi'
import type {
  AdjustUpstreamPriceChange,
  AdjustUpstreamPriceConflict,
  PriceBenchmarkRowDto,
  WorkspaceFormulaDto,
} from '../api/types'
import {
  computeCompetitorDiffPct,
  computeMarginInfo,
  formatMoneyCompact,
  formatSignedPercent,
  parsePriceDraft,
  round2,
  toFinitePositive,
  type BenchmarkRowDraft,
} from '../lib/formulaEngine'

export type ApplyPricesModalProps = {
  opened: boolean
  rows: readonly PriceBenchmarkRowDto[]
  drafts: Readonly<Record<string, BenchmarkRowDraft>>
  formula: WorkspaceFormulaDto
  onClose: () => void
  onAppliedSuccess: (appliedProductIds: string[]) => void
  onRefreshMatrix: () => void
}

type PreparedChangeRow = {
  row: PriceBenchmarkRowDto
  newPrice: number
  newOldPrice: number | null
  replaceOldPrice: boolean
  deltaUah: number
  deltaPct: number | null
  belowCost: boolean
  marginPct: number | null
  marginWarn: boolean
  payload: AdjustUpstreamPriceChange
}

export function ApplyPricesModal({
  opened,
  rows,
  drafts,
  formula,
  onClose,
  onAppliedSuccess,
  onRefreshMatrix,
}: ApplyPricesModalProps) {
  const [submitting, setSubmitting] = useState(false)
  const [progressPct, setProgressPct] = useState(0)
  const [saveError, setSaveError] = useState<string | null>(null)
  const [conflictItems, setConflictItems] = useState<{ sku: string; name: string; reason: string }[]>([])

  const prepared = useMemo<PreparedChangeRow[]>(() => {
    const out: PreparedChangeRow[] = []
    for (const row of rows) {
      const draft = drafts[row.productId]
      if (!draft) continue
      const newPrice = parsePriceDraft(draft.priceInput)
      if (newPrice === null || newPrice <= 0) continue

      const expectedPrice = round2(row.price)
      const expectedOldPrice = toFinitePositive(row.oldPrice)

      let replaceOldPrice = false
      let oldPrice: number | null = null

      if (draft.oldPriceMode === 'set') {
        const parsedOld = parsePriceDraft(draft.oldPriceInput)
        if (parsedOld === null || parsedOld <= newPrice) continue
        replaceOldPrice = true
        oldPrice = parsedOld
      } else if (draft.oldPriceMode === 'clear') {
        replaceOldPrice = true
        oldPrice = null
      } else if (expectedOldPrice !== null && (expectedOldPrice > expectedPrice) !== (expectedOldPrice > newPrice)) {
        // Prevent compare_at_conflict when new retail price crosses existing compare-at price
        replaceOldPrice = true
        oldPrice = expectedOldPrice > newPrice ? expectedOldPrice : null
      }

      if (Math.abs(newPrice - expectedPrice) < 0.009 && (!replaceOldPrice || oldPrice === expectedOldPrice)) {
        continue
      }

      const effectiveNewOld = replaceOldPrice ? oldPrice : expectedOldPrice
      const margin = computeMarginInfo(
        newPrice,
        row.purchaseCost,
        formula.minMarginPercent,
        formula.minMarkupFixed,
      )

      out.push({
        row,
        newPrice,
        newOldPrice: effectiveNewOld,
        replaceOldPrice,
        deltaUah: round2(newPrice - expectedPrice),
        deltaPct: computeCompetitorDiffPct(newPrice, expectedPrice),
        belowCost: margin?.belowCost ?? false,
        marginPct: margin?.marginPct ?? null,
        marginWarn: margin?.hasWarning ?? false,
        payload: {
          productId: row.productId,
          expectedSku: row.sku,
          expectedPrice,
          expectedOldPrice,
          expectedPriceUpdatedAt: row.priceUpdatedAt,
          price: newPrice,
          replaceOldPrice,
          oldPrice,
        },
      })
    }
    return out
  }, [drafts, formula.minMarginPercent, formula.minMarkupFixed, rows])

  const belowCostCount = prepared.filter((item) => item.belowCost).length
  const marginWarnCount = prepared.filter((item) => item.marginWarn).length
  const raisedCount = prepared.filter((item) => item.deltaUah > 0).length
  const loweredCount = prepared.filter((item) => item.deltaUah < 0).length

  async function handleConfirmApply() {
    if (submitting || prepared.length === 0) return
    setSubmitting(true)
    setSaveError(null)
    setConflictItems([])
    setProgressPct(5)

    const appliedIds: string[] = []
    let updatedTotal = 0

    try {
      const totalChunks = Math.ceil(prepared.length / 200)
      for (let chunkIdx = 0; chunkIdx < totalChunks; chunkIdx++) {
        const slice = prepared.slice(chunkIdx * 200, (chunkIdx + 1) * 200)
        const changes = slice.map((item) => item.payload)
        const result = await applyUpstreamPriceChanges(changes)

        if (!result.response.ok || !result.data) {
          if (result.response.status === 409) {
            const conflictBody = result.error as AdjustUpstreamPriceConflict | undefined
            const byId = new Map(rows.map((r) => [r.productId, r]))
            const mapped = (conflictBody?.conflicts ?? []).map((c) => {
              const found = byId.get(c.productId)
              return {
                sku: found?.sku ?? c.productId,
                name: found?.name ?? 'Товар',
                reason: c.reason,
              }
            })
            setConflictItems(mapped)
            setSaveError(
              'Дані застаріли: ціну частини товарів уже змінив інший працівник або облік. Оновіть таблицю й повторіть.',
            )
          } else {
            setSaveError(
              fieldErrors(result.error).changes ??
                problemMessage(result.error, 'Не вдалося застосувати нові ціни.'),
            )
          }
          if (appliedIds.length > 0) {
            onAppliedSuccess(appliedIds)
          }
          return
        }

        updatedTotal += result.data.updated
        for (const item of slice) {
          appliedIds.push(item.row.productId)
        }
        setProgressPct(Math.round(((chunkIdx + 1) / totalChunks) * 100))
      }

      notifySuccess(`Застосовано нові ціни для ${updatedTotal} товарів`)
      onAppliedSuccess(appliedIds)
      onClose()
    } catch {
      setSaveError(NETWORK_ERROR)
      notifyError(NETWORK_ERROR)
    } finally {
      setSubmitting(false)
    }
  }

  return (
    <AppEditorModal
      opened={opened}
      onClose={onClose}
      size="wide"
      title={`Перевірка та застосування нових цін (${prepared.length})`}
      footer={
        <Group justify="space-between" w="100%">
          <Group gap={8}>
            <Badge variant="light" color="teal">
              Підвищення: {raisedCount}
            </Badge>
            <Badge variant="light" color="blue">
              Зниження: {loweredCount}
            </Badge>
            {marginWarnCount > 0 ? (
              <Badge variant="light" color="red">
                Попереджень маржі: {marginWarnCount}
              </Badge>
            ) : null}
          </Group>

          <Group gap={8}>
            <Button variant="default" disabled={submitting} onClick={onClose}>
              Повернутись до редагування
            </Button>
            <Button
              color="brand"
              leftSection={<IconCheck size={16} />}
              loading={submitting}
              disabled={prepared.length === 0}
              onClick={() => void handleConfirmApply()}
            >
              Підтвердити й записати ціни ({prepared.length})
            </Button>
          </Group>
        </Group>
      }
    >
      <Stack gap={12}>
        {belowCostCount > 0 ? (
          <Alert color="red" icon={<IconAlertTriangle size={16} />}>
            Увага: для <b>{belowCostCount}</b> товарів нова ціна є <b>нижчою за закупівельну ціну</b>! Перевірте виділені рядки перед підтвердженням.
          </Alert>
        ) : null}

        {saveError ? (
          <Alert color="red" role="alert">
            <Stack gap={8}>
              <Text size="sm">{saveError}</Text>
              {conflictItems.length > 0 ? (
                <div className="pb-conflict-list">
                  {conflictItems.slice(0, 8).map((c, idx) => (
                    <Text key={`${c.sku}-${idx}`} size="xs">
                      • <b>{c.sku}</b> ({c.name}): {c.reason}
                    </Text>
                  ))}
                </div>
              ) : null}
              <Group>
                <Button
                  size="xs"
                  variant="white"
                  color="red"
                  leftSection={<IconRefresh size={14} />}
                  onClick={() => {
                    onRefreshMatrix()
                    onClose()
                  }}
                >
                  Оновити таблицю
                </Button>
              </Group>
            </Stack>
          </Alert>
        ) : null}

        {submitting && prepared.length > 200 ? (
          <div>
            <Text size="xs" c="dimmed" mb={4}>
              Застосування пакетів змін (по 200 товарів)...
            </Text>
            <Progress value={progressPct} color="brand" animated />
          </div>
        ) : null}

        <div className="pb-discover-table-wrap">
          <table className="pb-discover-table">
            <thead>
              <tr>
                <th>Товар</th>
                <th style={{ textAlign: 'right' }}>Собівартість</th>
                <th style={{ textAlign: 'right' }}>Поточна → Нова ціна</th>
                <th style={{ textAlign: 'right' }}>Зміна</th>
                <th style={{ textAlign: 'right' }}>Стара ціна</th>
                <th style={{ textAlign: 'right' }}>Нова маржа</th>
              </tr>
            </thead>
            <tbody>
              {prepared.map((item) => (
                <tr key={item.row.productId} className={item.belowCost ? 'is-danger-row' : undefined}>
                  <td>
                    <Text size="xs" fw={600} lineClamp={1}>
                      {item.row.name}
                    </Text>
                    <ProductCode id={item.row.productId} /><span className="pb-discover-sub">Арт. {item.row.sku}</span>
                  </td>
                  <td style={{ textAlign: 'right' }}>
                    <span className="app-money">{formatMoneyCompact(item.row.purchaseCost)}</span>
                  </td>
                  <td style={{ textAlign: 'right' }}>
                    <Group gap={6} justify="flex-end" wrap="nowrap">
                      <span className="pb-muted-price">{formatMoneyCompact(item.row.price)}</span>
                      <IconArrowRight size={12} color="var(--mantine-color-gray-5)" />
                      <strong className="app-money">{formatMoneyCompact(item.newPrice)}</strong>
                    </Group>
                  </td>
                  <td style={{ textAlign: 'right' }}>
                    <span
                      className={`pb-diff-chip ${item.deltaUah > 0 ? 'is-good' : item.deltaUah < 0 ? 'is-warn' : 'is-neutral'}`}
                    >
                      {item.deltaUah > 0 ? '+' : ''}
                      {formatMoneyCompact(item.deltaUah)} ({formatSignedPercent(item.deltaPct)})
                    </span>
                  </td>
                  <td style={{ textAlign: 'right' }}>
                    <span className="pb-discover-sub">
                      {item.newOldPrice ? formatMoneyCompact(item.newOldPrice) : 'Без перекресленої'}
                    </span>
                  </td>
                  <td style={{ textAlign: 'right' }}>
                    {item.marginPct !== null ? (
                      <Badge
                        size="xs"
                        variant="light"
                        color={item.belowCost ? 'red' : item.marginWarn ? 'orange' : 'brand'}
                      >
                        {item.marginPct.toFixed(1)}%
                      </Badge>
                    ) : (
                      <span className="pb-muted-dash">—</span>
                    )}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </Stack>
    </AppEditorModal>
  )
}
