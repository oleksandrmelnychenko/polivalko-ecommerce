import { Button, CloseButton, Loader, SegmentedControl, Select, TextInput } from '@mantine/core'
import { useCallback, useMemo, useState } from 'react'
import { Link, useLocation, useSearchParams } from 'react-router-dom'
import { compareSortableValues, ukCompare } from '@polivalko/shared/lib/searchEngine'
import { useApiQuery } from '@/shared/api/useApiQuery'
import { smartOptionsFilter } from '@/shared/lib/smartSelect'
import { useDebouncedSearch } from '@/shared/lib/useDebouncedSearch'
import { ReportYears } from './ReportYears'
import { readBusiness } from '../api/businessAnalytics'
import { dateRange } from '../lib/format'
import { IconArrowDown, IconArrowsSort, IconArrowUp, IconFileInvoice, IconMap2, IconMapPin, IconMapPinOff, IconReceipt2, IconSearch, IconShoppingBag, IconUsers, IconWallet } from '@tabler/icons-react'
import { MetricLabel, MetricTile, MetricTrack } from '@/shared/ui/MetricCard'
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
const sourceNames: Record<Source, string> = { combined: 'Доставка або адреса покупця', documents: 'Доставка за документами', registered: 'Адреса контрагента', online: 'Доставка вебзамовлень' }
const descriptions: Record<Source, string> = {
  combined: 'Для кожної покупки спочатку враховано місце доставки. Якщо регіон доставки невідомий, використано адресу контрагента. Кожна покупка входить до підсумку один раз.',
  documents: 'Місце доставки з відправлення, накладної або пов’язаного замовлення. Повернення зменшують оборот.',
  registered: 'Продажі за областю з картки контрагента. Ця адреса може відрізнятися від місця доставки.',
  online: 'Оплачені, відвантажені, готові до видачі та завершені вебзамовлення. Місце доставки визначає довідник Нової пошти. Сума відображає вартість замовлень до вирахування повернень.',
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
  const points = [...(region.settlements ?? [])].sort((a, b) => b[metric] - a[metric] || a.name.localeCompare(b.name, 'uk') || a.code.localeCompare(b.code))
  const plotted = points.filter(p => p[metric] > 0)
  const peak = plotted[0]?.[metric] ?? 0
  const active = points.find(p => p.code === selected) ?? plotted[0]
  const known = points.reduce((totals, p) => ({ count: totals.count + p.count, amount: totals.amount + p.amount }), { count: 0, amount: 0 })
  const { path, bounds } = paths[region.code]
  const maxRadius = Math.min(bounds[2], bounds[3]) * .045
  return <>
    <ul className="market-stats" aria-label="Показники регіону">
      <MetricTile icon={IconShoppingBag} label="Покупок у регіоні"><strong>{formatValue(region.count)}</strong></MetricTile>
      <MetricTile icon={IconWallet} label="Сума у регіоні"><strong>{money.format(region.amount)} грн</strong></MetricTile>
      <MetricTile icon={IconMapPin} label="Покупок із визначеним населеним пунктом"><strong>{formatValue(known.count)} із {formatValue(region.count)}</strong></MetricTile>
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
        {active && <><strong>{active.name}</strong><span>{formatValue(active.count)} покупок · {formatValue(active.returns)} повернень</span>
          <span>{money.format(active.amount)} грн</span></>}
        {peak > 0 ? <span>Площа круга відповідає {metric === 'count' ? 'кількості покупок' : 'сумі у гривнях'}. Найбільший круг · {metricLabel(peak, metric)}.</span>
          : <span>{points.length ? 'У визначених населених пунктах немає додатного значення для цього показника.'
            : region.count || region.returns ? 'Область відома, але в цих продажах не вдалося визначити населений пункт.'
              : 'У цьому джерелі за вибраний рік немає продажів із підтвердженою прив’язкою до регіону.'}</span>}
      </div>
    </div>
    {points.length > 0 && <div className="ba-table"><table><thead><tr><th>Населений пункт</th><th>Покупок</th><th>Повернень</th><th>Сума, грн</th></tr></thead>
      <tbody>{points.map(p => <tr key={p.code}><th><button type="button" aria-pressed={active?.code === p.code} onClick={() => setSelected(p.code)}>{p.name}</button></th>
        <td>{formatValue(p.count)}</td><td>{formatValue(p.returns)}</td><td>{money.format(p.amount)}</td></tr>)}</tbody></table></div>}
    <p>Область відома, населений пункт не визначено · {formatValue(region.count - known.count)} покупок · {money.format(region.amount - known.amount)} грн.</p>
  </>
}

function RegionalMap({ data, metric, regionCode, onRegion }: {
  data: Geography; metric: Metric; regionCode: string; onRegion: (code: string) => void
}) {
  const recorded = data.regions.filter(r => r.count || r.returns)
  const ranking = recorded.filter(r => r[metric] > 0).sort((a, b) => b[metric] - a[metric] || a.name.localeCompare(b.name, 'uk'))
  const peak = ranking[0]?.[metric] ?? 0
  const selected = data.regions.find(r => r.code === regionCode)
  const known = recorded.reduce((sum, r) => sum + r.count, 0)
  const total = known + data.unknown.count
  const share = total ? (known / total).toLocaleString('uk-UA', { style: 'percent', maximumFractionDigits: 2 }) : null
  return <>
    {selected ? <SettlementMap key={selected.code} region={selected} metric={metric} /> : <>
    <ul className="market-stats" aria-label="Географія покупок за рік">
      <MetricTile icon={IconShoppingBag} label="Покупок за період"><strong>{formatValue(total)}</strong></MetricTile>
      <MetricTile icon={IconMapPin} label="З відомою областю">
        <strong>{formatValue(known)}</strong>{share && <small>{share} усіх покупок</small>}
        <MetricTrack value={known} max={total} />
      </MetricTile>
      <MetricTile icon={IconMapPinOff} label="Без визначеної області">
        <strong>{formatValue(data.unknown.count)}</strong>
      </MetricTile>
    </ul>
    <div className="market-geography"><div className="market-figure">
    <div className="ba-market-map">
      <svg viewBox="-12 42 1035 706" aria-label="Карта покупок за областями України" role="group">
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
    {recorded.length > 0 && <div className="ba-table"><table><thead><tr><th>Область</th><th>Покупок</th><th>Сума, грн</th></tr></thead>
      <tbody>{[...recorded].sort((a,b) => b[metric]-a[metric]).map(r => <tr key={r.code}>
        <th><button onClick={() => onRegion(r.code)}>{r.name}</button></th><td>{formatValue(r.count)}</td><td>{money.format(r.amount)}</td></tr>)}</tbody></table></div>}
    </div>
    {!known && <p role="status">{total ? 'У вибраних продажах немає підтвердженої області. Лідера визначити неможливо.' : 'За цей рік у вибраному джерелі немає покупок.'}</p>}
    <p>Регіон невідомий · {formatValue(data.unknown.count)} покупок · {money.format(data.unknown.amount)} грн.</p>
    </>}
    {selected && data.unknown.count > 0 && <p>Ще {formatValue(data.unknown.count)} покупок у цьому джерелі за рік мають невідому область.</p>}
    {total > 0 && data.withAddress === 0 && <p>За вибраний рік у джерелі немає адреси чи населеного пункту для жодної покупки.</p>}
    <small>Геодані · <a href="https://www.openstreetmap.org/copyright">© OpenStreetMap contributors</a>
      {' · '}<a href="https://www.geoboundaries.org/">geoBoundaries</a>{' · '}<a href="https://github.com/alexbabintsev/ua-geo">КАТОТТГ / ua-geo</a></small>
  </>
}

export function BuyerMarkets() {
  return <ReportYears report="markets">{(year, years) => <MarketReport year={year} years={years} />}</ReportYears>
}

type PartnerSortKey = 'name' | 'count' | 'returns' | 'amount' | 'lastPurchase'
const PARTNER_SORT_COLS: { key: PartnerSortKey; label: string; defaultDir: 'asc' | 'desc' }[] = [
  { key: 'name', label: 'Контрагент', defaultDir: 'asc' },
  { key: 'count', label: 'Покупок', defaultDir: 'desc' },
  { key: 'returns', label: 'Повернень', defaultDir: 'desc' },
  { key: 'amount', label: 'Чистий оборот, грн', defaultDir: 'desc' },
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

function MarketReport({ year, years }: { year: number; years: number[] }) {
  const location = useLocation()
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
  const withCarrier = params.get('carrier') === 'nova-poshta'
  if (withCarrier) args.set('carrier', 'nova-poshta')
  if (partnerSort) args.set('sort', `${partnerSort.key}_${partnerSort.dir}`)
  const query = useApiQuery('markets-' + args, (signal) => readBusiness<Markets>('documents', args.toString(), signal), { keepPrevious: true })
  const failed = query.status === 'error' || query.status === 'forbidden'
  const data = !failed && query.data?.year === year && Boolean(query.data.shipmentLinks?.novaPoshta) === withCarrier ? query.data : undefined
  const carrier = data?.shipmentLinks?.novaPoshta
  const source = (rawSource === 'combined' && data?.combined) || rawSource === 'documents' || rawSource === 'registered' || rawSource === 'online'
    ? rawSource : bestCoveredSource(data)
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
    <section className="pa-card" aria-labelledby="market-map-title">
      <header className="market-header">
        <h2 id="market-map-title"><MetricLabel icon={IconMap2}>Географія покупок</MetricLabel></h2>
        <label className="market-year">Рік <select aria-label="Рік" value={year} onChange={e => changeParam('year', e.target.value)}>
          {years.map(value => <option key={value}>{value}</option>)}
        </select></label>
      </header>
      <div className="market-body">
        <div className="market-controls">
          <label>Джерело адреси<select value={source} onChange={e => changeParam('source', e.target.value)}>
            {Object.entries(sourceNames).map(([value, label]) => <option key={value} value={value}>{label}</option>)}
          </select></label>
          <Select
            size="sm"
            radius="xl"
            searchable
            clearable
            filter={smartOptionsFilter}
            label="Регіон"
            aria-label="Регіон карти"
            placeholder="Уся Україна"
            nothingFoundMessage="Область не знайдено"
            disabled={!geography}
            value={geography?.regions.some(r => r.code === regionCode) ? regionCode : null}
            data={regionOptions}
            onChange={val => changeParam('region', val ?? '')}
            style={{ minWidth: 210 }}
          />
          <SegmentedControl aria-label="Показник карти" value={metric} onChange={v => changeParam('metric', v)}
            data={[{ value: 'count', label: 'Кількість покупок' }, { value: 'amount', label: 'Сума, грн' }]} />
        </div>
        {failed ? <div role="alert" className="market-status">{query.problem?.title ?? 'Не вдалося завантажити звіт.'}
          <Button size="xs" variant="default" onClick={query.reload}>Повторити</Button></div>
          : geography ? <RegionalMap key={source + year} data={geography} metric={metric} regionCode={regionCode} onRegion={code => changeParam('region', code)} />
            : <div role="status" className="market-status"><Loader size={16} />Читаємо реєстр продажів…</div>}
        {data?.documentCounts && source !== 'online' && <p>{data.through ? dateRange(`${year}-01-01`, data.through) : year} · по Україні · окремих чеків {formatValue(data.documentCounts.receipts)} ·
          {' '}видаткових накладних {formatValue(data.documentCounts.invoices)} · повернень {formatValue(data.documentCounts.returns)}.
          {' '}Повернення зменшують суму обороту. На карті показано покупки з визначеною областю.</p>}
        {data?.shipmentLinks && data.shipmentLinks.senderRegisterConfigured !== false && (source === 'combined' || source === 'documents') && <label><input type="checkbox" checked={withCarrier}
          onChange={event => changeParam('carrier', event.currentTarget.checked ? 'nova-poshta' : '')} /> Врахувати реєстр Нової пошти</label>}
        {(data?.shipmentLinks?.senderRegisterConfigured === false || carrier?.status === 'not_configured') && (source === 'combined' || source === 'documents') &&
          <p role="status">Очікуємо ключ кабінету відправника Нової пошти. На карті показано дані обліку.</p>}
        {carrier && carrier.status !== 'not_configured' && (source === 'documents' || source === 'combined') && <p role="status">{carrier.status === 'complete'
          ? `ЕН у реєстрі: ${formatValue(carrier.documents)}. Збігів за ТТН: ${carrier.ttn}, за номером замовлення: ${carrier.number}. Додаткових покупок на карті доставки або адреси покупця: ${formatValue(regionCode ? carrier.addedByRegion[regionCode] ?? 0 : Object.values(carrier.addedByRegion).reduce((a,b) => a+b, 0))}.`
          : carrier.status === 'rate_limited' ? `Нова пошта обмежила частоту запитів. Прочитано місяців: ${carrier.months}. На карті показано дані обліку.`
            : `Повного реєстру Нової пошти за ${year} рік отримати не вдалося. Показано дані обліку.`}</p>}
        {geography && <details className="market-method"><summary>Як визначено адресу</summary><p>{descriptions[source]}</p>
          {data?.shipmentLinks && (source === 'combined' || source === 'documents') && <p>
            Покупок, нанесених на карту за відправленнями · {formatValue(regionCode && paths[regionCode] ? data.shipmentLinks.mappedByRegion[regionCode] ?? 0 : data.shipmentLinks.mapped)}.
            За рік по Україні пов’язано за ТТН · {formatValue(data.shipmentLinks.ttn)}, за номером замовлення · {formatValue(data.shipmentLinks.number)},
            за ідентифікатором · {formatValue(data.shipmentLinks.ref)}.
            {data.shipmentLinks.ambiguous > 0 && <> Неоднозначних збігів · {formatValue(data.shipmentLinks.ambiguous)}.</>}
          </p>}
        </details>}
      </div>
    </section>
    <section className="pa-card" aria-labelledby="market-partners-title">
      <header className="market-header">
        <h2 id="market-partners-title"><MetricLabel icon={IconUsers}>Покупки контрагентів</MetricLabel></h2>
        <TextInput
          size="sm"
          radius="xl"
          aria-label="Пошук контрагента"
          placeholder="Знайти контрагента…"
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
      </header>
      <div className="market-body">
        {failed ? <p>Рейтинг контрагентів недоступний.</p>
          : !data ? <div role="status" className="market-status"><Loader size={16} />Завантажуємо покупки…</div>
          : <>
            <ul className="market-stats" aria-label="Підсумки покупок контрагентів">
              <MetricTile icon={IconFileInvoice} label="Контрагентів із документами"><strong>{formatValue(data.partnerCount)}</strong></MetricTile>
              <MetricTile icon={IconReceipt2} label="Покупок без контрагента"><strong>{formatValue(data.unlinked.count)}</strong></MetricTile>
              <MetricTile icon={IconWallet} label="Їхній чистий оборот"><strong>{money.format(data.unlinked.amount)} ₴</strong></MetricTile>
            </ul>
            {data.excluded > 0 && <p>Документи з непідтвердженою сумою, валютою або статусом · {formatValue(data.excluded)}.</p>}
            {sortedPartners.length > 0 ? <div className="ba-table" aria-busy={query.isFetching || undefined}><table aria-label="Рейтинг контрагентів за чистим оборотом"><thead><tr>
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
              <tbody>{sortedPartners.map(p => <tr key={p.id}><th scope="row"><Link to={'/finance/partners/' + p.id} state={{ documentBackground: location, marketSearch: params.toString() }}>{p.name}</Link></th>
                <td>{formatValue(p.count)}</td><td>{formatValue(p.returns)}</td><td>{money.format(p.amount)}</td><td>{p.lastPurchase ?? '—'}</td></tr>)}</tbody>
            </table></div> : <p role="status">{search ? 'За цим пошуком контрагентів не знайдено.' : 'За цей рік немає покупок із прив’язкою до контрагента.'}</p>}
            {data.matches > 25 && <nav className="market-pages" aria-label="Сторінки контрагентів">
              <Button size="xs" variant="default" disabled={page <= 1} onClick={() => changeParam('partnerPage', String(page - 1))}>Назад</Button>
              <span>{page} / {Math.ceil(data.matches / 25)}</span>
              <Button size="xs" variant="default" disabled={page * 25 >= data.matches} onClick={() => changeParam('partnerPage', String(page + 1))}>Далі</Button>
            </nav>}
          </>}
      </div>
    </section>
  </div>
}
