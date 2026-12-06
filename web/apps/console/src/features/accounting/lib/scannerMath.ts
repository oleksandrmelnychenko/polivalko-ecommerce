export type PriceDeltaInfo = {
  pct: number
  label: string
  tone: 'increase' | 'decrease' | 'danger' | 'ok'
  tooltip: string
}

export function incrementLineQuantity(current: string): string {
  const parsed = Number(current.trim().replace(',', '.'))
  const base = Number.isFinite(parsed) && parsed >= 0 ? parsed : 0
  const next = Math.round((base + 1) * 1000) / 1000
  return String(Math.min(next, 1_000_000))
}

export function formatPriceInput(value: number | null | undefined): string {
  if (value == null || !Number.isFinite(value) || value <= 0) return ''
  return String(Math.round(value * 100) / 100)
}

function formatUah(value: number): string {
  return value.toLocaleString('uk-UA', { minimumFractionDigits: 2, maximumFractionDigits: 2 })
}

export function computePriceDelta(
  enteredPriceStr: string,
  lastPurchasePrice: number | null | undefined,
  retailPrice: number | null | undefined,
): PriceDeltaInfo | null {
  if (lastPurchasePrice == null || !Number.isFinite(lastPurchasePrice) || lastPurchasePrice <= 0) return null
  const trimmed = enteredPriceStr.trim()
  if (!trimmed) return null
  const entered = Number(trimmed.replace(',', '.'))
  if (!Number.isFinite(entered) || entered <= 0) return null

  const pct = ((entered - lastPurchasePrice) / lastPurchasePrice) * 100
  if (Math.abs(pct) <= 1) return null

  const absPct = Math.abs(pct)
  const formattedPct = absPct < 10 ? absPct.toFixed(1).replace(/\.0$/, '') : String(Math.round(absPct))
  const label = `${pct > 0 ? '+' : '−'}${formattedPct}%`
  const tone: 'increase' | 'decrease' = pct > 0 ? 'increase' : 'decrease'

  let tooltip = `Попередня закупівля: ${formatUah(lastPurchasePrice)} грн`
  if (retailPrice != null && Number.isFinite(retailPrice) && retailPrice > 0) {
    const marginPct = ((retailPrice - entered) / retailPrice) * 100
    tooltip += ` · Роздріб: ${formatUah(retailPrice)} грн · Маржа: ${marginPct.toFixed(1)}%`
  }

  return { pct, label, tone, tooltip }
}

export function computeSaleMargin(
  enteredPriceStr: string,
  lastPurchasePrice: number | null | undefined,
  retailPrice: number | null | undefined,
): PriceDeltaInfo | null {
  const trimmed = enteredPriceStr.trim()
  if (!trimmed) return null
  const entered = Number(trimmed.replace(',', '.'))
  if (!Number.isFinite(entered) || entered < 0) return null

  if (entered === 0) {
    return {
      pct: -100,
      label: '0,00 грн',
      tone: 'danger',
      tooltip: 'Ціна продажу дорівнює нулю. Перевірте рядок перед проведенням.',
    }
  }

  if (lastPurchasePrice == null || !Number.isFinite(lastPurchasePrice) || lastPurchasePrice <= 0) return null

  const profit = entered - lastPurchasePrice
  const marginPct = (profit / entered) * 100
  const markupPct = (profit / lastPurchasePrice) * 100

  if (profit < 0) {
    const absMarkup = Math.abs(markupPct)
    const formattedPct = absMarkup < 10 ? absMarkup.toFixed(1).replace(/\.0$/, '') : String(Math.round(absMarkup))
    let tooltip = `Нижче останньої закупівлі (${formatUah(lastPurchasePrice)} грн). Збиток: ${formatUah(Math.abs(profit))} грн/од.`
    if (retailPrice != null && Number.isFinite(retailPrice) && retailPrice > 0) {
      tooltip += ` · Роздріб: ${formatUah(retailPrice)} грн`
    }
    return {
      pct: markupPct,
      label: `−${formattedPct}% від закуп.`,
      tone: 'danger',
      tooltip,
    }
  }

  const formattedMargin = marginPct < 10 ? marginPct.toFixed(1).replace(/\.0$/, '') : String(Math.round(marginPct))
  let tooltip = `Остання закупівля: ${formatUah(lastPurchasePrice)} грн · Прибуток: +${formatUah(profit)} грн/од. (націнка ${markupPct.toFixed(1)}%)`
  if (retailPrice != null && Number.isFinite(retailPrice) && retailPrice > 0) {
    tooltip += ` · Роздріб: ${formatUah(retailPrice)} грн`
  }
  return {
    pct: marginPct,
    label: `Маржа ${formattedMargin}%`,
    tone: marginPct < 5 ? 'increase' : 'ok',
    tooltip,
  }
}
