import {
  Button,
  Collapse,
  Group,
  NumberInput,
  Select,
  Switch,
} from '@mantine/core'
import {
  IconCalculator,
  IconChevronDown,
  IconChevronUp,
  IconDeviceFloppy,
  IconRotate2,
  IconWand,
} from '@tabler/icons-react'
import { useState } from 'react'
import type {
  FormulaBaseSource,
  FormulaOldPriceRule,
  FormulaRoundingMode,
  PriceBenchmarkSiteDto,
  WorkspaceFormulaDto,
} from '../api/types'
import {
  BASE_SOURCE_OPTIONS,
  OLD_PRICE_RULE_OPTIONS,
  ROUNDING_MODE_OPTIONS,
} from '../lib/formulaEngine'

export type FormulaConstructorPanelProps = {
  formula: WorkspaceFormulaDto
  sites: readonly PriceBenchmarkSiteDto[]
  canEdit: boolean
  formulaDirty: boolean
  savingFormula: boolean
  selectedCount: number
  applicableCount: number
  dirtyRowsCount: number
  onChange: (next: WorkspaceFormulaDto) => void
  onSaveFormula: () => void
  onFillDraftFromFormula: () => void
  onResetDrafts: () => void
}

function FormulaNumberField({
  label,
  placeholder,
  value,
  nullable = false,
  allowNegative = true,
  disabled = false,
  onChangeValue,
}: {
  label: string
  placeholder: string
  value: number | null
  nullable?: boolean
  allowNegative?: boolean
  disabled?: boolean
  onChangeValue: (next: number | null) => void
}) {
  const [state, setState] = useState<{ synced: number | null; raw: string | number }>({
    synced: value,
    raw: value ?? '',
  })

  // Sync raw input when external formula value changes (preset button or workspace switch)
  const displayValue = state.synced !== value ? (value ?? '') : state.raw
  if (state.synced !== value) {
    setState({ synced: value, raw: value ?? '' })
  }

  return (
    <NumberInput
      label={label}
      size="xs"
      placeholder={placeholder}
      hideControls
      decimalScale={2}
      allowNegative={allowNegative}
      disabled={disabled}
      value={displayValue}
      onChange={(nextRaw) => {
        if (typeof nextRaw === 'number' && Number.isFinite(nextRaw)) {
          const normalized = allowNegative ? nextRaw : Math.abs(nextRaw)
          setState({ synced: normalized, raw: normalized })
          onChangeValue(normalized)
          return
        }

        const trimmed = String(nextRaw).trim()
        if (trimmed === '' || trimmed === '-' || trimmed === '+' || trimmed === '.' || trimmed === ',') {
          const fallback = nullable ? null : 0
          setState({ synced: fallback, raw: nextRaw })
          onChangeValue(fallback)
          return
        }

        const parsed = Number.parseFloat(trimmed.replace(',', '.'))
        if (Number.isFinite(parsed)) {
          const normalized = allowNegative ? parsed : Math.abs(parsed)
          setState({ synced: normalized, raw: nextRaw })
          onChangeValue(normalized)
        } else {
          const fallback = nullable ? null : 0
          setState({ synced: fallback, raw: nextRaw })
          onChangeValue(fallback)
        }
      }}
      onBlur={() => {
        if (!nullable && (displayValue === '' || displayValue === '-' || displayValue === '+')) {
          setState({ synced: 0, raw: 0 })
        }
      }}
    />
  )
}

function summarizeFormula(formula: WorkspaceFormulaDto, sites: readonly PriceBenchmarkSiteDto[]): string {
  const baseLabel =
    formula.baseSource === 'specific_site'
      ? `Сайт «${sites.find((s) => s.id === formula.specificSiteId)?.name ?? 'обраний'}»`
      : (BASE_SOURCE_OPTIONS.find((o) => o.value === formula.baseSource)?.label ?? formula.baseSource)

  const parts = [baseLabel]
  if (formula.adjustmentPercent !== 0) {
    parts.push(`${formula.adjustmentPercent > 0 ? '+' : ''}${formula.adjustmentPercent}%`)
  }
  if (formula.adjustmentFixed !== 0) {
    parts.push(`${formula.adjustmentFixed > 0 ? '+' : ''}${formula.adjustmentFixed} ₴`)
  }
  if (formula.minMarginPercent !== null) {
    parts.push(`маржа ≥ ${formula.minMarginPercent}%`)
  }
  if (formula.minMarkupFixed !== null) {
    parts.push(`націнка ≥ ${formula.minMarkupFixed} ₴`)
  }
  const roundLabel = ROUNDING_MODE_OPTIONS.find((o) => o.value === formula.roundingMode)?.label
  if (roundLabel && formula.roundingMode !== 'none') {
    parts.push(roundLabel.toLowerCase())
  }
  return parts.join(' · ')
}

export function FormulaConstructorPanel({
  formula,
  sites,
  canEdit,
  formulaDirty,
  savingFormula,
  selectedCount,
  applicableCount,
  dirtyRowsCount,
  onChange,
  onSaveFormula,
  onFillDraftFromFormula,
  onResetDrafts,
}: FormulaConstructorPanelProps) {
  const [expanded, setExpanded] = useState(false)

  function patch(partial: Partial<WorkspaceFormulaDto>) {
    onChange({ ...formula, ...partial })
  }

  function applyQuickPreset(preset: 'undercut_1pct' | 'parity' | 'avg_market' | 'cost_plus_35') {
    if (preset === 'undercut_1pct') {
      onChange({
        ...formula,
        baseSource: 'min_competitor',
        adjustmentPercent: -1,
        adjustmentFixed: 0,
        roundingMode: '9',
      })
    } else if (preset === 'parity') {
      onChange({
        ...formula,
        baseSource: 'min_competitor',
        adjustmentPercent: 0,
        adjustmentFixed: 0,
        roundingMode: 'int',
      })
    } else if (preset === 'avg_market') {
      onChange({
        ...formula,
        baseSource: 'avg_competitor',
        adjustmentPercent: -2,
        adjustmentFixed: 0,
        roundingMode: '9',
      })
    } else {
      onChange({
        ...formula,
        baseSource: 'purchase_cost',
        adjustmentPercent: 35,
        adjustmentFixed: 0,
        roundingMode: '9',
      })
    }
  }

  const siteOptions = sites.map((s) => ({ value: s.id, label: s.name }))

  const activePreset =
    formula.baseSource === 'min_competitor' &&
    formula.adjustmentPercent === -1 &&
    formula.adjustmentFixed === 0 &&
    formula.roundingMode === '9'
      ? 'undercut_1pct'
      : formula.baseSource === 'min_competitor' &&
          formula.adjustmentPercent === 0 &&
          formula.adjustmentFixed === 0 &&
          formula.roundingMode === 'int'
        ? 'parity'
        : formula.baseSource === 'avg_competitor' &&
            formula.adjustmentPercent === -2 &&
            formula.adjustmentFixed === 0 &&
            formula.roundingMode === '9'
          ? 'avg_market'
          : formula.baseSource === 'purchase_cost' &&
              formula.adjustmentPercent === 35 &&
              formula.adjustmentFixed === 0 &&
              formula.roundingMode === '9'
            ? 'cost_plus_35'
            : null

  return (
    <section className="pb-formula-panel" aria-label="Правила ціноутворення">
      <div className="pb-formula-header">
        <button
          type="button"
          className="pb-formula-toggle"
          onClick={() => setExpanded((v) => !v)}
          aria-expanded={expanded}
        >
          <span className="pb-formula-badge-icon">
            <IconCalculator size={13} />
          </span>
          <span className="pb-formula-title">Формула</span>
          <span className="pb-formula-equation">{summarizeFormula(formula, sites)}</span>
          {expanded ? <IconChevronUp size={14} /> : <IconChevronDown size={14} />}
        </button>

        <Group gap={6} wrap="wrap">
          {canEdit && formulaDirty ? (
            <Button
              size="xs"
              radius="xl"
              variant="default"
              leftSection={<IconDeviceFloppy size={13} />}
              loading={savingFormula}
              onClick={onSaveFormula}
            >
              Зберегти формулу
            </Button>
          ) : null}
          {canEdit && dirtyRowsCount > 0 ? (
            <Button
              size="xs"
              radius="xl"
              variant="subtle"
              color="gray"
              leftSection={<IconRotate2 size={13} />}
              onClick={onResetDrafts}
            >
              Скинути ({dirtyRowsCount})
            </Button>
          ) : null}
          {canEdit && (expanded || applicableCount > 0) ? (
            <Button
              size="xs"
              radius="xl"
              color="brand"
              leftSection={<IconWand size={13} />}
              disabled={applicableCount === 0}
              onClick={onFillDraftFromFormula}
            >
              Заповнити за формулою
              {selectedCount > 0 ? ` (${selectedCount})` : applicableCount > 0 ? ` (${applicableCount})` : ''}
            </Button>
          ) : null}
        </Group>
      </div>

      <Collapse expanded={expanded}>
        <div className="pb-formula-body">
          <div className="pb-formula-presets">
            <span className="pb-formula-presets-label">Стратегії:</span>
            <button
              type="button"
              className={`pb-preset-chip ${activePreset === 'undercut_1pct' ? 'is-selected' : ''}`}
              disabled={!canEdit}
              onClick={() => applyQuickPreset('undercut_1pct')}
            >
              −1% від мін. (...9 ₴)
            </button>
            <button
              type="button"
              className={`pb-preset-chip ${activePreset === 'parity' ? 'is-selected' : ''}`}
              disabled={!canEdit}
              onClick={() => applyQuickPreset('parity')}
            >
              На рівні мін.
            </button>
            <button
              type="button"
              className={`pb-preset-chip ${activePreset === 'avg_market' ? 'is-selected' : ''}`}
              disabled={!canEdit}
              onClick={() => applyQuickPreset('avg_market')}
            >
              Середня −2%
            </button>
            <button
              type="button"
              className={`pb-preset-chip ${activePreset === 'cost_plus_35' ? 'is-selected' : ''}`}
              disabled={!canEdit}
              onClick={() => applyQuickPreset('cost_plus_35')}
            >
              Собівартість +35%
            </button>

            <Switch
              size="xs"
              color="brand"
              ml="auto"
              disabled={!canEdit}
              label="Ігнорувати «Немає в наявності»"
              checked={formula.ignoreOutOfStockCompetitors}
              onChange={(e) => patch({ ignoreOutOfStockCompetitors: e.currentTarget.checked })}
            />
          </div>

          <div className="pb-formula-grid">
            <Select
              label="База розрахунку"
              size="xs"
              disabled={!canEdit}
              data={BASE_SOURCE_OPTIONS}
              value={formula.baseSource}
              onChange={(v) => patch({ baseSource: (v as FormulaBaseSource) ?? 'min_competitor' })}
            />

            {formula.baseSource === 'specific_site' ? (
              <Select
                label="Орієнтир (сайт)"
                size="xs"
                placeholder="Оберіть сайт"
                disabled={!canEdit}
                data={siteOptions}
                value={formula.specificSiteId}
                onChange={(v) => patch({ specificSiteId: v })}
              />
            ) : null}

            <FormulaNumberField
              label="Відхилення, ± %"
              placeholder="0"
              disabled={!canEdit}
              value={formula.adjustmentPercent}
              onChangeValue={(next) => patch({ adjustmentPercent: next ?? 0 })}
            />

            <FormulaNumberField
              label="Коригування, ± грн"
              placeholder="0"
              disabled={!canEdit}
              value={formula.adjustmentFixed}
              onChangeValue={(next) => patch({ adjustmentFixed: next ?? 0 })}
            />

            <FormulaNumberField
              label="Мін. маржа, %"
              placeholder="—"
              nullable
              disabled={!canEdit}
              value={formula.minMarginPercent}
              onChangeValue={(next) => patch({ minMarginPercent: next })}
            />

            <FormulaNumberField
              label="Мін. націнка, грн"
              placeholder="—"
              nullable
              disabled={!canEdit}
              value={formula.minMarkupFixed}
              onChangeValue={(next) => patch({ minMarkupFixed: next })}
            />

            <FormulaNumberField
              label="Макс. крок, ±%"
              placeholder="—"
              nullable
              allowNegative={false}
              disabled={!canEdit}
              value={formula.maxChangePercent}
              onChangeValue={(next) => patch({ maxChangePercent: next !== null && next > 0 ? next : null })}
            />

            <Select
              label="Округлення"
              size="xs"
              disabled={!canEdit}
              data={ROUNDING_MODE_OPTIONS}
              value={formula.roundingMode}
              onChange={(v) => patch({ roundingMode: (v as FormulaRoundingMode) ?? 'int' })}
            />

            <Select
              label="Стара ціна"
              size="xs"
              disabled={!canEdit}
              data={OLD_PRICE_RULE_OPTIONS}
              value={formula.oldPriceRule}
              onChange={(v) => patch({ oldPriceRule: (v as FormulaOldPriceRule) ?? 'unchanged' })}
            />
          </div>
        </div>
      </Collapse>
    </section>
  )
}
