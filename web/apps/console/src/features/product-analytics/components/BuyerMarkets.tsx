import { Button, CloseButton, Loader, SegmentedControl, Select, TextInput } from '@mantine/core'
import { useCallback, useMemo, useState, type ReactNode } from 'react'
import { Link, useLocation, useNavigate, useSearchParams } from 'react-router-dom'
import { compareSortableValues, ukCompare } from '@polivalko/shared/lib/searchEngine'
import { useApiQuery } from '@/shared/api/useApiQuery'
import { smartOptionsFilter } from '@/shared/lib/smartSelect'
import { useDebouncedSearch } from '@/shared/lib/useDebouncedSearch'
import { ReportYears } from './ReportYears'
import { readBusiness } from '../api/businessAnalytics'
import { dateRange } from '../lib/format'
import { IconArrowDown, IconArrowsSort, IconArrowUp, IconFileInvoice, IconMap2, IconMapPin, IconMapPinOff, IconReceipt2, IconSearch, IconShoppingBag, IconUsers, IconWallet } from '@tabler/icons-react'
import { MetricLabel, MetricTile, MetricTrack } from '@/shared/ui/MetricCard'
import { SupplierFilter } from '@/shared/ui/SupplierFilter'
import { formatValue } from './BusinessForecast'
import shapes from './ukraineRegions.json'
import './buyer-markets.css'

type Period = { count: number; returns: number; amount: number; lastPurchase: string | null }
type Settlement = Period & { code: string; name: string; x: number; y: number }
type Region = Period & { code: string; name: string; settlements: Settlement[] }
type Geography = { unknown: Period; regions: Region[]; withAddress: number }
type Source = 'combined' | 'documents' | 'registered' | 'online'
type Metric = 'count' | 'amount'
type Markets = Record<Source, Geography> & {
  year: number; through?: string; partnerCount: number; matches: number; excluded: number; unlinked: Period
  documentCounts?: { receipts: number; invoices: number; returns: number }
  partners: (Period & { id: string; name: string })[]
  shipmentLinks?: { ttn: number; number: number; ref: number; ambiguous: number; mapped: number; mappedByRegion: Record<string, number>
    senderRegisterConfigured?: boolean
    novaPoshta?: { status: 'complete'; months: number; documents: number; ttn: number; number: number; ambiguous: number; addedByRegion: Record<string, number> }
      | { status: 'not_configured' | 'rate_limited' | 'unavailable'; months: number } }
}
const sourceNames: Record<Source, string> = {
  combined: 'Доставка або адреса покупця',
  documents: 'Доставка за документами',
  registered: 'Адреса з картки покупця',
  online: 'Доставка замовлень із сайту',
}
const descriptions: Record<Source, string> = {
  combined: 'Для кожного продажу спочатку враховано місце доставки. Якщо область доставки невідома, використано адресу з картки покупця. Кожен продаж входить до підсумку один раз.',
  documents: 'Місце доставки з відправлення, накладної або пов’язаного замовлення. Сума повернень зменшує оборот.',
  registered: 'Продажі за областю з картки покупця. Ця адреса може відрізнятися від місця доставки.',
  online: 'Оплачені, відвантажені, готові до видачі та завершені замовлення із сайту. Місце доставки визначає довідник Нової пошти. Сума показана до вирахування повернень.',
}
const money = new Intl.NumberFormat('uk-UA', { minimumFractionDigits: 2, maximumFractionDigits: 2 })
const metricLabel = (value: number, metric: Metric) => metric === 'amount' ? money.format(value) + ' грн' : formatValue(value)
const colors = ['#d7ebe7', '#98d0bf', '#56af93', '#238267', '#10553e']

const paths: Record<string, { path: string; bounds: number[] }> = shapes

// The source is chosen for the whole country and kept when a region is opened. Choosing again inside
// the region could switch the source, and the region would then show another total than the map did.
function bestCoveredSource(data: Markets | undefined): Source {
  const sources: Source[] = ['combined', 'documents', 'registered', 'online']
  let best: Source = 'documents'
  let bestMapped = -1
  let bestKnown = -1
  for (const source of sources) {
    if (!data?.[source]) continue
    const regions = data[source].regions
    const known = regions.reduce((sum, r) => sum + r.count, 0)
    const mapped = regions.reduce((sum, r) => sum + (r.settlements ?? []).reduce((n, p) => n + p.count, 0), 0)
    if (mapped > bestMapped || (mapped === bestMapped && known > bestKnown)) {
      best = source
      bestMapped = mapped
      bestKnown = known
    }
  }
  return best
}

function SettlementMap({ region, metric }: { region: Region; metric: Metric }) {
  const [selected, setSelected] = useState('')
  const { points, plotted, peak, known } = useMemo(() => {
    const sorted = [...(region.settlements ?? [])].sort((a, b) => b[metric] - a[metric] || a.name.localeCompare(b.name, 'uk') || a.code.localeCompare(b.code))
    const visible = sorted.filter((p) => p[metric] > 0)
    const totals = sorted.reduce(
      (acc, p) => ({ count: acc.count + p.count, amount: acc.amount + p.amount }),
      { count: 0, amount: 0 },
    )
    return { points: sorted, plotted: visible, peak: visible[0]?.[metric] ?? 0, known: totals }
  }, [metric, region.settlements])
  const active = points.find((p) => p.code === selected) ?? plotted[0]
  const { path, bounds } = paths[region.code]
  const maxRadius = Math.min(bounds[2], bounds[3]) * .045
  return <>
    <ul className="market-stats" aria-label="Показники регіону">
      <MetricTile icon={IconShoppingBag} label="Продажів у регіоні"><strong>{formatValue(region.count)}</strong></MetricTile>
      <MetricTile icon={IconWallet} label="Чистий обсяг продажів у регіоні"><strong>{money.format(region.amount)} грн</strong></MetricTile>
      <MetricTile icon={IconMapPin} label="Продажів із відомим містом / селом"><strong>{formatValue(known.count)} із {formatValue(region.count)}</strong></MetricTile>
    </ul>
    <div className="ba-market-map ba-locality-map">
      <svg viewBox={bounds.join(' ')} aria-label={'Населені пункти · ' + region.name} role="group">
        <path d={path} fill="#e8f3ed" stroke="#82a695" strokeWidth={1.3} vectorEffect="non-scaling-stroke" fillRule="evenodd" />
        {plotted.map(p => <circle key={p.code} cx={p.x} cy={p.y} r={maxRadius * Math.sqrt(p[metric] / peak)}
          fill={active?.code === p.code ? '#075942' : '#249574'} fillOpacity={.76} stroke="#fff" strokeWidth={1}
          vectorEffect="non-scaling-stroke" role="button" tabIndex={0} aria-pressed={active?.code === p.code}
          aria-label={p.name + ' · ' + metricLabel(p[metric], metric)} onClick={() => setSelected(p.code)}
          onFocus={() => setSelected(p.code)} onKeyDown={e => { if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); setSelected(p.code) } }}>
          <title>{p.name} · {metricLabel(p[metric], metric)}</title></circle>)}
      </svg>
      <div className="ba-market-region" aria-live="polite">
        {active && <><strong>{active.name}</strong><span>{formatValue(active.count)} продажів · {formatValue(active.returns)} повернень</span>
          <span>{money.format(active.amount)} грн</span></>}
        {peak > 0 ? <span>Площа круга відповідає {metric === 'count' ? 'кількості продажів' : 'сумі обороту у гривнях'}. Найбільший круг · {metricLabel(peak, metric)}.</span>
          : <span>{points.length ? 'У визначених населених пунктах немає додатного значення для цього показника.'
            : region.count || region.returns ? 'Область відома, але в цих продажах не вдалося визначити населений пункт.'
              : 'У цьому джерелі за вибраний рік немає продажів із підтвердженим регіоном.'}</span>}
      </div>
    </div>
    {points.length > 0 && <div className="ba-table"><table><thead><tr><th>Населений пункт</th><th>Оборот, грн</th><th>Продажів</th><th>Повернень</th></tr></thead>
      <tbody>{points.map(p => <tr
        key={p.code}
        className="app-row-clickable"
        onClick={(event) => {
          if (event.target instanceof HTMLElement && event.target.closest('a, button, input')) return
          setSelected(p.code)
        }}
      ><th><button type="button" aria-pressed={active?.code === p.code} onClick={() => setSelected(p.code)}>{p.name}</button></th>
        <td className="app-money">{money.format(p.amount)}</td><td className="app-number">{formatValue(p.count)}</td><td className="app-number">{formatValue(p.returns)}</td></tr>)}</tbody></table></div>}
    <p>Область відома, населений пункт не визначено: {formatValue(region.count - known.count)} продажів · {money.format(region.amount - known.amount)} грн.</p>
  </>
}

function RegionalMap({ data, metric, regionCode, onRegion }: {
  data: Geography; metric: Metric; regionCode: string; onRegion: (code: string) => void
}) {
  const { recorded, sortedRecorded, peak, known } = useMemo(() => {
    const rec = data.regions.filter((r) => r.count || r.returns)
    const ranked = rec.filter((r) => r[metric] > 0).sort((a, b) => b[metric] - a[metric] || a.name.localeCompare(b.name, 'uk'))
    const byMetric = [...rec].sort((a, b) => b[metric] - a[metric])
    const knownCount = rec.reduce((sum, r) => sum + r.count, 0)
    return { recorded: rec, sortedRecorded: byMetric, peak: ranked[0]?.[metric] ?? 0, known: knownCount }
  }, [data.regions, metric])
  const selected = data.regions.find((r) => r.code === regionCode)
  const total = known + data.unknown.count
  const share = total ? (known / total).toLocaleString('uk-UA', { style: 'percent', maximumFractionDigits: 2 }) : null
  return <>
    {selected ? <SettlementMap key={selected.code} region={selected} metric={metric} /> : <>
    <ul className="market-stats" aria-label="Географія продажів за рік">
      <MetricTile icon={IconShoppingBag} label="Продажів за період"><strong>{formatValue(total)}</strong></MetricTile>
      <MetricTile icon={IconMapPin} label="З відомою областю">
        <strong>{formatValue(known)}</strong>{share && <small>{share} усіх продажів</small>}
        <MetricTrack value={known} max={total} />
      </MetricTile>
      <MetricTile icon={IconMapPinOff} label="Без визначеної області">
        <strong>{formatValue(data.unknown.count)}</strong>
      </MetricTile>
    </ul>
    <div className="market-geography"><div className="market-figure">
    <div className="ba-market-map">
      <svg viewBox="-12 42 1035 706" aria-label="Карта продажів за областями України" role="group">
        {data.regions.map(r => {
          const color = r[metric] > 0 && peak ? colors[Math.min(4, Math.floor(5*r[metric]/peak))] : r.amount < 0 && metric === 'amount' ? '#a26154' : '#e9edef'
          return <path key={r.code} d={paths[r.code].path} fillRule="evenodd" fill={color} stroke="#fff"
            strokeWidth={1} tabIndex={0} role="button"
            aria-label={r.name + ' · ' + metricLabel(r[metric], metric)} onClick={() => onRegion(r.code)}
            onKeyDown={e => { if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); onRegion(r.code) } }}>
            <title>{r.name} · {metricLabel(r[metric], metric)}</title></path>
        })}
      </svg>
    </div>
    <p className="ba-map-legend"><span>Менше</span>{colors.map(c => <i style={{ background: c }} key={c} />)}<span>Більше</span>
      <i style={{ background: '#e9edef' }} /><span>Без додатного значення</span>
      {metric === 'amount' && <><i style={{ background: '#a26154' }} /><span>Від’ємний оборот</span></>}</p>
    </div>
    {recorded.length > 0 && <div className="ba-table"><table><thead><tr><th>Область</th><th>Оборот, грн</th><th>Продажів</th></tr></thead>
      <tbody>{sortedRecorded.map(r => <tr
        key={r.code}
        className="app-row-clickable"
        onClick={(event) => {
          if (event.target instanceof HTMLElement && event.target.closest('a, button, input')) return
          onRegion(r.code)
        }}
      >
        <th><button type="button" onClick={() => onRegion(r.code)}>{r.name}</button></th><td className="app-money">{money.format(r.amount)}</td><td className="app-number">{formatValue(r.count)}</td></tr>)}</tbody></table></div>}
    </div>
    {!known && <p role="status">{total ? 'У вибраних продажах немає підтвердженої області — розподіл за областями побудувати неможливо.' : 'За цей рік у вибраному джерелі немає продажів.'}</p>}
    <p>Область не визначено: {formatValue(data.unknown.count)} продажів · {money.format(data.unknown.amount)} грн.</p>
    </>}
    {selected && data.unknown.count > 0 && <p>Ще {formatValue(data.unknown.count)} продажів у цьому джерелі за рік мають невідому область.</p>}
    {total > 0 && data.withAddress === 0 && <p>За вибраний рік у джерелі немає адреси чи населеного пункту для жодного продажу.</p>}
    <small>Геодані · <a href="https://www.openstreetmap.org/copyright">© OpenStreetMap contributors</a>
      {' · '}<a href="https://www.geoboundaries.org/">geoBoundaries</a>{' · '}<a href="https://github.com/alexbabintsev/ua-geo">КАТОТТГ / ua-geo</a></small>
  </>
}

export function BuyerMarkets({ sectionSelect }: { sectionSelect?: ReactNode }) {
  return (
    <ReportYears report="markets" fallbackHeader={sectionSelect ? <div className="ba-toolbar">{sectionSelect}</div> : null}>
      {(year, years) => <MarketReport year={year} years={years} sectionSelect={sectionSelect} />}
    </ReportYears>
  )
}

type PartnerSortKey = 'name' | 'count' | 'returns' | 'amount' | 'lastPurchase'
const PARTNER_SORT_COLS: { key: PartnerSortKey; label: string; defaultDir: 'asc' | 'desc' }[] = [
  { key: 'name', label: 'Покупець', defaultDir: 'asc' },
  { key: 'amount', label: 'Оборот, грн', defaultDir: 'desc' },
  { key: 'count', label: 'Продажів', defaultDir: 'desc' },
  { key: 'returns', label: 'Повернень', defaultDir: 'desc' },
  { key: 'lastPurchase', label: 'Остання покупка', defaultDir: 'desc' },
]
const VALID_PARTNER_SORTS = new Set<string>(PARTNER_SORT_COLS.map(c => c.key))

function parsePartnerSort(raw: string): { key: PartnerSortKey; dir: 'asc' | 'desc' } | null {
  if (!raw) return null
  const idx = raw.lastIndexOf('_')
  if (idx <= 0) return null
  const key = raw.slice(0, idx)
  const dir = raw.slice(idx + 1)
  if (!VALID_PARTNER_SORTS.has(key) || (dir !== 'asc' && dir !== 'desc')) return null
  return { key: key as PartnerSortKey, dir }
}

function MarketReport({ year, years, sectionSelect }: { year: number; years: number[]; sectionSelect?: ReactNode }) {
  const location = useLocation()
  const navigate = useNavigate()
  const [params, setParams] = useSearchParams()
  const rawSource = params.get('source')
  const regionCode = params.get('region') ?? ''
  const metric: Metric = params.get('metric') === 'amount' ? 'amount' : 'count'
  const rawPartnerSort = params.get('partnerSort') ?? ''
  const partnerSort = parsePartnerSort(rawPartnerSort)

  const changeParam = useCallback(
    (key: string, value: string) => {
      setParams(
        (current) => {
          const next = new URLSearchParams(current)
          if (key === 'year' || key === 'partnerSearch' || key === 'carrier' || key === 'partnerSort') {
            next.delete('partnerPage')
          }
          if (value) next.set(key, value)
          else next.delete(key)
          return next
        },
        { replace: true },
      )
    },
    [setParams],
  )

  const search = (params.get('partnerSearch') ?? '').slice(0, 120)
  const commitPartnerSearch = useCallback(
    (value: string) => {
      changeParam('partnerSearch', value.trim().slice(0, 120))
    },
    [changeParam],
  )
  const partnerSearchInput = useDebouncedSearch(search, commitPartnerSearch, 300)

  const page = Math.max(1, Math.trunc(Number(params.get('partnerPage'))) || 1)
  const args = new URLSearchParams({ analysis: 'markets', year: String(year), page: String(page), search })
  if (params.get('supplier')) args.set('supplier', params.get('supplier')!)
  const withCarrier = params.get('carrier') === 'nova-poshta'
  if (withCarrier) args.set('carrier', 'nova-poshta')
  if (partnerSort) args.set('sort', `${partnerSort.key}_${partnerSort.dir}`)
  const query = useApiQuery(
    'markets-' + args,
    (signal) => readBusiness<Markets>('documents', args.toString(), signal),
    { keepPrevious: false, staleTime: 180_000 },
  )
  const failed = query.status === 'error' || query.status === 'forbidden'
  const data = !failed && query.data?.year === year && Boolean(query.data.shipmentLinks?.novaPoshta) === withCarrier ? query.data : undefined
  const carrier = data?.shipmentLinks?.novaPoshta
  const defaultSource = useMemo(() => bestCoveredSource(data), [data])
  const source = (rawSource === 'combined' && data?.combined) || rawSource === 'documents' || rawSource === 'registered' || rawSource === 'online'
    ? rawSource : defaultSource
  const geography = data?.[source]
  const regionOptions = useMemo(
    () => (geography?.regions ?? []).map(r => ({ value: r.code, label: r.name })),
    [geography?.regions],
  )
  const sortedPartners = useMemo(() => {
    const list = data?.partners ?? []
    if (!partnerSort) return list
    const factor = partnerSort.dir === 'desc' ? -1 : 1
    return [...list].sort((a, b) => {
      const av = a[partnerSort.key]
      const bv = b[partnerSort.key]
      const aEmpty = av === null || av === undefined || av === ''
      const bEmpty = bv === null || bv === undefined || bv === ''
      if (aEmpty && bEmpty) return ukCompare(a.name, b.name)
      if (aEmpty) return 1
      if (bEmpty) return -1
      return compareSortableValues(av, bv) * factor || ukCompare(a.name, b.name)
    })
  }, [data?.partners, partnerSort])

  function togglePartnerSort(key: PartnerSortKey, defaultDir: 'asc' | 'desc') {
    partnerSearchInput.flush()
    if (partnerSort?.key === key) {
      changeParam('partnerSort', `${key}_${partnerSort.dir === 'asc' ? 'desc' : 'asc'}`)
    } else {
      changeParam('partnerSort', `${key}_${defaultDir}`)
    }
  }
  return <div className="buyer-markets">
    <div className="ba-toolbar market-top-toolbar">
      {sectionSelect}
      <Select
        className="market-year-select"
        size="xs"
        radius="xl"
        aria-label="Рік"
        allowDeselect={false}
        value={String(year)}
        data={years.map(v => ({ value: String(v), label: String(v) }))}
        onChange={val => val && changeParam('year', val)}
      />
      <SupplierFilter compact through={year + '-12-31'} />
      <Select
        className="market-source-select"
        size="xs"
        radius="xl"
        aria-label="Джерело адреси"
        allowDeselect={false}
        value={source}
        data={Object.entries(sourceNames).map(([value, label]) => ({ value, label }))}
        onChange={val => val && changeParam('source', val)}
      />
      <Select
        className="market-region-select"
        size="xs"
        radius="xl"
        searchable
        clearable
        filter={smartOptionsFilter}
        aria-label="Регіон карти"
        placeholder="Уся Україна"
        nothingFoundMessage="Область не знайдено"
        disabled={!geography}
        value={geography?.regions.some(r => r.code === regionCode) ? regionCode : null}
        data={regionOptions}
        onChange={val => changeParam('region', val ?? '')}
      />
      <SegmentedControl
        className="market-metric-toggle"
        size="xs"
        aria-label="Показник карти"
        value={metric}
        onChange={v => changeParam('metric', v)}
        data={[{ value: 'count', label: 'Кількість продажів' }, { value: 'amount', label: 'Оборот, грн' }]}
      />
    </div>
    <section className="pa-card" aria-labelledby="market-map-title">
      <header className="market-header">
        <h2 id="market-map-title"><MetricLabel icon={IconMap2}>Географія продажів</MetricLabel></h2>
      </header>
      <div className="market-body">
        {failed ? <div role="alert" className="market-status">{query.problem?.title ?? 'Не вдалося завантажити звіт.'}
          <Button size="xs" variant="default" onClick={query.reload}>Повторити</Button></div>
          : geography ? <RegionalMap key={source + year} data={geography} metric={metric} regionCode={regionCode} onRegion={code => changeParam('region', code)} />
            : <div role="status" className="market-status"><Loader size={16} />Завантажуємо географію продажів…</div>}
        {data?.documentCounts && source !== 'online' && <p>{data.through ? dateRange(`${year}-01-01`, data.through) : year} · по Україні: окремих чеків — {formatValue(data.documentCounts.receipts)},
          {' '}видаткових накладних — {formatValue(data.documentCounts.invoices)}, повернень — {formatValue(data.documentCounts.returns)}.
          {' '}Повернення зменшують оборот. На карті показано продажі з визначеною областю.</p>}
        {data?.shipmentLinks && data.shipmentLinks.senderRegisterConfigured !== false && (source === 'combined' || source === 'documents') && <label><input type="checkbox" checked={withCarrier}
          onChange={event => changeParam('carrier', event.currentTarget.checked ? 'nova-poshta' : '')} /> Врахувати відправлення Нової пошти</label>}
        {(data?.shipmentLinks?.senderRegisterConfigured === false || carrier?.status === 'not_configured') && (source === 'combined' || source === 'documents') &&
          <p role="status">Інтеграція з кабінетом Нової пошти не підключена — на карті показано дані обліку.</p>}
        {carrier && carrier.status !== 'not_configured' && (source === 'documents' || source === 'combined') && <p role="status">{carrier.status === 'complete'
          ? `Експрес-накладних Нової пошти: ${formatValue(carrier.documents)} (збігів за ТТН — ${carrier.ttn}, за номером замовлення — ${carrier.number}). Додатково визначено область для ${formatValue(regionCode ? carrier.addedByRegion[regionCode] ?? 0 : Object.values(carrier.addedByRegion).reduce((a,b) => a+b, 0))} продажів.`
          : carrier.status === 'rate_limited' ? `Нова пошта тимчасово обмежила запити (оброблено ${carrier.months} міс.) — на карті показано дані обліку.`
            : `Не вдалося отримати дані Нової пошти за ${year} рік — на карті показано дані обліку.`}</p>}
        {geography && <details className="market-method"><summary>Як визначено адресу</summary><p>{descriptions[source]}</p>
          {data?.shipmentLinks && (source === 'combined' || source === 'documents') && <p>
            Продажів на карті за відправленнями: {formatValue(regionCode && paths[regionCode] ? data.shipmentLinks.mappedByRegion[regionCode] ?? 0 : data.shipmentLinks.mapped)}.
            За рік по Україні пов’язано за ТТН — {formatValue(data.shipmentLinks.ttn)}, за номером замовлення — {formatValue(data.shipmentLinks.number)},
            за внутрішнім кодом — {formatValue(data.shipmentLinks.ref)}.
            {data.shipmentLinks.ambiguous > 0 && <> Неоднозначних збігів — {formatValue(data.shipmentLinks.ambiguous)}.</>}
          </p>}
        </details>}
      </div>
    </section>
    <section className="pa-card" aria-labelledby="market-partners-title">
      <header className="market-header">
        <h2 id="market-partners-title"><MetricLabel icon={IconUsers}>Рейтинг покупців</MetricLabel></h2>
        <div className="market-header-actions">
          <TextInput
            size="sm"
            radius="xl"
            aria-label="Пошук покупця"
            placeholder="Знайти покупця…"
            maxLength={120}
            leftSection={<IconSearch size={16} aria-hidden="true" />}
            rightSection={
              partnerSearchInput.text ? (
                <CloseButton size="sm" aria-label="Очистити пошук" onClick={partnerSearchInput.clear} />
              ) : null
            }
            value={partnerSearchInput.text}
            onChange={e => partnerSearchInput.changeText(e.currentTarget.value)}
            onKeyDown={e => { if (e.key === 'Enter') partnerSearchInput.flush() }}
            style={{ minWidth: 230 }}
          />
          {data && data.matches > 25 && (
            <nav className="market-pages" aria-label="Сторінки покупців">
              <Button size="xs" variant="default" disabled={page <= 1} onClick={() => changeParam('partnerPage', String(page - 1))}>Назад</Button>
              <span>{page} / {Math.ceil(data.matches / 25)}</span>
              <Button size="xs" variant="default" disabled={page * 25 >= data.matches} onClick={() => changeParam('partnerPage', String(page + 1))}>Далі</Button>
            </nav>
          )}
        </div>
      </header>
      <div className="market-body">
        {failed ? <p>Рейтинг покупців недоступний.</p>
          : !data ? <div role="status" className="market-status"><Loader size={16} />Завантажуємо рейтинг покупців…</div>
          : <>
            <ul className="market-stats" aria-label="Підсумки продажів за покупцями">
              <MetricTile icon={IconFileInvoice} label="Покупців із документами"><strong>{formatValue(data.partnerCount)}</strong></MetricTile>
              <MetricTile
                icon={IconReceipt2}
                label="Продажів без покупця"
                hint="Роздрібні касові чеки та документи, у яких не вказано конкретного покупця."
              ><strong>{formatValue(data.unlinked.count)}</strong></MetricTile>
              <MetricTile
                icon={IconWallet}
                label="Чистий обсяг продажів без покупця"
                hint="Чистий обсяг продажів за чеками й документами без зазначення конкретного покупця."
              ><strong>{money.format(data.unlinked.amount)} грн</strong></MetricTile>
            </ul>
            {data.excluded > 0 && <p>Виключено документів із непідтвердженою сумою, валютою або статусом: {formatValue(data.excluded)}.</p>}
            {sortedPartners.length > 0 ? <div className="ba-table" aria-busy={query.isFetching || undefined}><table aria-label="Рейтинг покупців за чистим обсягом продажів"><thead><tr>
              {PARTNER_SORT_COLS.map(col => {
                const active = partnerSort?.key === col.key
                const Icon = active ? (partnerSort.dir === 'asc' ? IconArrowUp : IconArrowDown) : IconArrowsSort
                return <th key={col.key} scope="col" aria-sort={active ? (partnerSort.dir === 'asc' ? 'ascending' : 'descending') : 'none'}>
                  <button type="button" className="ba-sort-btn" onClick={() => togglePartnerSort(col.key, col.defaultDir)}>
                    <span>{col.label}</span>
                    <Icon size={13} stroke={1.8} aria-hidden="true" style={{ opacity: active ? 1 : 0.45 }} />
                  </button>
                </th>
              })}
            </tr></thead>
              <tbody>{sortedPartners.map(p => <tr
                key={p.id}
                className="app-row-clickable"
                onClick={(event) => {
                  if (event.target instanceof HTMLElement && event.target.closest('a, button, input')) return
                  navigate('/finance/partners/' + p.id, { state: { documentBackground: location, marketSearch: params.toString() } })
                }}
              ><th scope="row"><Link to={'/finance/partners/' + p.id} state={{ documentBackground: location, marketSearch: params.toString() }}>{p.name}</Link></th>
                <td className="app-money">{money.format(p.amount)}</td><td className="app-number">{formatValue(p.count)}</td><td className="app-number">{formatValue(p.returns)}</td><td>{p.lastPurchase ?? '—'}</td></tr>)}</tbody>
            </table></div> : <p role="status">{search ? 'За цим пошуком покупців не знайдено.' : 'За цей рік немає продажів із зазначеним покупцем.'}</p>}
            {data.matches > 25 && <nav className="market-pages app-table-bottom-pager" aria-label="Сторінки покупців">
              <Button size="xs" variant="default" disabled={page <= 1} onClick={() => changeParam('partnerPage', String(page - 1))}>Назад</Button>
              <span>{page} / {Math.ceil(data.matches / 25)}</span>
              <Button size="xs" variant="default" disabled={page * 25 >= data.matches} onClick={() => changeParam('partnerPage', String(page + 1))}>Далі</Button>
            </nav>}
          </>}
      </div>
    </section>
  </div>
}
