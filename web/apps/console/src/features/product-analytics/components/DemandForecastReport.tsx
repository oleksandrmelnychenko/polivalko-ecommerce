import { ProductMeta } from '@/shared/ui/ProductCode'
import { Button, SegmentedControl } from '@mantine/core'
import { IconArrowDown, IconArrowsSort, IconArrowUp, IconCalendarStats, IconChartDots, IconChartLine, IconChevronRight, IconPackages, IconWaveSine } from '@tabler/icons-react'
import { useState } from 'react'
import { cleanProductName } from '@/shared/lib/cleanProductName'
import { formatUnitLabel } from '@/shared/lib/salesFormat'
import { AppEditorModal } from '@/shared/ui/AppEditorModal'
import { MetricLabel } from '@/shared/ui/MetricCard'
import type { Projection, Series } from '../api/businessAnalytics'
import { ForecastDetail, formatValue } from './BusinessForecast'

type Props = {
  forecast: Projection
  kind: string
  sort: string
  hasSearch: boolean
  loading: boolean
  error: boolean
  edit: boolean
  reload: () => void
  update: (changes: Record<string, string>) => void
}

const keyOf = (row: Series) => JSON.stringify([row.kind, row.org, row.store, row.category, row.product, row.unit])
const horizons = [{ value: 'sku', label: 'Товари · 4 тижні' }, { value: 'category', label: 'Категорії · 13 тижнів' }]

type DemandSortColumn = 'name' | 'forecast' | 'order'

export function DemandForecastReport({ forecast, kind, sort, hasSearch, loading, error, edit, reload, update }: Props) {
  const [picked, setPicked] = useState<Series | null>(null)
  const [opened, setOpened] = useState(false)
  const [dirty, setDirty] = useState(false)
  const [busy, setBusy] = useState(false)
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
  const effectiveSort = sort || (hasSearch ? 'relevance' : kind === 'sku' ? 'order_desc' : '')

  function toggleSort(column: DemandSortColumn) {
    if (column === 'name') {
      update({ sort: effectiveSort === 'name_asc' ? 'name_desc' : 'name_asc' })
    } else if (column === 'forecast') {
      update({ sort: effectiveSort === 'forecast_desc' ? '' : 'forecast_desc' })
    } else if (column === 'order') {
      update({ sort: effectiveSort === 'order_desc' && hasSearch ? '' : 'order_desc' })
    }
  }

  function renderSortHeader(column: DemandSortColumn, label: string) {
    const dir: 'asc' | 'desc' | null =
      column === 'name'
        ? effectiveSort === 'name_asc'
          ? 'asc'
          : effectiveSort === 'name_desc'
            ? 'desc'
            : null
        : column === 'forecast'
          ? effectiveSort === 'forecast_desc'
            ? 'desc'
            : null
          : effectiveSort === 'order_desc'
            ? 'desc'
            : null
    const Icon = dir === 'asc' ? IconArrowUp : dir === 'desc' ? IconArrowDown : IconArrowsSort
    return (
      <th scope="col" aria-sort={dir === 'asc' ? 'ascending' : dir === 'desc' ? 'descending' : 'none'}>
        <button type="button" className="ba-sort-btn" onClick={() => toggleSort(column)}>
          <span>{label}</span>
          <Icon size={13} stroke={1.8} aria-hidden="true" style={{ opacity: dir ? 1 : 0.45 }} />
        </button>
      </th>
    )
  }

  function show(row: Series) {
    setPicked(row)
    setDirty(false)
    setOpened(true)
  }

  const showPager = (pages > 1 || page > 1) && !loading

  return (
    <div className="ba-demand" aria-busy={loading}>
      {error ? <div role="alert" className="pa-card ba-load-error">Не вдалося оновити прогноз. <Button variant="default" onClick={reload}>Повторити</Button></div> : <>
        {coverage && !loading && (
          <div className="ba-overview-metrics ba-demand-metrics">
            <div className="pa-card"><MetricLabel icon={IconChartDots}>Позицій із прогнозом</MetricLabel><strong>{formatValue(coverage.ready)} <small>з {formatValue(total)}</small></strong></div>
            <div className="pa-card"><MetricLabel icon={IconChartLine}>Прогноз із урахуванням сезонності й динаміки</MetricLabel><strong>{formatValue(coverage.regression)}</strong></div>
            <div className="pa-card"><MetricLabel icon={IconWaveSine}>Періодичний попит</MetricLabel><strong>{formatValue(coverage.intermittent)}</strong></div>
          </div>
        )}
        <section className="pa-card ba-demand-list">
          <header className="pa-card-header">
            <div><h2><MetricLabel icon={IconCalendarStats}>Попит і потреба в закупівлі</MetricLabel></h2></div>
            <div className="ba-demand-header-actions">
              <SegmentedControl
                aria-label="Період прогнозу"
                value={kind}
                onChange={(value) =>
                  update({
                    kind: value,
                    product: '',
                    ...(value === 'category' && sort === 'order_desc' ? { sort: '' } : {}),
                  })
                }
                data={horizons}
              />
              {showPager && <nav className="ba-demand-pager ba-demand-pager--top" aria-label="Сторінки прогнозу">
                <Button size="xs" variant="default" disabled={page <= 1} onClick={() => update({ page: String(page - 1) })}>Назад</Button>
                <span>{formatValue(page)} / {formatValue(pages)}</span>
                <Button size="xs" variant="default" disabled={page >= pages} onClick={() => update({ page: String(page + 1) })}>Далі</Button>
              </nav>}
            </div>
          </header>
          {loading ? <p role="status">Оновлюємо прогноз…</p> : forecast.rows.length > 0 ? (
            <div className="ba-table ba-demand-table" role="region" aria-label="Таблиця прогнозу попиту" tabIndex={0}>
              <table>
                <thead><tr>
                  {renderSortHeader('name', kind === 'category' ? 'Категорія' : 'Товар')}
                  <th scope="col">Організація та склад</th>
                  <th scope="col">Одиниця</th>
                  {renderSortHeader('forecast', kind === 'category' ? 'Прогноз (13 тиж.)' : 'Прогноз (4 тиж.)')}
                  {kind === 'sku' ? renderSortHeader('order', 'До закупівлі') : <th scope="col">До закупівлі</th>}
                  <th scope="col">Статус розрахунку</th>
                </tr></thead>
                <tbody>{forecast.rows.map((row) => (
                  <tr
                    key={keyOf(row)}
                    className="app-row-clickable"
                    onClick={(event) => {
                      if (event.target instanceof HTMLElement && event.target.closest('a, button, input')) return
                      show(row)
                    }}
                  >
                    <th scope="row"><button type="button" aria-haspopup="dialog" onClick={() => show(row)}>{cleanProductName(row.name)}<IconChevronRight size={14} aria-hidden="true" /></button>
                      {row.kind === 'sku' && <ProductMeta id={row.product} code={row.code} sku={row.sku} />}
                    </th>
                    <td>{orgs.get(row.org) ?? row.org}<small>{stores.get(row.store) ?? row.store}</small></td>
                    <td>{formatUnitLabel(row.unit, 'од.')}</td>
                    <td className="app-number">{formatValue(row.weeks.length ? row.weeks.reduce((sum, week) => sum + week.value, 0) : null)}</td>
                    <td className="app-number">{formatValue(row.purchase?.order)}</td>
                    <td>{row.reason ?? row.purchase?.reason ?? 'Розраховано'}</td>
                  </tr>
                ))}</tbody>
              </table>
            </div>
          ) : <p>Немає позицій для прогнозу за цими фільтрами.</p>}
          {showPager && <nav className="ba-demand-pager app-table-bottom-pager" aria-label="Сторінки прогнозу">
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
          <p className="ba-demand-context">{[orgs.get(selected.org) ?? selected.org, stores.get(selected.store) ?? selected.store, formatUnitLabel(selected.unit, 'од.')].join(' · ')}</p>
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
