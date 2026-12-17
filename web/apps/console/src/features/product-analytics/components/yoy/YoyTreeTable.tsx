import { ProductCode } from '@/shared/ui/ProductCode'
import { Button, Loader } from '@mantine/core'
import {
  IconAlertTriangle,
  IconArrowDown,
  IconArrowsSort,
  IconArrowUp,
  IconArrowUpRight,
  IconChartLine,
  IconChevronDown,
  IconChevronRight,
  IconFolder,
  IconFolderOpen,
  IconPackage,
  IconRefresh,
  IconTag,
  IconTruckDelivery,
} from '@tabler/icons-react'
import { Fragment, memo, useMemo, type ReactNode } from 'react'
import { Link } from 'react-router-dom'
import { cleanProductName } from '@/shared/lib/cleanProductName'
import type {
  YoyCategoryMonthsResponse,
  YoyCategoryNode,
  YoyDelta,
  YoyDeltaStatus,
  YoyGroupBy,
  YoyMetric,
  YoyProductMonthsResponse,
  YoyProductRow,
  YoySortKey,
  YoyTrend,
  YoyWindowMode,
  YoyYearCell,
} from '../../api/businessAnalytics'
import { YoyCategoryDetailRow, YoyProductDetailRow, type WindowHighlight } from './YoyProductDetailRow'
import {
  computeClientDelta,
  deltaForMetric,
  formatDeltaAbs,
  formatDeltaPct,
  formatMarginPp,
  formatMoneyExact,
  formatMoneyShort,
  formatQtyValue,
  formatSharePct,
  formatSignedPct,
  formatYoyUnit,
  matchesTrendFilter,
  metricValueFromCell,
  sortYoyItems,
} from './yoyUtils'

export type LoadedCategoryProducts = {
  rows: YoyProductRow[]
  total: number
  page: number
  totalPages: number
  loading: boolean
  error: string | null
  serverFiltered?: boolean
}

export type LoadedProductMonths = {
  data?: YoyProductMonthsResponse
  loading: boolean
  error: string | null
}

export type LoadedCategoryMonths = {
  data?: YoyCategoryMonthsResponse
  loading: boolean
  error: string | null
}

type Props = {
  years: string[]
  partialYear: string | null
  unstartedYear?: string | null
  windowMode: YoyWindowMode
  windowLabel: string
  fromMonth: number
  toMonth: number
  asOfMonth: number
  baseYear: string | null
  compareYear: string | null
  metric: YoyMetric
  groupBy: YoyGroupBy
  trend: YoyTrend
  sort: YoySortKey
  showMixColumns?: boolean
  demandScopeParams?: { org?: string; store?: string }
  onSortChange: (next: YoySortKey) => void
  nodes: YoyCategoryNode[]
  grandByYear: Record<string, YoyYearCell>
  grandDelta: YoyDelta
  grandMixedUnits: boolean
  grandUnit: string
  expandedNodes: ReadonlySet<string>
  expandedCategoryCharts: ReadonlySet<string>
  expandedProducts: ReadonlySet<string>
  highlightedNodeId: string | null
  searchActive: boolean
  productsCache: ReadonlyMap<string, LoadedCategoryProducts>
  monthsCache: ReadonlyMap<string, LoadedProductMonths>
  categoryMonthsCache: ReadonlyMap<string, LoadedCategoryMonths>
  onToggleNode: (node: YoyCategoryNode) => void
  onToggleCategoryChart: (node: YoyCategoryNode) => void
  onRetryCategoryChart: (categoryId: string) => void
  onToggleDirectBucket: (categoryId: string) => void
  onLoadMoreProducts: (categoryId: string) => void
  onRetryCategoryProducts: (categoryId: string) => void
  onToggleProduct: (product: YoyProductRow) => void
  onRetryProductMonths: (product: YoyProductRow) => void
}

function cellTooltip(
  label: string,
  year: string,
  cell: YoyYearCell | undefined,
  unit: string,
  mixedUnits: boolean,
): string {
  if (!cell) return `${label} · ${year}: продажів не було`
  const parts = [`${label} · ${year}`, `Оборот: ${formatMoneyExact(cell.net)} ₴`]
  if (cell.returns > 0) parts.push(`Повернення: ${formatMoneyExact(cell.returns)} ₴`)
  if (!mixedUnits && cell.qty !== null) {
    parts.push(`Кількість: ${formatQtyValue(cell.qty, formatYoyUnit(unit))}`)
  } else if (mixedUnits) {
    parts.push('Кількість: різні одиниці виміру')
  }
  if (!mixedUnits && cell.avgPrice !== null) parts.push(`Середня ціна: ${formatMoneyExact(cell.avgPrice)} ₴`)
  if (cell.profit !== null) {
    const cov = cell.coverage !== null ? ` (із собівартістю ${Math.round(cell.coverage * 100)}%)` : ''
    parts.push(`Прибуток: ${formatMoneyExact(cell.profit)} ₴${cov}`)
  }
  if (cell.margin != null) parts.push(`Валова маржа: ${(cell.margin * 100).toFixed(1).replace('.', ',')}%`)
  return parts.join(' · ')
}

function SortHeaderButton({
  active,
  dir,
  label,
  title,
  align = 'right',
  onClick,
}: {
  active: boolean
  dir: 'asc' | 'desc' | null
  label: ReactNode
  title?: string
  align?: 'left' | 'right'
  onClick: () => void
}) {
  const Icon = active ? (dir === 'asc' ? IconArrowUp : IconArrowDown) : IconArrowsSort
  return (
    <button
      type="button"
      className="yoy-th-btn"
      data-align={align}
      data-active={active || undefined}
      title={title}
      onClick={onClick}
    >
      <span>{label}</span>
      <Icon size={12} stroke={1.9} aria-hidden="true" className="yoy-th-icon" />
    </button>
  )
}

function ariaSortFor(active: boolean, dir: 'asc' | 'desc' | null): 'ascending' | 'descending' | 'none' {
  if (!active || !dir) return 'none'
  return dir === 'asc' ? 'ascending' : 'descending'
}

function buildDemandLink(productId: string, scope?: { org?: string; store?: string }): string {
  const q = new URLSearchParams()
  q.set('tab', 'demand')
  q.set('product', productId)
  if (scope?.org) q.set('org', scope.org)
  if (scope?.store) q.set('store', scope.store)
  return `/analytics/business?${q.toString()}`
}

function blockTone(
  abs: number | null,
  rowStatus: YoyDeltaStatus | undefined,
): YoyDeltaStatus | undefined {
  if (rowStatus === 'new' || rowStatus === 'lost') return rowStatus
  if (abs === null) return undefined
  if (abs > 0) return 'growing'
  if (abs < 0) return 'falling'
  return 'flat'
}

function renderMetricBlocks(params: {
  years: string[]
  byYear: Record<string, YoyYearCell> | undefined
  delta: YoyDelta | undefined
  metric: YoyMetric
  baseYear: string | null
  compareYear: string | null
  unit: string
  rawUnit: string
  mixedUnits: boolean
  label: string
  hasData?: boolean
  allowDelta?: boolean
}): ReactNode {
  const {
    years,
    byYear,
    delta,
    metric,
    baseYear,
    compareYear,
    unit,
    rawUnit,
    mixedUnits,
    label,
    hasData = true,
    allowDelta = true,
  } = params

  const moneyMetric: 'net' | 'profit' = metric === 'profit' ? 'profit' : 'net'
  const inlineUnit = unit && unit !== 'шт' ? unit : ''
  const mixedTooltip = 'У групі є товари з різними одиницями виміру'

  const moneyD = allowDelta && delta ? deltaForMetric(delta, moneyMetric) : null
  const moneyRowStatus =
    moneyMetric === 'profit' && moneyD?.abs === null ? undefined : delta?.status
  const moneyTone = moneyD ? blockTone(moneyD.abs, moneyRowStatus) : undefined
  const showMoneyPill = Boolean(
    allowDelta &&
      delta &&
      moneyD &&
      (moneyD.abs !== null || (moneyMetric !== 'profit' && (delta.status === 'new' || delta.status === 'lost'))),
  )
  const moneyDeltaText =
    allowDelta && moneyD && moneyD.abs !== null ? formatDeltaAbs(moneyD.abs, moneyMetric) : '—'

  const qtyAbs = allowDelta && !mixedUnits && delta ? delta.qtyAbs : null
  const qtyPct = allowDelta && !mixedUnits && delta ? delta.qtyPct : null
  const qtyTone = !mixedUnits && allowDelta ? blockTone(qtyAbs, delta?.status) : undefined
  const showQtyPill = Boolean(
    allowDelta &&
      !mixedUnits &&
      delta &&
      (qtyAbs !== null || delta.status === 'new' || delta.status === 'lost'),
  )
  const qtyDeltaText =
    qtyAbs !== null ? formatDeltaAbs(qtyAbs, 'qty', { unit: inlineUnit }) : '—'

  return (
    <>
      {/* Block 1: Money (net revenue or gross profit) */}
      {years.map((yr, idx) => {
        const cell = hasData ? byYear?.[yr] : undefined
        const val = metricValueFromCell(cell, moneyMetric)
        const text = val !== null ? formatMoneyShort(val) : '—'
        return (
          <td
            key={`m-${yr}`}
            className={`is-num yoy-col-year${idx > 0 ? ' yoy-cell-sep' : ''}`}
            data-compare={yr === compareYear || undefined}
            data-base={yr === baseYear || undefined}
            title={cellTooltip(label, yr, cell, rawUnit, mixedUnits)}
          >
            <span className="yoy-num-val" data-empty={val === null || undefined}>
              {text}
            </span>
          </td>
        )
      })}
      <td className="is-num yoy-col-delta yoy-sub-divider">
        <span
          className="yoy-delta-abs"
          data-tone={showMoneyPill ? moneyTone : undefined}
          data-empty={moneyDeltaText === '—' || undefined}
        >
          {moneyDeltaText}
        </span>
      </td>
      <td className="is-num yoy-pct-col">
        {showMoneyPill && moneyTone ? (
          <span className="yoy-delta-pill" data-tone={moneyTone}>
            {formatDeltaPct(moneyD?.pct, moneyTone)}
          </span>
        ) : (
          <span className="yoy-num-val" data-empty="true">
            —
          </span>
        )}
      </td>

      {/* Block 2: Units */}
      {years.map((yr, idx) => {
        const cell = hasData ? byYear?.[yr] : undefined
        const qtyVal = !mixedUnits && cell && cell.qty !== null ? cell.qty : null
        const text = qtyVal !== null ? formatQtyValue(qtyVal, inlineUnit) : '—'
        return (
          <td
            key={`q-${yr}`}
            className={`is-num yoy-col-qty${idx === 0 ? ' yoy-block-divider' : ' yoy-cell-sep'}`}
            data-compare={yr === compareYear || undefined}
            data-base={yr === baseYear || undefined}
            title={mixedUnits ? mixedTooltip : cellTooltip(label, yr, cell, rawUnit, mixedUnits)}
          >
            <span className="yoy-qty-val" data-empty={qtyVal === null || undefined}>
              {text}
            </span>
          </td>
        )
      })}
      <td className="is-num yoy-col-delta-qty yoy-sub-divider" title={mixedUnits ? mixedTooltip : undefined}>
        <span
          className="yoy-delta-qty-val"
          data-tone={showQtyPill ? qtyTone : undefined}
          data-empty={qtyDeltaText === '—' || undefined}
        >
          {qtyDeltaText}
        </span>
      </td>
      <td className="is-num yoy-pct-col" title={mixedUnits ? mixedTooltip : undefined}>
        {showQtyPill && qtyTone ? (
          <span className="yoy-delta-pill" data-tone={qtyTone}>
            {formatDeltaPct(qtyPct, qtyTone)}
          </span>
        ) : (
          <span className="yoy-num-val" data-empty="true">
            —
          </span>
        )}
      </td>
    </>
  )
}

function renderMixCells(
  compareCell: YoyYearCell | undefined,
  delta: YoyDelta | undefined,
  mixedUnits: boolean,
) {
  const marginPct = compareCell?.margin != null ? `${(compareCell.margin * 100).toFixed(1).replace('.', ',')}%` : null
  const marginDiff = delta?.marginDiff ?? null
  const pricePct = !mixedUnits ? (delta?.avgPricePct ?? null) : null
  const qtyPct = !mixedUnits ? (delta?.qtyPct ?? null) : null
  const mixTitle = [
    pricePct !== null ? `Середня ціна: ${formatSignedPct(pricePct)}` : null,
    qtyPct !== null ? `Кількість: ${formatSignedPct(qtyPct)}` : null,
  ]
    .filter(Boolean)
    .join(' · ')

  return (
    <>
      <td className="is-num yoy-col-margin yoy-block-divider">
        {marginPct ? (
          <div className="yoy-mix-cell">
            <span className="yoy-num-val">{marginPct}</span>
            {marginDiff !== null ? (
              <span
                className="yoy-mix-sub"
                data-tone={marginDiff > 0 ? 'up' : marginDiff < 0 ? 'down' : undefined}
              >
                {formatMarginPp(marginDiff)}
              </span>
            ) : null}
          </div>
        ) : (
          <span className="yoy-num-val" data-empty="true">
            —
          </span>
        )}
      </td>
      <td className="is-num yoy-col-mix" title={mixTitle || undefined}>
        {pricePct !== null || qtyPct !== null ? (
          <div className="yoy-mix-cell">
            {pricePct !== null ? (
              <span className="yoy-mix-sub" data-tone={pricePct > 0 ? 'up' : pricePct < 0 ? 'down' : undefined}>
                ціна {formatSignedPct(pricePct)}
              </span>
            ) : null}
            {qtyPct !== null ? (
              <span className="yoy-mix-sub" data-tone={qtyPct > 0 ? 'up' : qtyPct < 0 ? 'down' : undefined}>
                к-ть {formatSignedPct(qtyPct)}
              </span>
            ) : null}
          </div>
        ) : (
          <span className="yoy-num-val" data-empty="true">
            —
          </span>
        )}
      </td>
    </>
  )
}

const ProductRowItem = memo(function ProductRowItem({
  product,
  depth,
  years,
  baseYear,
  compareYear,
  metric,
  showMixColumns,
  demandScopeParams,
  grandCompareTotal,
  expanded,
  monthsState,
  windowHighlight,
  totalColSpan,
  onToggleProduct,
  onRetryProductMonths,
}: {
  product: YoyProductRow
  depth: number
  years: string[]
  baseYear: string | null
  compareYear: string | null
  metric: YoyMetric
  showMixColumns: boolean
  demandScopeParams?: { org?: string; store?: string }
  grandCompareTotal: number | null
  expanded: boolean
  monthsState: LoadedProductMonths | undefined
  windowHighlight: WindowHighlight
  totalColSpan: number
  onToggleProduct: (product: YoyProductRow) => void
  onRetryProductMonths: (product: YoyProductRow) => void
}) {
  const cleanName = cleanProductName(product.name)
  const unitText = formatYoyUnit(product.unit)
  const compareVal = compareYear ? metricValueFromCell(product.byYear[compareYear], metric) : null
  const indentPx = 8 + depth * 14
  const demandLink = buildDemandLink(product.id, demandScopeParams)

  return (
    <>
      <tr className="yoy-tr yoy-tr--product" data-expanded={expanded || undefined}>
        <td className="yoy-sticky-col">
          <div className="yoy-name-cell yoy-name-cell--product" style={{ paddingLeft: indentPx }}>
            <button
              type="button"
              className="yoy-row-trigger yoy-row-trigger--product"
              aria-expanded={expanded}
              title="Показати помісячну динаміку, графік, ціну і кількість"
              onClick={() => onToggleProduct(product)}
            >
              <span className="yoy-chevron-icon" aria-hidden="true">
                {expanded ? <IconChevronDown size={13} /> : <IconChevronRight size={13} />}
              </span>
              <span className="yoy-product-title">{cleanName}</span>
            </button>
            <div className="yoy-product-sub">
              <ProductCode id={product.id} />{product.sku ? <span className="yoy-sku">{product.sku}</span> : null}
              {product.brand ? <span className="yoy-brand-tag">{product.brand}</span> : null}
              {product.stock !== null ? (
                <span className="yoy-stock-pill" data-empty={product.stock <= 0 || undefined}>
                  <IconPackage size={11} aria-hidden="true" />
                  {product.stock <= 0 ? 'Немає (0)' : `Залишок: ${formatQtyValue(product.stock, unitText)}`}
                </span>
              ) : unitText ? (
                <span className="yoy-unit-tag">{unitText}</span>
              ) : null}
              {product.delta.avgPricePct !== null && Math.abs(product.delta.avgPricePct) >= 0.03 ? (
                <span
                  className="yoy-price-tag"
                  title={`Середня ціна змінилась на ${formatSignedPct(product.delta.avgPricePct)}`}
                >
                  ціна {formatSignedPct(product.delta.avgPricePct)}
                </span>
              ) : null}
              <Link
                to={demandLink}
                className="yoy-card-link"
                title="Відкрити товар у розділі «Попит і закупівлі»"
                onClick={(e) => e.stopPropagation()}
              >
                <IconTruckDelivery size={12} aria-hidden="true" />
              </Link>
              {product.catalogId ? (
                <Link
                  to={`/catalog/products/${encodeURIComponent(product.catalogId)}`}
                  className="yoy-card-link"
                  title="Відкрити картку товару в каталозі"
                  onClick={(e) => e.stopPropagation()}
                >
                  <IconArrowUpRight size={12} aria-hidden="true" />
                </Link>
              ) : null}
            </div>
          </div>
        </td>
        {renderMetricBlocks({
          years,
          byYear: product.byYear,
          delta: product.delta,
          metric,
          baseYear,
          compareYear,
          unit: unitText,
          rawUnit: product.unit,
          mixedUnits: false,
          label: cleanName,
          allowDelta: Boolean(baseYear),
        })}
        {showMixColumns ? renderMixCells(compareYear ? product.byYear[compareYear] : undefined, product.delta, false) : null}
        <td className={`is-num yoy-share-col${showMixColumns ? '' : ' yoy-block-divider'}`}>
          <span className="yoy-share-val">{metric === 'qty' ? '—' : formatSharePct(compareVal, grandCompareTotal)}</span>
        </td>
      </tr>
      {expanded ? (
        <YoyProductDetailRow
          data={monthsState?.data}
          loading={Boolean(monthsState?.loading)}
          error={monthsState?.error ?? null}
          metric={metric}
          baseYear={baseYear}
          compareYear={compareYear}
          windowByYear={product.byYear}
          windowHighlight={windowHighlight}
          demandLinkTo={demandLink}
          colSpan={totalColSpan}
          onRetry={() => onRetryProductMonths(product)}
        />
      ) : null}
    </>
  )
})

const CategoryProductsBlock = memo(function CategoryProductsBlock({
  catId,
  depth,
  inlineMatched,
  inlineTotal,
  state,
  years,
  baseYear,
  compareYear,
  metric,
  trend,
  sort,
  showMixColumns,
  demandScopeParams,
  grandCompareVal,
  expandedProducts,
  monthsCache,
  windowHighlight,
  totalColSpan,
  onLoadMoreProducts,
  onRetryCategoryProducts,
  onToggleProduct,
  onRetryProductMonths,
}: {
  catId: string
  depth: number
  inlineMatched?: YoyProductRow[]
  inlineTotal?: number
  state: LoadedCategoryProducts | undefined
  years: string[]
  baseYear: string | null
  compareYear: string | null
  metric: YoyMetric
  trend: YoyTrend
  sort: YoySortKey
  showMixColumns: boolean
  demandScopeParams?: { org?: string; store?: string }
  grandCompareVal: number | null
  expandedProducts: ReadonlySet<string>
  monthsCache: ReadonlyMap<string, LoadedProductMonths>
  windowHighlight: WindowHighlight
  totalColSpan: number
  onLoadMoreProducts: (categoryId: string) => void
  onRetryCategoryProducts: (categoryId: string) => void
  onToggleProduct: (product: YoyProductRow) => void
  onRetryProductMonths: (product: YoyProductRow) => void
}) {
  const orderedRows = useMemo(() => {
    if (inlineMatched !== undefined) return inlineMatched
    if (!state || state.rows.length === 0) return []
    const recomputed = state.rows.map((p) => ({
      ...p,
      delta: computeClientDelta(p.byYear, baseYear, compareYear, metric),
    }))
    const filtered = trend === 'all' ? recomputed : recomputed.filter((p) => matchesTrendFilter(p.delta.status, trend))
    return sortYoyItems(filtered, sort, metric, baseYear, compareYear)
  }, [baseYear, compareYear, inlineMatched, metric, sort, state, trend])

  if (inlineMatched !== undefined) {
    return (
      <>
        {orderedRows.map((p) => {
          const pKey = `${p.id}\0${p.unit}`
          return (
            <ProductRowItem
              key={`${catId}:${pKey}`}
              product={p}
              depth={depth}
              years={years}
              baseYear={baseYear}
              compareYear={compareYear}
              metric={metric}
              showMixColumns={showMixColumns}
              demandScopeParams={demandScopeParams}
              grandCompareTotal={grandCompareVal}
              expanded={expandedProducts.has(pKey)}
              monthsState={monthsCache.get(pKey)}
              windowHighlight={windowHighlight}
              totalColSpan={totalColSpan}
              onToggleProduct={onToggleProduct}
              onRetryProductMonths={onRetryProductMonths}
            />
          )
        })}
        {inlineTotal && inlineTotal > inlineMatched.length ? (
          <tr className="yoy-tr yoy-tr--meta">
            <td colSpan={totalColSpan} className="yoy-meta-td" style={{ paddingLeft: 20 + depth * 20 }}>
              Показано перші {inlineMatched.length} із {inlineTotal} знайдених позицій — уточніть пошук для вужчого списку.
            </td>
          </tr>
        ) : null}
      </>
    )
  }

  if (!state || (state.loading && state.rows.length === 0)) {
    return (
      <tr className="yoy-tr yoy-tr--meta">
        <td colSpan={totalColSpan} className="yoy-meta-td" style={{ paddingLeft: 20 + depth * 20 }}>
          <span className="yoy-inline-loader" role="status">
            <Loader size={13} />
            Завантажуємо товари…
          </span>
        </td>
      </tr>
    )
  }

  if (state.error && state.rows.length === 0) {
    return (
      <tr className="yoy-tr yoy-tr--meta">
        <td colSpan={totalColSpan} className="yoy-meta-td is-error" style={{ paddingLeft: 20 + depth * 20 }}>
          <span className="yoy-inline-error">
            <span>{state.error}</span>
            <Button
              size="compact-xs"
              variant="default"
              leftSection={<IconRefresh size={12} />}
              onClick={() => onRetryCategoryProducts(catId)}
            >
              Повторити
            </Button>
          </span>
        </td>
      </tr>
    )
  }

  const hasMore = state.rows.length < state.total

  return (
    <>
      {orderedRows.length === 0 ? (
        <tr className="yoy-tr yoy-tr--meta">
          <td colSpan={totalColSpan} className="yoy-meta-td" style={{ paddingLeft: 20 + depth * 20 }}>
            {hasMore
              ? `Серед завантажених ${state.rows.length} позицій немає збігів із фільтром динаміки — натисніть «Показати ще».`
              : 'Тут немає товарів, що відповідають вибраним фільтрам.'}
          </td>
        </tr>
      ) : (
        orderedRows.map((p) => {
          const pKey = `${p.id}\0${p.unit}`
          return (
            <ProductRowItem
              key={`${catId}:${pKey}`}
              product={p}
              depth={depth}
              years={years}
              baseYear={baseYear}
              compareYear={compareYear}
              metric={metric}
              showMixColumns={showMixColumns}
              demandScopeParams={demandScopeParams}
              grandCompareTotal={grandCompareVal}
              expanded={expandedProducts.has(pKey)}
              monthsState={monthsCache.get(pKey)}
              windowHighlight={windowHighlight}
              totalColSpan={totalColSpan}
              onToggleProduct={onToggleProduct}
              onRetryProductMonths={onRetryProductMonths}
            />
          )
        })
      )}
      {state.error && state.rows.length > 0 ? (
        <tr className="yoy-tr yoy-tr--meta">
          <td colSpan={totalColSpan} className="yoy-meta-td is-error" style={{ paddingLeft: 20 + depth * 20 }}>
            <span className="yoy-inline-error">
              <span>{state.error}</span>
              <Button
                size="compact-xs"
                variant="default"
                leftSection={<IconRefresh size={12} />}
                onClick={() => onLoadMoreProducts(catId)}
              >
                Повторити
              </Button>
            </span>
          </td>
        </tr>
      ) : null}
      {hasMore ? (
        <tr className="yoy-tr yoy-tr--more">
          <td colSpan={totalColSpan} className="yoy-meta-td" style={{ paddingLeft: 20 + depth * 20 }}>
            <Button
              size="compact-xs"
              variant="default"
              loading={state.loading}
              onClick={() => onLoadMoreProducts(catId)}
            >
              Показати ще ({state.rows.length} з {state.total})
            </Button>
          </td>
        </tr>
      ) : null}
    </>
  )
})

export function YoyTreeTable({
  years,
  partialYear,
  unstartedYear,
  windowMode,
  windowLabel,
  fromMonth,
  toMonth,
  asOfMonth,
  baseYear,
  compareYear,
  metric,
  groupBy,
  trend,
  sort,
  showMixColumns = false,
  demandScopeParams,
  onSortChange,
  nodes,
  grandByYear,
  grandDelta,
  grandMixedUnits,
  grandUnit,
  expandedNodes,
  expandedCategoryCharts,
  expandedProducts,
  highlightedNodeId,
  searchActive,
  productsCache,
  monthsCache,
  categoryMonthsCache,
  onToggleNode,
  onToggleCategoryChart,
  onRetryCategoryChart,
  onToggleDirectBucket,
  onLoadMoreProducts,
  onRetryCategoryProducts,
  onToggleProduct,
  onRetryProductMonths,
}: Props) {
  const totalColSpan = 1 + (years.length + 2) * 2 + (showMixColumns ? 2 : 0) + 1
  const grandCompareVal = compareYear ? metricValueFromCell(grandByYear[compareYear], metric) : null
  const grandUnitLabel = formatYoyUnit(grandUnit)
  const pairKey = baseYear && compareYear ? `${baseYear}|${compareYear}` : null
  const windowHighlight = useMemo<WindowHighlight>(
    () => ({ windowMode, windowLabel, fromMonth, toMonth, asOfMonth }),
    [asOfMonth, fromMonth, toMonth, windowLabel, windowMode],
  )

  const toggleSortPair = (descKey: YoySortKey, ascKey: YoySortKey) => {
    onSortChange(sort === descKey ? ascKey : descKey)
  }

  function renderCategoryNode(node: YoyCategoryNode): ReactNode {
    const isExpanded = expandedNodes.has(node.id)
    const chartOpen = expandedCategoryCharts.has(node.id)
    const hasChildren = node.children.length > 0
    const hasDirectProducts = node.directSkuCount > 0 || Boolean(node.matchedProducts?.length)
    const canExpand = hasChildren || hasDirectProducts
    const directBucketKey = `direct:${node.id}`
    const directBucketExpanded = expandedNodes.has(directBucketKey)
    const compareVal = compareYear ? metricValueFromCell(node.byYear[compareYear], metric) : null
    const unitLabel = !node.mixedUnits ? formatYoyUnit(node.unit) : ''
    const indentPx = 6 + node.depth * 14

    const pairCounts = pairKey ? node.skuPairCounts?.[pairKey] : undefined
    const directUnitLabel = !node.directMixedUnits ? formatYoyUnit(node.directUnit) : ''
    const directDelta = node.directDelta
    const directCompareVal =
      compareYear && node.directByYear ? metricValueFromCell(node.directByYear[compareYear], metric) : null

    return (
      <Fragment key={node.id}>
        <tr
          id={`yoy-node-${node.id}`}
          className={`yoy-tr ${node.depth === 0 ? 'yoy-tr--root' : 'yoy-tr--sub'}`}
          data-expanded={isExpanded || undefined}
          data-highlighted={highlightedNodeId === node.id || undefined}
        >
          <td className="yoy-sticky-col">
            <div className="yoy-name-cell" style={{ paddingLeft: indentPx }}>
              {canExpand ? (
                <button
                  type="button"
                  className="yoy-row-trigger"
                  aria-expanded={isExpanded}
                  title={node.name}
                  onClick={() => onToggleNode(node)}
                >
                  <span className="yoy-chevron-icon" aria-hidden="true">
                    {isExpanded ? <IconChevronDown size={13} /> : <IconChevronRight size={13} />}
                  </span>
                  {groupBy === 'brand' && node.depth === 0 ? (
                    <IconTag size={14} className="yoy-folder-icon" aria-hidden="true" />
                  ) : isExpanded ? (
                    <IconFolderOpen size={14} className="yoy-folder-icon" aria-hidden="true" />
                  ) : (
                    <IconFolder size={14} className="yoy-folder-icon" aria-hidden="true" />
                  )}
                  <span className="yoy-group-name">{node.name}</span>
                  <span className="yoy-group-counts">
                    {hasChildren ? `${node.children.length} ${groupBy === 'brand' ? 'кат.' : 'підкат.'} · ` : ''}
                    {node.skuCount} поз.
                  </span>
                </button>
              ) : (
                <div className="yoy-row-static" title={node.name}>
                  <span className="yoy-chevron-spacer" aria-hidden="true" />
                  {groupBy === 'brand' && node.depth === 0 ? (
                    <IconTag size={15} className="yoy-folder-icon" aria-hidden="true" />
                  ) : (
                    <IconFolder size={15} className="yoy-folder-icon" aria-hidden="true" />
                  )}
                  <span className="yoy-group-name">{node.name}</span>
                  <span className="yoy-group-counts">{node.skuCount} поз.</span>
                </div>
              )}

              {/* Contextual position badges when filtering by new/lost or when out-of-stock declines exist */}
              {trend === 'new' && pairCounts && pairCounts.new > 0 ? (
                <span className="yoy-cat-badge is-new" title={groupBy === 'brand' ? 'Нових позицій у цьому бренді' : 'Нових позицій у цій категорії'}>
                  +{pairCounts.new}
                </span>
              ) : null}
              {trend === 'lost' && pairCounts && pairCounts.lost > 0 ? (
                <span className="yoy-cat-badge is-lost" title={compareYear ? `Позицій без продажів у ${compareYear} році` : 'Позицій без продажів у порівнюваному році'}>
                  −{pairCounts.lost}
                </span>
              ) : null}
              {pairCounts && pairCounts.stockoutFalling > 0 && trend !== 'new' ? (
                <span
                  className="yoy-cat-badge is-stockout"
                  title={`${pairCounts.stockoutFalling} позицій із падінням і нульовим залишком на складі`}
                >
                  <IconAlertTriangle size={10} aria-hidden="true" />
                  {pairCounts.stockoutFalling}
                </span>
              ) : null}

              <button
                type="button"
                className="yoy-cat-chart-btn"
                aria-expanded={chartOpen}
                aria-label={`Помісячна динаміка та графік: ${node.name}`}
                title="Помісячна деталізація, графік, ціна і кількість"
                data-active={chartOpen || undefined}
                onClick={() => onToggleCategoryChart(node)}
              >
                <IconChartLine size={13} aria-hidden="true" />
              </button>
            </div>
          </td>
          {renderMetricBlocks({
            years,
            byYear: node.byYear,
            delta: node.delta,
            metric,
            baseYear,
            compareYear,
            unit: unitLabel,
            rawUnit: node.unit,
            mixedUnits: node.mixedUnits,
            label: node.name,
            allowDelta: Boolean(baseYear),
          })}
          {showMixColumns ? renderMixCells(compareYear ? node.byYear[compareYear] : undefined, node.delta, node.mixedUnits) : null}
          <td className={`is-num yoy-share-col${showMixColumns ? '' : ' yoy-block-divider'}`}>
            <span className="yoy-share-val">
              {metric === 'qty' ? '—' : formatSharePct(compareVal, grandCompareVal)}
            </span>
          </td>
        </tr>

        {chartOpen ? (
          <YoyCategoryDetailRow
            data={categoryMonthsCache.get(node.id)?.data}
            loading={Boolean(categoryMonthsCache.get(node.id)?.loading)}
            error={categoryMonthsCache.get(node.id)?.error ?? null}
            metric={metric}
            baseYear={baseYear}
            compareYear={compareYear}
            windowByYear={node.byYear}
            windowHighlight={windowHighlight}
            colSpan={totalColSpan}
            entityLabel={groupBy === 'brand' && node.depth === 0 ? 'бренду' : 'категорії'}
            onRetry={() => onRetryCategoryChart(node.id)}
          />
        ) : null}

        {isExpanded ? (
          <>
            {node.children.map((child) => renderCategoryNode(child))}

            {/* Leaf category: show its products directly */}
            {!hasChildren && hasDirectProducts ? (
              <CategoryProductsBlock
                catId={node.id}
                depth={node.depth + 1}
                inlineMatched={searchActive && node.matchedProducts ? node.matchedProducts : undefined}
                inlineTotal={node.matchedProductsTotal}
                state={productsCache.get(node.id)}
                years={years}
                baseYear={baseYear}
                compareYear={compareYear}
                metric={metric}
                trend={trend}
                sort={sort}
                showMixColumns={showMixColumns}
                demandScopeParams={demandScopeParams}
                grandCompareVal={grandCompareVal}
                expandedProducts={expandedProducts}
                monthsCache={monthsCache}
                windowHighlight={windowHighlight}
                totalColSpan={totalColSpan}
                onLoadMoreProducts={onLoadMoreProducts}
                onRetryCategoryProducts={onRetryCategoryProducts}
                onToggleProduct={onToggleProduct}
                onRetryProductMonths={onRetryProductMonths}
              />
            ) : null}

            {/* Non-leaf category that ALSO has direct products not belonging to any subgroup */}
            {hasChildren && hasDirectProducts ? (
              searchActive && node.matchedProducts ? (
                <CategoryProductsBlock
                  catId={node.id}
                  depth={node.depth + 1}
                  inlineMatched={node.matchedProducts}
                  inlineTotal={node.matchedProductsTotal}
                  state={productsCache.get(node.id)}
                  years={years}
                  baseYear={baseYear}
                  compareYear={compareYear}
                  metric={metric}
                  trend={trend}
                  sort={sort}
                  showMixColumns={showMixColumns}
                  grandCompareVal={grandCompareVal}
                  expandedProducts={expandedProducts}
                  monthsCache={monthsCache}
                  windowHighlight={windowHighlight}
                  totalColSpan={totalColSpan}
                  onLoadMoreProducts={onLoadMoreProducts}
                  onRetryCategoryProducts={onRetryCategoryProducts}
                  onToggleProduct={onToggleProduct}
                  onRetryProductMonths={onRetryProductMonths}
                />
              ) : (
                <>
                  <tr className="yoy-tr yoy-tr--direct-bucket" data-expanded={directBucketExpanded || undefined}>
                    <td className="yoy-sticky-col">
                      <div className="yoy-name-cell" style={{ paddingLeft: 6 + (node.depth + 1) * 14 }}>
                        <button
                          type="button"
                          className="yoy-row-trigger yoy-row-trigger--direct"
                          aria-expanded={directBucketExpanded}
                          onClick={() => onToggleDirectBucket(node.id)}
                        >
                          <span className="yoy-chevron-icon" aria-hidden="true">
                            {directBucketExpanded ? <IconChevronDown size={14} /> : <IconChevronRight size={14} />}
                          </span>
                          <span>{groupBy === 'brand' ? 'Товари без категорії' : 'Товари без підкатегорії'} ({node.directSkuCount} поз.)</span>
                        </button>
                      </div>
                    </td>
                    {renderMetricBlocks({
                      years,
                      byYear: node.directByYear,
                      delta: directDelta,
                      metric,
                      baseYear,
                      compareYear,
                      unit: directUnitLabel,
                      rawUnit: node.directUnit ?? '',
                      mixedUnits: Boolean(node.directMixedUnits),
                      label: groupBy === 'brand' ? 'Товари без категорії' : 'Товари без підкатегорії',
                      hasData: Boolean(node.directByYear),
                      allowDelta: Boolean(baseYear),
                    })}
                    {showMixColumns
                      ? renderMixCells(
                          compareYear ? node.directByYear?.[compareYear] : undefined,
                          directDelta,
                          Boolean(node.directMixedUnits),
                        )
                      : null}
                    <td className={`is-num yoy-share-col${showMixColumns ? '' : ' yoy-block-divider'}`}>
                      <span className="yoy-share-val">
                        {metric === 'qty' ? '—' : formatSharePct(directCompareVal, grandCompareVal)}
                      </span>
                    </td>
                  </tr>
                  {directBucketExpanded ? (
                    <CategoryProductsBlock
                      catId={node.id}
                      depth={node.depth + 2}
                      state={productsCache.get(node.id)}
                      years={years}
                      baseYear={baseYear}
                      compareYear={compareYear}
                      metric={metric}
                      trend={trend}
                      sort={sort}
                      showMixColumns={showMixColumns}
                      demandScopeParams={demandScopeParams}
                      grandCompareVal={grandCompareVal}
                      expandedProducts={expandedProducts}
                      monthsCache={monthsCache}
                      windowHighlight={windowHighlight}
                      totalColSpan={totalColSpan}
                      onLoadMoreProducts={onLoadMoreProducts}
                      onRetryCategoryProducts={onRetryCategoryProducts}
                      onToggleProduct={onToggleProduct}
                      onRetryProductMonths={onRetryProductMonths}
                    />
                  ) : null}
                </>
              )
            ) : null}
          </>
        ) : null}
      </Fragment>
    )
  }

  const nameActive = sort === 'name_asc' || sort === 'name_desc'
  const nameDir = sort === 'name_asc' ? 'asc' : sort === 'name_desc' ? 'desc' : null
  const deltaActive = sort === 'delta_desc' || sort === 'delta_asc'
  const deltaDir = sort === 'delta_asc' ? 'asc' : sort === 'delta_desc' ? 'desc' : null
  const pctActive = sort === 'delta_pct_desc' || sort === 'delta_pct_asc'
  const pctDir = sort === 'delta_pct_asc' ? 'asc' : sort === 'delta_pct_desc' ? 'desc' : null
  const moneySortEnabled = metric !== 'qty'
  const qtySortEnabled = metric === 'qty'
  const deltaShortLabel = baseYear && compareYear ? `${baseYear.slice(2)}→${compareYear.slice(2)}` : 'Зміна'
  const moneyBlockTitle = metric === 'profit' ? 'Валовий прибуток, ₴' : 'У сумі, ₴'

  const renderYearSubHeaders = (blockKey: 'money' | 'qty', sortable: boolean) => {
    const isQty = blockKey === 'qty'
    const colClass = isQty ? 'yoy-col-qty' : 'yoy-col-year'
    const deltaColClass = isQty ? 'yoy-col-delta-qty' : 'yoy-col-delta'
    const blockTintClass = isQty ? ' yoy-head-sub--qty' : ''
    return (
      <>
        {years.map((yr, idx) => {
          const isCompare = yr === compareYear
          const isBase = yr === baseYear
          const isPartial = yr === partialYear
          const isUnstarted = yr === unstartedYear
          const cmpActive = sortable && isCompare && (sort === 'compare_desc' || sort === 'compare_asc')
          const cmpDir = sort === 'compare_asc' ? 'asc' : sort === 'compare_desc' ? 'desc' : null
          const baseActive = sortable && isBase && sort === 'base_desc'
          const headerLabel = (
            <span className="yoy-yr-head">
              {yr}
              {isPartial ? (
                <em className="yoy-partial-mark" title="Неповний період поточного року">
                  *
                </em>
              ) : isUnstarted ? (
                <em className="yoy-unstarted-mark" title={`Вибраний період у ${yr} році ще не настав`}>
                  ○
                </em>
              ) : null}
            </span>
          )
          const sepClass = isQty && idx === 0 ? ' yoy-block-divider' : idx > 0 ? ' yoy-cell-sep' : ''
          return (
            <th
              key={`${blockKey}-${yr}`}
              scope="col"
              className={`is-num ${colClass}${sepClass}${blockTintClass}`}
              data-compare={isCompare || undefined}
              data-base={isBase || undefined}
              aria-sort={
                sortable && isCompare
                  ? ariaSortFor(cmpActive, cmpDir)
                  : sortable && isBase
                    ? ariaSortFor(baseActive, baseActive ? 'desc' : null)
                    : undefined
              }
            >
              {sortable && isCompare ? (
                <SortHeaderButton
                  active={cmpActive}
                  dir={cmpDir}
                  label={headerLabel}
                  title={`Сортувати за ${yr} роком`}
                  onClick={() => toggleSortPair('compare_desc', 'compare_asc')}
                />
              ) : sortable && isBase ? (
                <SortHeaderButton
                  active={baseActive}
                  dir={baseActive ? 'desc' : null}
                  label={headerLabel}
                  title={`Сортувати за ${yr} роком`}
                  onClick={() => onSortChange(sort === 'base_desc' ? 'compare_desc' : 'base_desc')}
                />
              ) : (
                headerLabel
              )}
            </th>
          )
        })}
        <th
          scope="col"
          className={`is-num ${deltaColClass} yoy-sub-divider${blockTintClass}`}
          aria-sort={sortable ? ariaSortFor(deltaActive, deltaDir) : undefined}
        >
          {sortable ? (
            <SortHeaderButton
              active={deltaActive}
              dir={deltaDir}
              label={deltaShortLabel}
              title="Сортувати за абсолютною зміною"
              onClick={() => toggleSortPair('delta_desc', 'delta_asc')}
            />
          ) : (
            deltaShortLabel
          )}
        </th>
        <th
          scope="col"
          className={`is-num yoy-col-pct${blockTintClass}`}
          aria-sort={sortable ? ariaSortFor(pctActive, pctDir) : undefined}
        >
          {sortable ? (
            <SortHeaderButton
              active={pctActive}
              dir={pctDir}
              label="%"
              title="Сортувати за відсотковою зміною"
              onClick={() => toggleSortPair('delta_pct_desc', 'delta_pct_asc')}
            />
          ) : (
            '%'
          )}
        </th>
      </>
    )
  }

  return (
    <div className="yoy-table-scroll" role="region" aria-label="Таблиця динаміки рік до року">
      <table className="yoy-table">
        <thead>
          <tr className="yoy-head-top">
            <th
              scope="col"
              rowSpan={2}
              className="yoy-sticky-col yoy-col-name"
              aria-sort={ariaSortFor(nameActive, nameDir)}
            >
              <SortHeaderButton
                align="left"
                active={nameActive}
                dir={nameDir}
                label={groupBy === 'brand' ? 'Бренд / Категорія / Товар' : 'Категорія / Підкатегорія / Товар'}
                onClick={() => toggleSortPair('name_asc', 'name_desc')}
              />
            </th>
            <th
              scope="colgroup"
              colSpan={years.length + 2}
              className="yoy-block-th yoy-block-th--money"
              data-active={moneySortEnabled || undefined}
            >
              {moneyBlockTitle}
            </th>
            <th
              scope="colgroup"
              colSpan={years.length + 2}
              className="yoy-block-th yoy-block-th--qty yoy-block-divider"
              data-active={qtySortEnabled || undefined}
              title="Кількість проданих одиниць (якщо група містить різні одиниці виміру — показується «—»)"
            >
              У штуках
            </th>
            {showMixColumns ? (
              <>
                <th
                  scope="col"
                  rowSpan={2}
                  className="is-num yoy-col-margin yoy-block-divider"
                  title="Валова маржа (валовий прибуток / чистий обсяг продажів) у порівнюваному році та зміна у відсоткових пунктах"
                >
                  Валова маржа
                </th>
                <th scope="col" rowSpan={2} className="is-num yoy-col-mix" title="Зміна середньої ціни та проданої кількості">
                  Ціна і кількість
                </th>
              </>
            ) : null}
            <th scope="col" rowSpan={2} className={`is-num yoy-col-share${showMixColumns ? '' : ' yoy-block-divider'}`}>
              Частка
            </th>
          </tr>
          <tr className="yoy-head-sub">
            {renderYearSubHeaders('money', moneySortEnabled)}
            {renderYearSubHeaders('qty', qtySortEnabled)}
          </tr>
        </thead>
        <tbody>
          <tr className="yoy-tr yoy-tr--total">
            <td className="yoy-sticky-col">
              <div className="yoy-total-label">
                Разом {searchActive ? '(за пошуком)' : groupBy === 'brand' ? 'за всіма брендами' : 'за всіма категоріями'}
              </div>
            </td>
            {renderMetricBlocks({
              years,
              byYear: grandByYear,
              delta: grandDelta,
              metric,
              baseYear,
              compareYear,
              unit: grandUnitLabel,
              rawUnit: grandUnit,
              mixedUnits: grandMixedUnits,
              label: 'Разом',
              allowDelta: Boolean(baseYear),
            })}
            {showMixColumns ? renderMixCells(compareYear ? grandByYear[compareYear] : undefined, grandDelta, grandMixedUnits) : null}
            <td className={`is-num yoy-share-col${showMixColumns ? '' : ' yoy-block-divider'}`}>
              <span className="yoy-share-val">
                {metric === 'qty' || grandCompareVal === null || grandCompareVal <= 0 ? '—' : '100%'}
              </span>
            </td>
          </tr>

          {nodes.length === 0 ? (
            <tr className="yoy-tr yoy-tr--empty">
              <td colSpan={totalColSpan}>
                За вибраними фільтрами даних немає. Спробуйте змінити період, склад, бренд або скинути фільтри.
              </td>
            </tr>
          ) : (
            nodes.map((node) => renderCategoryNode(node))
          )}
        </tbody>
      </table>
    </div>
  )
}
