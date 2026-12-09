import { Button, SegmentedControl } from '@mantine/core'
import { IconArrowDown, IconArrowsSort, IconArrowUp, IconCalendarStats, IconChartDots, IconChartLine, IconChevronRight, IconPackages, IconWaveSine } from '@tabler/icons-react'
import { useMemo, useState } from 'react'
import { compareSortableValues, ukCompare } from '@polivalko/shared/lib/searchEngine'
import { cleanProductName } from '@/shared/lib/cleanProductName'
import { formatUnitLabel } from '@/shared/lib/salesFormat'
import { AppEditorModal } from '@/shared/ui/AppEditorModal'
import { MetricLabel } from '@/shared/ui/MetricCard'
import type { Projection, Series } from '../api/businessAnalytics'
import { dateLabel } from '../lib/format'
import { ForecastDetail, formatValue } from './BusinessForecast'

type Props = {
  forecast: Projection
  kind: string
  loading: boolean
  error: boolean
  edit: boolean
  reload: () => void
  update: (changes: Record<string, string>) => void
}

const keyOf = (row: Series) => JSON.stringify([row.kind, row.org, row.store, row.category, row.product, row.unit])
const horizons = [{ value: 'sku', label: 'Товари · 4 тижні' }, { value: 'category', label: 'Категорії · 13 тижнів' }]

type DemandSortKey = 'name' | 'forecast' | 'order' | 'reason'

export function DemandForecastReport({ forecast, kind, loading, error, edit, reload, update }: Props) {
  const [picked, setPicked] = useState<Series | null>(null)
  const [opened, setOpened] = useState(false)
  const [dirty, setDirty] = useState(false)
  const [busy, setBusy] = useState(false)
  const [sort, setSort] = useState<{ key: DemandSortKey; dir: 'asc' | 'desc' } | null>(null)
  const current = picked && forecast.rows.find((row) => keyOf(row) === keyOf(picked))
  const selected = current ?? picked
  // Saving terms re-sorts the list, and the row can leave this page. The copy taken at the click
  // is then out of date: its purchase line is the old one and its revision would fail the next save.
  const moved = !!picked && !current && !loading
  const { coverage, total, page } = forecast
  const pageSize = forecast.pageSize && forecast.pageSize > 0 ? forecast.pageSize : 40
  const pages = Math.max(1, Math.ceil(total / pageSize))
  const orgs = new Map(forecast.options.org.map((o) => [o.value, o.label]))
  const stores = new Map(forecast.options.store.map((o) => [o.value, o.label]))

  const sortedRows = useMemo(() => {
    if (!sort) return forecast.rows
    const factor = sort.dir === 'desc' ? -1 : 1
    const getVal = (row: Series): string | number | null | undefined => {
      switch (sort.key) {
        case 'name':
          return cleanProductName(row.name)
        case 'forecast':
          return row.weeks.length ? row.weeks.reduce((sum, week) => sum + week.value, 0) : null
        case 'order':
          return row.purchase?.order ?? null
        case 'reason':
          return row.reason ?? row.purchase?.reason ?? 'Розраховано'
      }
    }
    return [...forecast.rows].sort((a, b) => {
      const av = getVal(a)
      const bv = getVal(b)
      const aEmpty = av === null || av === undefined || av === ''
      const bEmpty = bv === null || bv === undefined || bv === ''
      if (aEmpty && bEmpty) return ukCompare(a.name, b.name)
      if (aEmpty) return 1
      if (bEmpty) return -1
      return compareSortableValues(av, bv) * factor || ukCompare(a.name, b.name)
    })
  }, [forecast.rows, sort])

  function toggleSort(key: DemandSortKey, defaultDir: 'asc' | 'desc') {
    setSort((prev) =>
      prev?.key === key
        ? { key, dir: prev.dir === 'asc' ? 'desc' : 'asc' }
        : { key, dir: defaultDir },
    )
  }

  function renderSortHeader(key: DemandSortKey, label: string, defaultDir: 'asc' | 'desc') {
    const active = sort?.key === key
    const Icon = active ? (sort.dir === 'asc' ? IconArrowUp : IconArrowDown) : IconArrowsSort
    return (
      <th scope="col" aria-sort={active ? (sort.dir === 'asc' ? 'ascending' : 'descending') : 'none'}>
        <button type="button" className="ba-sort-btn" onClick={() => toggleSort(key, defaultDir)}>
          <span>{label}</span>
          <Icon size={13} stroke={1.8} aria-hidden="true" style={{ opacity: active ? 1 : 0.45 }} />
        </button>
      </th>
    )
  }

  function show(row: Series) {
    setPicked(row)
    setDirty(false)
    setOpened(true)
  }

  return (
    <div className="ba-demand" aria-busy={loading}>
      {error ? <div role="alert" className="pa-card ba-load-error">Не вдалося оновити прогноз. <Button variant="default" onClick={reload}>Повторити</Button></div> : <>
        {coverage && !loading && (
          <div className="ba-overview-metrics ba-demand-metrics">
            <div className="pa-card"><MetricLabel icon={IconChartDots}>Позицій із прогнозом</MetricLabel><strong>{formatValue(coverage.ready)} <small>з {formatValue(total)}</small></strong></div>
            <div className="pa-card"><MetricLabel icon={IconChartLine}>Сезонний і трендовий прогноз</MetricLabel><strong>{formatValue(coverage.regression)}</strong></div>
            <div className="pa-card"><MetricLabel icon={IconWaveSine}>Періодичний попит</MetricLabel><strong>{formatValue(coverage.intermittent)}</strong></div>
          </div>
        )}
        <section className="pa-card ba-demand-list">
          <header className="pa-card-header">
            <div><h2><MetricLabel icon={IconCalendarStats}>Попит і потреба в закупівлі</MetricLabel></h2><p>Продажі враховано до <time dateTime={forecast.asOf}>{dateLabel(forecast.asOf)}</time></p></div>
            <SegmentedControl aria-label="Горизонт прогнозу" value={kind} onChange={(value) => update({ kind: value, product: '' })} data={horizons} />
          </header>
          {loading ? <p role="status">Оновлюємо прогноз…</p> : forecast.rows.length > 0 ? (
            <div className="ba-table ba-demand-table" role="region" aria-label="Таблиця прогнозу попиту" tabIndex={0}>
              <table>
                <thead><tr>
                  {renderSortHeader('name', kind === 'category' ? 'Категорія' : 'Товар', 'asc')}
                  <th scope="col">Організація та склад</th>
                  <th scope="col">Одиниця</th>
                  {renderSortHeader('forecast', kind === 'category' ? 'Прогноз (13 тиж.)' : 'Прогноз (4 тиж.)', 'desc')}
                  {renderSortHeader('order', 'До закупівлі', 'desc')}
                  {renderSortHeader('reason', 'Статус розрахунку', 'asc')}
                </tr></thead>
                <tbody>{sortedRows.map((row) => (
                  <tr key={keyOf(row)}>
                    <th scope="row"><button type="button" aria-haspopup="dialog" onClick={() => show(row)}>{cleanProductName(row.name)}<IconChevronRight size={14} aria-hidden="true" /></button></th>
                    <td>{orgs.get(row.org) ?? row.org}<small>{stores.get(row.store) ?? row.store}</small></td>
                    <td>{formatUnitLabel(row.unit, 'од. товару')}</td>
                    <td>{formatValue(row.weeks.length ? row.weeks.reduce((sum, week) => sum + week.value, 0) : null)}</td>
                    <td>{formatValue(row.purchase?.order)}</td>
                    <td>{row.reason ?? row.purchase?.reason ?? 'Розраховано'}</td>
                  </tr>
                ))}</tbody>
              </table>
            </div>
          ) : <p>Немає позицій для прогнозу за цими фільтрами.</p>}
          {(pages > 1 || page > 1) && !loading && <nav className="ba-demand-pager" aria-label="Сторінки прогнозу">
            <Button variant="default" disabled={page <= 1} onClick={() => update({ page: String(page - 1) })}>Назад</Button>
            <span>{formatValue(page)} / {formatValue(pages)}</span>
            <Button variant="default" disabled={page >= pages} onClick={() => update({ page: String(page + 1) })}>Далі</Button>
          </nav>}
        </section>
      </>}
      <AppEditorModal
        opened={opened && !error} onClose={() => { if (!busy) setOpened(false) }}
        onExitTransitionEnd={() => setPicked(null)} dirty={dirty && !busy} withCloseButton={!busy}
        closeOnEscape={!busy} closeOnClickOutside={!busy} size="standard" className="ba-demand-modal"
        title={<MetricLabel icon={IconPackages}>{selected ? cleanProductName(selected.name) : 'Прогноз попиту'}</MetricLabel>}
      >
        {selected && <div className="ba-demand-detail">
          <p className="ba-demand-context">{[orgs.get(selected.org) ?? selected.org, stores.get(selected.store) ?? selected.store, formatUnitLabel(selected.unit, 'од. товару')].join(' · ')}</p>
          {moved && <p role="status">Список оновився, і ця позиція перейшла на іншу сторінку. Закрийте вікно та відкрийте її знову, щоб побачити актуальний розрахунок.</p>}
          <ForecastDetail key={keyOf(selected)} row={selected} start={forecast.start} edit={edit && !moved} saved={reload} onDirty={setDirty} onBusy={setBusy} />
          {selected.kind === 'sku' && selected.reason && <Button variant="default" disabled={busy || dirty} onClick={() => {
            setOpened(false)
            update({ kind: 'category', category: selected.category, org: selected.org, store: selected.store, product: '', search: '' })
          }}>Переглянути прогноз категорії на цьому складі</Button>}
        </div>}
      </AppEditorModal>
    </div>
  )
}
