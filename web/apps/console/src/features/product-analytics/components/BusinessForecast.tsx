import { useState } from 'react'
import { Button } from '@mantine/core'
import { kyivDay } from '@/shared/lib/kyivTime'
import { formatUnitLabel } from '@/shared/lib/salesFormat'
import { AppDateInput } from '@/shared/ui/AppDateInput'
import { writeBusiness, type Series } from '../api/businessAnalytics'
import { dateLabel } from '../lib/format'
import { AnalyticsChart } from './AnalyticsChart'

export const formatValue = (n: number | null | undefined) =>
  n == null ? '—' : n.toLocaleString('uk-UA', { maximumFractionDigits: 2 })
const weeklyModelNames: Record<string, string> = {
  ridge: 'Поточний темп із урахуванням торішнього сезону',
  mean4: 'Середній попит за 4 тижні',
  ridgeRecent: 'Останній тиждень і середній попит за 4 тижні',
  mean8: 'Середній попит за 8 тижнів',
  season52: 'Ті самі тижні торік',
  intermittent: 'Періодичний попит (рідкісні продажі)',
  seasonScaled: 'Торішні тижні з поправкою на зміну продажів',
}
const shift = (s: string, days: number) =>
  new Date(Date.parse(s + 'T12:00:00Z') + days * 86400000).toISOString().slice(0, 10)
const shortDay = (iso: string) => `${iso.slice(8, 10)}.${iso.slice(5, 7)}`

type PolicyEditorProps = { saved: () => void; onDirty: (dirty: boolean) => void; onBusy: (busy: boolean) => void }

function PolicyForm({ row, saved, onDirty, onBusy }: { row: Series } & PolicyEditorProps) {
  const policy = row.policy
  const [deliveries, setDeliveries] = useState<{ day: string; qty: string }[]>(() =>
    (policy?.deliveries ?? []).map((d) => ({ day: d.day, qty: String(d.qty) })),
  )
  const [message, setMessage] = useState('')
  const [busy, setBusy] = useState(false)
  return (
    <form
      className="ba-policy"
      onChange={() => onDirty(true)}
      onSubmit={async (e) => {
        e.preventDefault()
        const parsedDeliveries = deliveries.map((d) => ({
          day: d.day,
          qty: Number(d.qty.trim().replace(',', '.')),
        }))
        if (parsedDeliveries.some((d) => !Number.isFinite(d.qty) || d.qty <= 0)) {
          setMessage('Вкажіть кількість більше нуля для кожного надходження')
          return
        }
        const fields = new FormData(e.currentTarget)
        setBusy(true)
        onBusy(true)
        try {
          await writeBusiness('policy', {
            product: row.product,
            org: row.org,
            store: row.store,
            unit: row.unit,
            revision: policy?.revision ?? 0,
            lead: Number(fields.get('lead')),
            review: Number(fields.get('review')),
            safety: Number(fields.get('safety')),
            confirmed: kyivDay(new Date()),
            deliveries: parsedDeliveries,
          })
          setMessage('Налаштування збережено')
          onDirty(false)
          saved()
        } catch (err) {
          setMessage(err instanceof Error ? err.message : 'Помилка збереження')
        } finally {
          setBusy(false)
          onBusy(false)
        }
      }}
    >
      <div className="ba-controls">
        {(
          [
            ['lead', 'Строк поставки, днів'],
            ['review', 'Періодичність закупівель, днів'],
            ['safety', 'Страховий запас, днів'],
          ] as const
        ).map(([field, label]) => (
          <label key={field}>
            {label}
            <input
              type="number"
              name={field}
              defaultValue={policy?.[field]}
              required
              min={field === 'review' ? 1 : 0}
              max={365}
            />
          </label>
        ))}
      </div>
      <strong>Підтверджені надходження</strong>
      {deliveries.map((d, i) => (
        <div className="ba-controls" key={i}>
          <AppDateInput
            label="Дата"
            size="sm"
            required
            clearable={false}
            min={kyivDay(new Date())}
            value={d.day}
            onChange={(value) => {
              onDirty(true)
              setDeliveries(deliveries.map((x, j) => (j === i ? { ...x, day: value } : x)))
            }}
          />
          <label>
            Кількість
            <input
              required
              type="number"
              step="any"
              min="0.001"
              value={d.qty}
              onChange={(e) =>
                setDeliveries(deliveries.map((x, j) => (j === i ? { ...x, qty: e.target.value } : x)))
              }
            />
          </label>
          <Button type="button" variant="subtle" onClick={() => { onDirty(true); setDeliveries(deliveries.filter((_, j) => j !== i)) }}>
            Прибрати
          </Button>
        </div>
      ))}
      <Button
        type="button"
        variant="default"
        onClick={() => { onDirty(true); setDeliveries([...deliveries, { day: kyivDay(new Date()), qty: '' }]) }}
      >
        Додати надходження
      </Button>
      <label>
        <input type="checkbox" required /> Перевірено всі надходження на сьогодні ({deliveries.length})
      </label>
      <Button type="submit" loading={busy}>
        Зберегти умови закупівлі
      </Button>
      <span role="status">{message}</span>
    </form>
  )
}

export function ForecastDetail({
  row,
  start,
  edit,
  saved,
  onDirty,
  onBusy,
}: {
  row: Series
  start: string
  edit: boolean
} & PolicyEditorProps) {
  const unit = formatUnitLabel(row.unit, 'од.')
  const formatQty = (value: number) => `${formatValue(value)} ${unit}`
  const points = [
    ...row.history.map((value, i) => {
      const day = shift(start, 7 * (i - row.history.length))
      return {
        label: 'Факт · ' + dateLabel(day),
        axisLabel: shortDay(day),
        value,
      }
    }),
    ...row.weeks.map((w, i) => {
      const day = shift(start, 7 * i)
      return {
        label: 'Прогноз · ' + dateLabel(day),
        axisLabel: shortDay(day),
        ...w,
      }
    }),
  ]
  return (
    <section className="ba-detail">
      {row.reason ? <p>{row.reason}</p> : (
        <dl className="ba-model-facts">
          <div><dt>Спосіб розрахунку</dt><dd>{weeklyModelNames[row.model ?? ''] ?? (row.model ? 'Статистичний розрахунок' : '—')}</dd></div>
          <div><dt>Перевірено періодів</dt><dd>{formatValue(row.folds)}{row.seasonFolds ? ` і ще ${row.seasonFolds} у ті самі тижні минулих років` : ''}</dd></div>
          {row.wape != null && <div><dt>Середня похибка</dt><dd>{formatValue(row.wape * 100)}%</dd></div>}
          {row.bias != null && <div><dt title="Середнє зміщення прогнозу відносно факту: «+» означає завищення, «−» — заниження">Відхилення прогнозу</dt><dd>{formatValue(row.bias * 100)}%</dd></div>}
        </dl>
      )}
      {!row.reason && !!row.staleWeeks && <p>Останні {row.staleWeeks} тиж. товару не було на складі або бракує даних. Прогноз спирається на продажі до цієї перерви.</p>}
      {row.baselineWape != null && <p>Похибка базового розрахунку (за середніми продажами) на тій самій перевірці: {formatValue(row.baselineWape * 100)}%</p>}
      {row.wape != null && row.wape >= 1 && <p>На останній перевірці похибка перевищила обсяг фактичних продажів — прогноз для цієї позиції має низьку точність.</p>}
      <AnalyticsChart
        label={`Тижневий попит (${unit}) · прогноз із ${dateLabel(start)}`}
        points={points}
        format={formatQty}
        variant="forecast"
      />
      {row.weeks.length > 0 && <p className="ba-interval-note">Світла область показує можливий діапазон відхилень на основі минулих продажів.</p>}
      {row.purchase && (
        <p>
          {[
            row.purchase.reason ?? `До закупівлі: ${formatValue(row.purchase.order)} ${unit}`,
            row.purchase.available != null && `Вільний залишок: ${formatValue(row.purchase.available)} ${unit}`,
            row.purchase.incoming != null && `Очікується поставка: ${formatValue(row.purchase.incoming)} ${unit}`,
            row.purchase.stockout && `Орієнтовно закінчиться: ${dateLabel(row.purchase.stockout)}`,
          ].filter(Boolean).join(' · ')}
        </p>
      )}
      {edit && row.kind === 'sku' && row.store !== 'unknown' && (
        <details>
          <summary>Умови закупівлі та надходження</summary>
          <PolicyForm key={row.policy?.revision ?? 0} row={row} saved={saved} onDirty={onDirty} onBusy={onBusy} />
        </details>
      )}
    </section>
  )
}
