import { Button, Loader, Tooltip } from '@mantine/core'
import {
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
} from '@tabler/icons-react'
import { Fragment, memo, type ReactNode } from 'react'
import { Link } from 'react-router-dom'
import { cleanProductName } from '@/shared/lib/cleanProductName'
import { formatUnitLabel } from '@/shared/lib/salesFormat'
import type {
  YoyCategoryNode,
  YoyDelta,
  YoyMetric,
  YoyProductMonthsResponse,
  YoyProductRow,
  YoySortKey,
  YoyTrend,
  YoyYearCell,
} from '../../api/businessAnalytics'
import { YoyProductDetailRow } from './YoyProductDetailRow'
import {
  computeClientDelta,
  deltaForMetric,
  formatDeltaAbs,
  formatDeltaPct,
  formatMetricValue,
  formatMoneyExact,
  formatQtyValue,
  formatSharePct,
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
}

export type LoadedProductMonths = {
  data?: YoyProductMonthsResponse
  loading: boolean
  error: string | null
}

type Props = {
  years: string[]
  partialYear: string | null
  windowMode: string
  baseYear: string | null
  compareYear: string | null
  metric: YoyMetric
  trend: YoyTrend
  sort: YoySortKey
  onSortChange: (next: YoySortKey) => void
  nodes: YoyCategoryNode[]
  grandByYear: Record<string, YoyYearCell>
  grandDelta: YoyDelta
  grandMixedUnits: boolean
  grandUnit: string
  expandedNodes: ReadonlySet<string>
  expandedProducts: ReadonlySet<string>
  highlightedNodeId: string | null
  searchActive: boolean
  productsCache: ReadonlyMap<string, LoadedCategoryProducts>
  monthsCache: ReadonlyMap<string, LoadedProductMonths>
  onToggleNode: (node: YoyCategoryNode) => void
  onToggleDirectBucket: (categoryId: string) => void
  onLoadMoreProducts: (categoryId: string) => void
  onToggleProduct: (product: YoyProductRow) => void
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
    parts.push(`К-ть: ${formatQtyValue(cell.qty, unit ? formatUnitLabel(unit) : undefined)}`)
  } else if (mixedUnits) {
    parts.push('К-ть: різні одиниці виміру')
  }
  if (cell.avgPrice !== null) parts.push(`Сер. ціна: ${formatMoneyExact(cell.avgPrice)} ₴`)
  if (cell.profit !== null) {
    const cov = cell.coverage !== null ? ` (покриття ${Math.round(cell.coverage * 100)}%)` : ''
    parts.push(`Прибуток: ${formatMoneyExact(cell.profit)} ₴${cov}`)
  }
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

const ProductRowItem = memo(function ProductRowItem({
  product,
  depth,
  years,
  baseYear,
  compareYear,
  metric,
  grandCompareTotal,
  expanded,
  monthsState,
  totalColSpan,
  onToggleProduct,
}: {
  product: YoyProductRow
  depth: number
  years: string[]
  baseYear: string | null
  compareYear: string | null
  metric: YoyMetric
  grandCompareTotal: number | null
  expanded: boolean
  monthsState: LoadedProductMonths | undefined
  totalColSpan: number
  onToggleProduct: (product: YoyProductRow) => void
}) {
  const cleanName = cleanProductName(product.name)
  const unitText = product.unit ? formatUnitLabel(product.unit) : ''
  const d = deltaForMetric(product.delta, metric)
  const compareVal = compareYear ? metricValueFromCell(product.byYear[compareYear], metric) : null
  const indentPx = 14 + depth * 22

  return (
    <>
      <tr className="yoy-tr yoy-tr--product" data-expanded={expanded || undefined}>
        <td className="yoy-sticky-col">
          <div className="yoy-name-cell yoy-name-cell--product" style={{ paddingLeft: indentPx }}>
            <button
              type="button"
              className="yoy-chevron-btn"
              aria-expanded={expanded}
              aria-label={`Помісячна динаміка товару ${cleanName}`}
              title="Помісячна деталізація по роках"
              onClick={() => onToggleProduct(product)}
            >
              {expanded ? <IconChevronDown size={14} /> : <IconChevronRight size={14} />}
            </button>
            <div className="yoy-product-main">
              <button
                type="button"
                className="yoy-product-title-btn"
                title={cleanName}
                onClick={() => onToggleProduct(product)}
              >
                {cleanName}
              </button>
              <div className="yoy-product-sub">
                {product.sku ? <span className="yoy-sku">{product.sku}</span> : null}
                {unitText ? <span className="yoy-unit-tag">{unitText}</span> : null}
                {product.stock !== null ? (
                  <span className="yoy-stock-pill" data-empty={product.stock <= 0 || undefined}>
                    <IconPackage size={11} aria-hidden="true" />
                    {product.stock <= 0 ? 'Немає (0)' : `Зал: ${formatQtyValue(product.stock)}`}
                  </span>
                ) : null}
                <button
                  type="button"
                  className="yoy-inline-chart-btn"
                  title="Графік і таблиця по місяцях"
                  onClick={() => onToggleProduct(product)}
                >
                  <IconChartLine size={12} aria-hidden="true" />
                  <span>по місяцях</span>
                </button>
                {product.catalogId ? (
                  <Link
                    to={`/catalog/products/${encodeURIComponent(product.catalogId)}`}
                    className="yoy-card-link"
                    title="Відкрити картку товару"
                    onClick={(e) => e.stopPropagation()}
                  >
                    <IconArrowUpRight size={12} aria-hidden="true" />
                  </Link>
                ) : null}
              </div>
            </div>
          </div>
        </td>
        {years.map((yr) => {
          const cell = product.byYear[yr]
          const isCompare = yr === compareYear
          const isBase = yr === baseYear
          return (
            <td key={yr} className="is-num" data-compare={isCompare || undefined} data-base={isBase || undefined}>
              <Tooltip label={cellTooltip(cleanName, yr, cell, product.unit, false)} openDelay={220}>
                <span className="yoy-num-val" data-empty={!cell || undefined}>
                  {formatMetricValue(cell, metric, { unit: unitText })}
                </span>
              </Tooltip>
            </td>
          )
        })}
        <td className="is-num yoy-delta-col">
          <span className="yoy-delta-abs" data-tone={product.delta.status}>
            {formatDeltaAbs(d.abs, metric, { unit: unitText })}
          </span>
        </td>
        <td className="is-num yoy-pct-col">
          <span className="yoy-delta-pill" data-tone={product.delta.status}>
            {formatDeltaPct(d.pct, product.delta.status)}
          </span>
        </td>
        <td className="is-num yoy-share-col">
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
          colSpan={totalColSpan}
        />
      ) : null}
    </>
  )
})

export function YoyTreeTable({
  years,
  partialYear,
  windowMode,
  baseYear,
  compareYear,
  metric,
  trend,
  sort,
  onSortChange,
  nodes,
  grandByYear,
  grandDelta,
  grandMixedUnits,
  grandUnit,
  expandedNodes,
  expandedProducts,
  highlightedNodeId,
  searchActive,
  productsCache,
  monthsCache,
  onToggleNode,
  onToggleDirectBucket,
  onLoadMoreProducts,
  onToggleProduct,
}: Props) {
  const totalColSpan = 1 + years.length + 3
  const grandCompareVal = compareYear ? metricValueFromCell(grandByYear[compareYear], metric) : null
  const grandD = deltaForMetric(grandDelta, metric)

  const toggleSortPair = (descKey: YoySortKey, ascKey: YoySortKey) => {
    onSortChange(sort === descKey ? ascKey : descKey)
  }

  function renderProductsForCategory(catId: string, depth: number, inlineMatched?: YoyProductRow[], inlineTotal?: number) {
    if (inlineMatched !== undefined) {
      return (
        <>
          {inlineMatched.map((p) => {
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
                grandCompareTotal={grandCompareVal}
                expanded={expandedProducts.has(pKey)}
                monthsState={monthsCache.get(pKey)}
                totalColSpan={totalColSpan}
                onToggleProduct={onToggleProduct}
              />
            )
          })}
          {inlineTotal && inlineTotal > inlineMatched.length ? (
            <tr className="yoy-tr yoy-tr--meta">
              <td colSpan={totalColSpan} className="yoy-meta-td" style={{ paddingLeft: 20 + depth * 22 }}>
                Показано перші {inlineMatched.length} із {inlineTotal} знайдених позицій у цій групі — уточніть пошук для вужчого списку.
              </td>
            </tr>
          ) : null}
        </>
      )
    }

    const state = productsCache.get(catId)
    if (!state || (state.loading && state.rows.length === 0)) {
      return (
        <tr className="yoy-tr yoy-tr--meta">
          <td colSpan={totalColSpan} className="yoy-meta-td" style={{ paddingLeft: 20 + depth * 22 }}>
            <span className="yoy-inline-loader" role="status">
              <Loader size={13} />
              Завантажуємо товари категорії…
            </span>
          </td>
        </tr>
      )
    }

    if (state.error) {
      return (
        <tr className="yoy-tr yoy-tr--meta">
          <td colSpan={totalColSpan} className="yoy-meta-td is-error" style={{ paddingLeft: 20 + depth * 22 }}>
            {state.error}
          </td>
        </tr>
      )
    }

    // Recompute deltas + apply trend & sort client-side in 0ms for instant metric/year switching
    const recomputed = state.rows.map((p) => ({
      ...p,
      delta: computeClientDelta(p.byYear, baseYear, compareYear, metric),
    }))
    const filtered = trend === 'all' ? recomputed : recomputed.filter((p) => matchesTrendFilter(p.delta.status, trend))
    const ordered = sortYoyItems(filtered, sort, metric, baseYear, compareYear)

    if (ordered.length === 0) {
      return (
        <tr className="yoy-tr yoy-tr--meta">
          <td colSpan={totalColSpan} className="yoy-meta-td" style={{ paddingLeft: 20 + depth * 22 }}>
            У цій групі немає товарів, що відповідають вибраному фільтру динаміки.
          </td>
        </tr>
      )
    }

    return (
      <>
        {ordered.map((p) => {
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
              grandCompareTotal={grandCompareVal}
              expanded={expandedProducts.has(pKey)}
              monthsState={monthsCache.get(pKey)}
              totalColSpan={totalColSpan}
              onToggleProduct={onToggleProduct}
            />
          )
        })}
        {state.rows.length < state.total ? (
          <tr className="yoy-tr yoy-tr--more">
            <td colSpan={totalColSpan} className="yoy-meta-td" style={{ paddingLeft: 20 + depth * 22 }}>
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
  }

  function renderCategoryNode(node: YoyCategoryNode): ReactNode {
    const isExpanded = expandedNodes.has(node.id)
    const hasChildren = node.children.length > 0
    const hasDirectProducts = node.directSkuCount > 0 || Boolean(node.matchedProducts?.length)
    const canExpand = hasChildren || hasDirectProducts
    const directBucketKey = `direct:${node.id}`
    const directBucketExpanded = expandedNodes.has(directBucketKey)
    const d = deltaForMetric(node.delta, metric)
    const compareVal = compareYear ? metricValueFromCell(node.byYear[compareYear], metric) : null
    const unitLabel = !node.mixedUnits && node.unit ? formatUnitLabel(node.unit) : ''
    const indentPx = 10 + node.depth * 22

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
                  className="yoy-chevron-btn"
                  aria-expanded={isExpanded}
                  aria-label={`${isExpanded ? 'Згорнути' : 'Розгорнути'} ${node.name}`}
                  onClick={() => onToggleNode(node)}
                >
                  {isExpanded ? <IconChevronDown size={15} /> : <IconChevronRight size={15} />}
                </button>
              ) : (
                <span className="yoy-chevron-spacer" aria-hidden="true" />
              )}
              {isExpanded ? (
                <IconFolderOpen size={15} className="yoy-folder-icon" aria-hidden="true" />
              ) : (
                <IconFolder size={15} className="yoy-folder-icon" aria-hidden="true" />
              )}
              <button
                type="button"
                className="yoy-group-title-btn"
                title={node.name}
                onClick={() => canExpand && onToggleNode(node)}
              >
                <span className="yoy-group-name">{node.name}</span>
                <span className="yoy-group-counts">
                  {hasChildren ? `${node.children.length} підгр. · ` : ''}
                  {node.skuCount} поз.
                </span>
              </button>
            </div>
          </td>
          {years.map((yr) => {
            const cell = node.byYear[yr]
            const isCompare = yr === compareYear
            const isBase = yr === baseYear
            return (
              <td key={yr} className="is-num" data-compare={isCompare || undefined} data-base={isBase || undefined}>
                <Tooltip label={cellTooltip(node.name, yr, cell, node.unit, node.mixedUnits)} openDelay={220}>
                  <span
                    className="yoy-num-val"
                    data-empty={!cell || undefined}
                    data-mixed={(metric === 'qty' && node.mixedUnits) || undefined}
                  >
                    {formatMetricValue(cell, metric, { unit: unitLabel, mixedUnits: node.mixedUnits })}
                  </span>
                </Tooltip>
              </td>
            )
          })}
          <td className="is-num yoy-delta-col">
            <span className="yoy-delta-abs" data-tone={node.delta.status}>
              {formatDeltaAbs(d.abs, metric, { unit: unitLabel, mixedUnits: node.mixedUnits })}
            </span>
          </td>
          <td className="is-num yoy-pct-col">
            <span className="yoy-delta-pill" data-tone={node.delta.status}>
              {formatDeltaPct(d.pct, node.delta.status)}
            </span>
          </td>
          <td className="is-num yoy-share-col">
            <span className="yoy-share-val">
              {metric === 'qty' ? '—' : formatSharePct(compareVal, grandCompareVal)}
            </span>
          </td>
        </tr>

        {isExpanded ? (
          <>
            {node.children.map((child) => renderCategoryNode(child))}

            {/* Leaf category: show its products directly */}
            {!hasChildren && hasDirectProducts
              ? renderProductsForCategory(
                  node.id,
                  node.depth + 1,
                  searchActive && node.matchedProducts ? node.matchedProducts : undefined,
                  node.matchedProductsTotal,
                )
              : null}

            {/* Non-leaf category that ALSO has direct products not belonging to any subgroup */}
            {hasChildren && hasDirectProducts ? (
              searchActive && node.matchedProducts ? (
                renderProductsForCategory(node.id, node.depth + 1, node.matchedProducts, node.matchedProductsTotal)
              ) : (
                <>
                  <tr className="yoy-tr yoy-tr--direct-bucket" data-expanded={directBucketExpanded || undefined}>
                    <td colSpan={totalColSpan} className="yoy-direct-td">
                      <div className="yoy-name-cell" style={{ paddingLeft: 10 + (node.depth + 1) * 22 }}>
                        <button
                          type="button"
                          className="yoy-chevron-btn"
                          aria-expanded={directBucketExpanded}
                          onClick={() => onToggleDirectBucket(node.id)}
                        >
                          {directBucketExpanded ? <IconChevronDown size={14} /> : <IconChevronRight size={14} />}
                        </button>
                        <button
                          type="button"
                          className="yoy-direct-bucket-btn"
                          onClick={() => onToggleDirectBucket(node.id)}
                        >
                          Товари без підгрупи ({node.directSkuCount} поз.)
                        </button>
                      </div>
                    </td>
                  </tr>
                  {directBucketExpanded ? renderProductsForCategory(node.id, node.depth + 2) : null}
                </>
              )
            ) : null}
          </>
        ) : null}
      </Fragment>
    )
  }

  return (
    <div className="yoy-table-scroll" role="region" aria-label="Таблиця динаміки рік до року">
      <table className="yoy-table">
        <thead>
          <tr>
            <th scope="col" className="yoy-sticky-col yoy-col-name">
              <SortHeaderButton
                align="left"
                active={sort === 'name_asc' || sort === 'name_desc'}
                dir={sort === 'name_asc' ? 'asc' : sort === 'name_desc' ? 'desc' : null}
                label="Група / Підгрупа / Товар"
                onClick={() => toggleSortPair('name_asc', 'name_desc')}
              />
            </th>
            {years.map((yr) => {
              const isCompare = yr === compareYear
              const isBase = yr === baseYear
              const isPartial = windowMode === 'full' && yr === partialYear
              const headerLabel = (
                <span className="yoy-yr-head">
                  {yr}
                  {isPartial ? <em className="yoy-partial-mark" title="Неповний поточний рік">*</em> : null}
                </span>
              )
              return (
                <th
                  key={yr}
                  scope="col"
                  className="is-num yoy-col-year"
                  data-compare={isCompare || undefined}
                  data-base={isBase || undefined}
                >
                  {isCompare ? (
                    <SortHeaderButton
                      active={sort === 'compare_desc' || sort === 'compare_asc'}
                      dir={sort === 'compare_asc' ? 'asc' : sort === 'compare_desc' ? 'desc' : null}
                      label={headerLabel}
                      title={`Сортувати за ${yr} роком`}
                      onClick={() => toggleSortPair('compare_desc', 'compare_asc')}
                    />
                  ) : isBase ? (
                    <SortHeaderButton
                      active={sort === 'base_desc'}
                      dir={sort === 'base_desc' ? 'desc' : null}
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
            <th scope="col" className="is-num yoy-col-delta">
              <SortHeaderButton
                active={sort === 'delta_desc' || sort === 'delta_asc'}
                dir={sort === 'delta_asc' ? 'asc' : sort === 'delta_desc' ? 'desc' : null}
                label={baseYear && compareYear ? `Зміна ${baseYear.slice(2)}→${compareYear.slice(2)}` : 'Зміна'}
                title="Сортувати за абсолютною зміною"
                onClick={() => toggleSortPair('delta_desc', 'delta_asc')}
              />
            </th>
            <th scope="col" className="is-num yoy-col-pct">
              <SortHeaderButton
                active={sort === 'delta_pct_desc' || sort === 'delta_pct_asc'}
                dir={sort === 'delta_pct_asc' ? 'asc' : sort === 'delta_pct_desc' ? 'desc' : null}
                label="%"
                title="Сортувати за відсотковою зміною"
                onClick={() => toggleSortPair('delta_pct_desc', 'delta_pct_asc')}
              />
            </th>
            <th scope="col" className="is-num yoy-col-share">
              Частка
            </th>
          </tr>
        </thead>
        <tbody>
          {/* Grand total summary row pinned cleanly at the top */}
          <tr className="yoy-tr yoy-tr--total">
            <td className="yoy-sticky-col">
              <div className="yoy-total-label">
                Разом {searchActive ? '(за пошуком)' : 'по всіх групах'}
              </div>
            </td>
            {years.map((yr) => {
              const cell = grandByYear[yr]
              return (
                <td
                  key={yr}
                  className="is-num"
                  data-compare={yr === compareYear || undefined}
                  data-base={yr === baseYear || undefined}
                >
                  <Tooltip label={cellTooltip('Разом', yr, cell, grandUnit, grandMixedUnits)} openDelay={220}>
                    <span className="yoy-num-val">
                      {formatMetricValue(cell, metric, {
                        unit: grandUnit ? formatUnitLabel(grandUnit) : undefined,
                        mixedUnits: grandMixedUnits,
                      })}
                    </span>
                  </Tooltip>
                </td>
              )
            })}
            <td className="is-num yoy-delta-col">
              <span className="yoy-delta-abs" data-tone={grandDelta.status}>
                {formatDeltaAbs(grandD.abs, metric, {
                  unit: grandUnit ? formatUnitLabel(grandUnit) : undefined,
                  mixedUnits: grandMixedUnits,
                })}
              </span>
            </td>
            <td className="is-num yoy-pct-col">
              <span className="yoy-delta-pill" data-tone={grandDelta.status}>
                {formatDeltaPct(grandD.pct, grandDelta.status)}
              </span>
            </td>
            <td className="is-num yoy-share-col">
              <span className="yoy-share-val">{metric === 'qty' ? '—' : '100%'}</span>
            </td>
          </tr>

          {nodes.length === 0 ? (
            <tr className="yoy-tr yoy-tr--empty">
              <td colSpan={totalColSpan}>
                За вибраними фільтрами даних немає. Спробуйте змінити період, склад або скинути фільтр тренду.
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
