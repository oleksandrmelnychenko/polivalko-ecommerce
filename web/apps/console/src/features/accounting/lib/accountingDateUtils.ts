const ISO_DATE_RE = /^\d{4}-\d{2}-\d{2}$/

export function normalizeDateRange(from: string | null | undefined, to: string | null | undefined): { from: string; to: string } {
  const f = (from ?? '').trim()
  const t = (to ?? '').trim()
  if (ISO_DATE_RE.test(f) && ISO_DATE_RE.test(t) && f > t) {
    return { from: t, to: f }
  }
  return { from: f, to: t }
}

export function applyDateRangeChange(
  currentFrom: string | null | undefined,
  currentTo: string | null | undefined,
  field: 'from' | 'to',
  nextValue: string | null | undefined,
): { from: string; to: string } {
  const curFrom = (currentFrom ?? '').trim()
  const curTo = (currentTo ?? '').trim()
  const next = (nextValue ?? '').trim()

  if (field === 'from') {
    if (ISO_DATE_RE.test(next) && ISO_DATE_RE.test(curTo) && next > curTo) {
      return { from: next, to: next }
    }
    return { from: next, to: curTo }
  }

  if (ISO_DATE_RE.test(next) && ISO_DATE_RE.test(curFrom) && next < curFrom) {
    return { from: next, to: next }
  }
  return { from: curFrom, to: next }
}

export function utcMonthLastDay(year: number, monthIndex0: number): number {
  return new Date(Date.UTC(year, monthIndex0 + 1, 0)).getUTCDate()
}

export function utcMonthRange(year: number, monthIndex0: number): { from: string; to: string } {
  const mm = String(monthIndex0 + 1).padStart(2, '0')
  const lastDay = utcMonthLastDay(year, monthIndex0)
  return {
    from: `${year}-${mm}-01`,
    to: `${year}-${mm}-${String(lastDay).padStart(2, '0')}`,
  }
}

export function utcQuarterRange(year: number, month1To12: number): { from: string; to: string } {
  const qStart = Math.floor((month1To12 - 1) / 3) * 3
  const qEnd = qStart + 2
  const lastDay = utcMonthLastDay(year, qEnd)
  return {
    from: `${year}-${String(qStart + 1).padStart(2, '0')}-01`,
    to: `${year}-${String(qEnd + 1).padStart(2, '0')}-${String(lastDay).padStart(2, '0')}`,
  }
}

export function parseDecimalValue(value: string | number | null | undefined): number | null {
  if (value === null || value === undefined) return null
  if (typeof value === 'number') return Number.isFinite(value) ? value : null
  const clean = value.replace(/\s+/g, '').replace(',', '.').trim()
  if (!clean) return null
  const parsed = Number(clean)
  return Number.isFinite(parsed) ? parsed : null
}
