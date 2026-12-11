import { ActionIcon, Button, SegmentedControl, Skeleton, Tooltip } from '@mantine/core'
import { DatePickerInput } from '@mantine/dates'
import { IconDatabase, IconRefresh, IconSearch, IconX } from '@tabler/icons-react'
import { useCallback } from 'react'
import { useSearchParams } from 'react-router-dom'
import { usePermissions } from '@/features/auth'
import { problemMessage } from '@/shared/api/problem'
import { useApiQuery } from '@/shared/api/useApiQuery'
import { PermissionKeys } from '@/shared/auth/permissionKeys'
import { kyivDay, shiftDay } from '@/shared/lib/kyivTime'
import { PageHeader } from '@/shared/ui/PageHeader'
import { PageState } from '@/shared/ui/PageState'
import {
  getProductAnalytics,
  PRODUCT_ANALYTICS_SORT_VALUES,
  type AnalyticsSource,
  type ProductAnalytics,
  type ProductAnalyticsSort,
} from '../api/productAnalyticsApi'
import { AnalyticsInventory } from '../components/AnalyticsInventory'
import { AnalyticsProducts } from '../components/AnalyticsProducts'
import { AnalyticsReport } from '../components/AnalyticsReport'
import { dateLabel, dateRange, formatAmount } from '../lib/format'
import './product-analytics.css'

const TITLE = 'Аналітика товарів'
const MIN_END = '2000-01-01'
const CATALOG_ID = /^[\da-f]{8}(?:-[\da-f]{4}){3}-[\da-f]{12}$/i
const PERIODS = [30, 90, 180, 365] as const
const PERIOD_OPTIONS = PERIODS.map((days) => ({ value: String(days), label: `${days} дн.` }))
const VALID_SORTS = new Set<string>(PRODUCT_ANALYTICS_SORT_VALUES)

export function ProductAnalyticsPage() {
  const [params, setParams] = useSearchParams()
  const { can } = usePermissions()
  const legacyCatalogLink = !params.has('source') && CATALOG_ID.test(params.get('product') ?? '')
  const source: AnalyticsSource = params.get('source') === 'web' || legacyCatalogLink ? 'web' : 'dntrade'
  const days = PERIODS.find((period) => String(period) === params.get('days')) ?? 90
  const product = params.get('product')?.trim() || undefined
  const search = params.get('search')?.trim().slice(0, 120) ?? ''
  const rawSort = params.get('sort') ?? ''
  const sort: ProductAnalyticsSort = VALID_SORTS.has(rawSort) ? (rawSort as ProductAnalyticsSort) : 'net_desc'
  const rawEnd = params.get('end') ?? ''
  const yesterday = shiftDay(kyivDay(new Date()), -1)
  const parsedEnd = new Date(rawEnd)
  const end = rawEnd >= MIN_END && rawEnd <= yesterday && Number.isFinite(parsedEnd.getTime()) && parsedEnd.toISOString().slice(0, 10) === rawEnd ? rawEnd : undefined
  const rawPage = Number(params.get('page'))
  const page = Number.isInteger(rawPage) && rawPage > 0 ? Math.min(rawPage, 1_000_000) : 1
  const scope = JSON.stringify([source, days, end, product])
  const query = useApiQuery('product-analytics:' + JSON.stringify([scope, search, sort, page]), async (signal) => {
    const result = await getProductAnalytics(
      { source, days, end, product, search: search || undefined, sort: sort === 'net_desc' ? undefined : sort, page },
      signal,
    )
    return { ...result, data: result.data ? { scope, report: result.data } : undefined }
  }, { keepPrevious: true, staleTime: 120_000 })
  const report = query.data?.scope === scope ? query.data.report : undefined
  const inventory = report && !product && !report.selectedProduct ? <AnalyticsInventory inventory={report.inventory} /> : null
  const showProducts = Boolean(report && (report.trend.length || report.products.total || search))

  const update = useCallback(
    (patch: Record<string, string | undefined>, replace = true) => {
      setParams((current) => {
        const next = new URLSearchParams(current)
        for (const [key, value] of Object.entries(patch)) {
          if (value) next.set(key, value)
          else next.delete(key)
        }
        return next
      }, { replace })
    },
    [setParams],
  )

  const handleSearch = useCallback(
    (value: string) => {
      update({ search: value.trim() || undefined, page: undefined })
    },
    [update],
  )

  const handleSortChange = useCallback(
    (nextSort: ProductAnalyticsSort) => {
      update({ sort: nextSort === 'net_desc' ? undefined : nextSort, page: undefined })
    },
    [update],
  )

  function selectProduct(key: string) {
    update({ product: key, source }, false)
    const heading = document.getElementById('product-analytics-heading')
    heading?.focus({ preventScroll: true })
    heading?.scrollIntoView({ block: 'start' })
  }

  function goToProducts() {
    const products = document.getElementById('analytics-products')
    products?.scrollIntoView({ block: 'start' })
    products?.querySelector('input')?.focus({ preventScroll: true })
  }

  return (
    <>
      <PageHeader title={TITLE} actions={
        <div className="pa-heading-actions">
          {showProducts && <Button variant="default" radius="xl" disabled={query.status !== 'ready'} leftSection={<IconSearch size={16} stroke={1.8} />} onClick={goToProducts}>
            Знайти товар
          </Button>}
          <Tooltip label="Оновити звіт">
            <ActionIcon radius="xl" variant="default" aria-label="Оновити звіт" loading={query.isFetching} onClick={query.reload}>
              <IconRefresh size={17} stroke={1.8} />
            </ActionIcon>
          </Tooltip>
        </div>
      } />
      <div className="pa-page pa-product-workspace">
        <header className="pa-header" id="product-analytics-heading" tabIndex={-1} aria-label="Фільтри звіту">
          <div className="pa-filters">
            <div className="pa-source-field">
              <span className="mantine-InputWrapper-label" id="pa-source-label">Канал продажів</span>
              <SegmentedControl
                aria-labelledby="pa-source-label"
                value={source}
                data={[{ value: 'dntrade', label: 'Облік (архів)' }, { value: 'web', label: 'Інтернет-магазин' }]}
                onChange={(value) => update({ source: value, product: product && CATALOG_ID.test(product) ? product : undefined, page: undefined }, false)}
              />
            </div>
            <div className="pa-source-field">
              <span className="mantine-InputWrapper-label" id="pa-period-label">Період</span>
              <SegmentedControl
                aria-labelledby="pa-period-label"
                className="pa-period-options"
                value={String(days)}
                data={PERIOD_OPTIONS}
                onChange={(value) => update({ days: value, page: undefined })}
              />
            </div>
            <DatePickerInput
              label="Кінець періоду"
              value={end ?? report?.to ?? yesterday}
              minDate={MIN_END}
              maxDate={yesterday}
              valueFormat="DD.MM.YYYY"
              clearable={Boolean(end)}
              clearButtonProps={{ 'aria-label': 'Відкрити останній доступний період' }}
              onChange={(value) => update({ end: value ?? undefined, page: undefined })}
            />
            {product ? (
              <Button variant="light" color="gray" rightSection={<IconX size={16} stroke={1.8} />} onClick={() => update({ product: undefined }, false)}>
                Усі товари
              </Button>
            ) : null}
          </div>
        </header>

        {query.status === 'error' || query.status === 'forbidden' ? (
          <PageState kind={query.status} description={problemMessage(query.problem, 'Не вдалося завантажити товарну аналітику.')} onRetry={query.status === 'error' ? query.reload : undefined} />
        ) : report ? (
          <div className="pa-report" aria-busy={query.isFetching || undefined}>
            <Coverage report={report} onSetEnd={(date) => update({ end: date, page: undefined })}
              onShowArchive={() => update({ source: 'dntrade', product: product && CATALOG_ID.test(product) ? product : undefined, page: undefined, search: undefined }, false)} />
            {product && !report.selectedProduct ? (
              <p className="pa-coverage" role="status">
                Цього товару немає у вибраному каналі. Оберіть інший товар зі списку нижче або натисніть «Усі товари».
              </p>
            ) : null}
            <AnalyticsReport report={report} canOpenProduct={can(PermissionKeys.Catalog.ViewProducts)} onSelectProduct={selectProduct} />
            {showProducts && <AnalyticsProducts
              products={report.products}
              search={search}
              sort={sort}
              productKey={report.selectedProduct?.productKey}
              returnsAvailable={report.coverage.returnsAvailable}
              isFetching={query.isFetching}
              onSearch={handleSearch}
              onSortChange={handleSortChange}
              onPageChange={(value) => update({ page: value === 1 ? undefined : String(value) })}
              onSelect={selectProduct}
            />}
            {inventory && <details className="pa-methods"><summary>Залишки на сайті</summary>{inventory}</details>}
            {report.trend.length > 0 && <details className="pa-methods">
              <summary>Як розраховані показники</summary>
              <p>Дати згруповано за київським часом. Зміни порівнюються з попереднім періодом такої самої тривалості.</p>
              {source === 'dntrade' ? <p>Період облікового архіву обмежений датами завантажених документів продажу й повернень.</p> : null}
              <p>Чистий оборот враховує повернення покупців. Група важливості (A, B, C) показує частку товару в загальному обороті за період (A — основні продажі, B — середній внесок, C — найменша частка).</p>
              <p>Залишок береться з каталогу сайту після відрахування резервів. Кількість днів запасу розраховується для сайту за актуальний період за поточним темпом продажів.</p>
            </details>}
          </div>
        ) : query.isFetching ? <Loading /> : (
          <PageState kind="error" description="Не вдалося отримати звіт за вибраний період." onRetry={query.reload} />
        )}
      </div>
    </>
  )
}

function Coverage({ report, onSetEnd, onShowArchive }: { report: ProductAnalytics; onSetEnd: (date: string) => void; onShowArchive: () => void }) {
  const { firstSourceDay, lastSourceDay, ignoredDocuments, unmatchedLines, returnsAvailable } = report.coverage
  const archive = report.source === 'dntrade'
  const lastBeforePeriodEnd = Boolean(archive && lastSourceDay && lastSourceDay < report.to)
  const noOverlap = Boolean(firstSourceDay && (firstSourceDay > report.to || (archive && lastSourceDay && lastSourceDay < report.from)))
  const partial = Boolean(firstSourceDay && lastSourceDay && !noOverlap && (firstSourceDay > report.from || lastBeforePeriodEnd))

  return (
    <div className="pa-coverage" data-attention={partial || noOverlap || undefined}>
      <IconDatabase size={20} stroke={1.7} aria-hidden="true" />
      <div>
        <strong>{dateRange(report.from, report.to)}</strong>
        <p>{firstSourceDay && lastSourceDay ? `${archive ? 'Доступні облікові дані' : 'Зафіксовані продажі на сайті'}: ${dateRange(firstSourceDay, lastSourceDay)}` : 'У вибраному каналі ще немає підтверджених продажів.'}</p>
        {noOverlap ? <p>У вибраному каналі немає даних за вибрані дати.</p> : null}
        {partial ? <p>Дані вибраного каналу покривають лише частину вибраного періоду.</p> : null}
        {!returnsAvailable && report.trend.length > 0 ? <p>Дані про повернення недоступні або неповні — оборот показано без їх вирахування.</p> : null}
        {ignoredDocuments > 0 ? <p>Пропущено документів: {formatAmount(ignoredDocuments)}.</p> : null}
        {unmatchedLines > 0 ? <p>Позицій без відповідника в каталозі: {formatAmount(unmatchedLines)}.</p> : null}
      </div>
      {archive && lastSourceDay && lastBeforePeriodEnd ? (
        <Button variant="default" size="xs" onClick={() => onSetEnd(lastSourceDay)}>Завершити період {dateLabel(lastSourceDay)}</Button>
      ) : null}
      {!archive && !firstSourceDay && <Button variant="default" size="xs" onClick={onShowArchive}>Переглянути облікові продажі</Button>}
    </div>
  )
}

function Loading() {
  return (
    <div className="pa-report" role="status" aria-busy="true" aria-label="Завантаження товарної аналітики">
      <Skeleton height={62} radius={12} />
      <div className="pa-metrics">{[0, 1, 2, 3].map((key) => <Skeleton key={key} height={114} radius={12} />)}</div>
      <Skeleton height={320} radius={12} />
    </div>
  )
}
