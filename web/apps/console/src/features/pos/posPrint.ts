import { safeHttpUrl } from '@polivalko/shared/lib/safe-url'
import { printHtmlDocument } from '@/shared/lib/barcodes'
import type {
  PosCashOperation,
  PosDebtRepayment,
  PosFiscalReceipt,
  PosGiftCertificate,
  PosReturnLine,
  PosStoreShift,
  PosXReport,
} from './posApi'

export type ThermalWidth = '58mm' | '80mm'

export type ThermalReceiptPayload = {
  isReturn: boolean
  number: string
  day: string
  createdAt: string | null
  organization: string
  organizationTaxId: string | null
  store: string
  partnerTitle?: string | null
  partnerPhone?: string | null
  lines: PosReturnLine[]
  subtotal: number
  discountPercent: number
  discountAmount: number
  total: number
  cashAmount: number
  cardAmount: number
  debtAmount?: number
  giftCertificateCode?: string | null
  giftCertificateAmount?: number
  changeDue?: number
  orderNumber?: string | null
  saleNumber?: string | null
  reason?: string | null
  fiscalReceipt: PosFiscalReceipt | null
}

const posMoneyFormat = new Intl.NumberFormat('uk-UA', {
  minimumFractionDigits: 2,
  maximumFractionDigits: 2,
})

const posQtyFormat = new Intl.NumberFormat('uk-UA', {
  minimumFractionDigits: 0,
  maximumFractionDigits: 3,
})

const posDateTimeFormat = new Intl.DateTimeFormat('uk-UA', {
  timeZone: 'Europe/Kyiv',
  day: '2-digit',
  month: '2-digit',
  year: 'numeric',
  hour: '2-digit',
  minute: '2-digit',
})

export function formatPosMoney(value: number): string {
  return posMoneyFormat.format(value)
}

export function formatPosQty(value: number): string {
  return posQtyFormat.format(value)
}

export function formatPosDateTime(day: string | null | undefined, iso: string | null | undefined): string {
  if (iso) {
    const parsed = new Date(iso)
    if (!Number.isNaN(parsed.getTime())) {
      return posDateTimeFormat.format(parsed)
    }
  }
  if (!day) return '—'
  const parts = day.split('-')
  return parts.length === 3 ? `${parts[2]}.${parts[1]}.${parts[0]}` : day
}

function escapeHtml(text: string): string {
  return text
    .replace(/&/g, '&amp;')
    .replace(/</g, '&lt;')
    .replace(/>/g, '&gt;')
    .replace(/"/g, '&quot;')
    .replace(/'/g, '&#39;')
}

export { safeHttpUrl }

async function makeQrSvg(
  value: string | null | undefined,
  level: 'L' | 'M' = 'M',
): Promise<string> {
  if (!value) return ''
  try {
    const { default: QRCode } = await import('qrcode')
    return await QRCode.toString(value, { type: 'svg', margin: 1, errorCorrectionLevel: level })
  } catch {
    return ''
  }
}

function wrapThermalDocument(title: string, width: ThermalWidth, bodyHtml: string): string {
  const paperWidthMm = width === '58mm' ? 58 : 80
  const contentWidthMm = width === '58mm' ? 52 : 72
  const fontSizePx = width === '58mm' ? 10 : 11.5
  const qrSizeMm = width === '58mm' ? 28 : 34

  return `<!doctype html>
<html lang="uk">
<head>
  <meta charset="utf-8" />
  <title>${escapeHtml(title)}</title>
  <style>
    @page { size: ${paperWidthMm}mm auto; margin: 0; }
    * { box-sizing: border-box; }
    html, body {
      margin: 0; padding: 0; background: #fff; color: #000;
      font-family: 'JetBrains Mono', ui-monospace, SFMono-Regular, Menlo, Consolas, monospace;
      font-size: ${fontSizePx}px; line-height: 1.32;
      -webkit-print-color-adjust: exact; print-color-adjust: exact;
    }
    .receipt { width: ${contentWidthMm}mm; margin: 0 auto; padding: 3mm 1mm 6mm; }
    .center { text-align: center; }
    .bold { font-weight: 700; }
    .muted { color: #333; }
    .small { font-size: ${Math.max(8, fontSizePx - 1.5)}px; word-break: break-all; }
    .title { font-size: ${fontSizePx + 1.5}px; font-weight: 700; margin: 4px 0 2px; letter-spacing: 0.02em; }
    .big-code { font-size: ${fontSizePx + 4}px; font-weight: 700; letter-spacing: 0.08em; margin: 6px 0; }
    .sep { border-top: 1px dashed #000; margin: 5px 0; }
    .item { margin-bottom: 4px; }
    .item-name { word-break: break-word; }
    .item-calc, .row { display: flex; justify-content: space-between; gap: 6px; font-variant-numeric: tabular-nums; }
    .total { display: flex; justify-content: space-between; gap: 6px; font-size: ${fontSizePx + 2.5}px; font-weight: 700; margin: 4px 0; font-variant-numeric: tabular-nums; }
    .qr { width: ${qrSizeMm}mm; height: ${qrSizeMm}mm; margin: 5px auto 3px; }
    .qr svg { width: 100%; height: 100%; display: block; }
    .pre { white-space: pre-wrap; font-size: ${Math.max(8, fontSizePx - 1.5)}px; margin: 4px 0; }
    .footer { margin-top: 6px; text-align: center; font-size: ${Math.max(8.5, fontSizePx - 1)}px; }
  </style>
</head>
<body><div class="receipt">${bodyHtml}</div></body>
</html>`
}

function formatKyivDateParts(day?: string | null, createdAt?: string | null): { ymd: string | null; hm: string | null } {
  let ymd: string | null = null
  let hm: string | null = null
  if (createdAt) {
    const parsed = new Date(createdAt)
    if (!Number.isNaN(parsed.getTime())) {
      const parts = new Intl.DateTimeFormat('en-GB', {
        timeZone: 'Europe/Kyiv',
        year: 'numeric',
        month: '2-digit',
        day: '2-digit',
        hour: '2-digit',
        minute: '2-digit',
        hourCycle: 'h23',
      }).formatToParts(parsed)
      const get = (t: string) => parts.find((p) => p.type === t)?.value ?? ''
      const y = get('year')
      const m = get('month')
      const d = get('day')
      const h = get('hour')
      const min = get('minute')
      if (y && m && d) ymd = `${y}${m}${d}`
      if (h && min) hm = `${h === '24' ? '00' : h}${min}`
    }
  }
  if (!ymd && day) {
    const match = /^(\d{4})-(\d{2})-(\d{2})$/.exec(day.trim())
    if (match) ymd = `${match[1]}${match[2]}${match[3]}`
  }
  return { ymd, hm }
}

function isOfficialDpsCheckUrl(url: string): boolean {
  try {
    const parsed = new URL(url)
    return parsed.protocol === 'https:'
      && parsed.hostname.toLowerCase() === 'cabinet.tax.gov.ua'
      && parsed.pathname.startsWith('/cashregs/check')
  } catch {
    return false
  }
}

export function buildDpsReceiptUrl(
  fiscalReceipt: PosFiscalReceipt | null | undefined,
  meta?: { day?: string | null; createdAt?: string | null; total?: number | null },
): string | null {
  if (!fiscalReceipt || fiscalReceipt.isStub) return null
  const existing = safeHttpUrl(fiscalReceipt.receiptUrl)
  if (existing && isOfficialDpsCheckUrl(existing)) {
    return existing
  }
  const code = fiscalReceipt.fiscalCode?.trim()
  if (!code) return null
  const params = new URLSearchParams()
  params.set('id', code)
  const { ymd, hm } = formatKyivDateParts(meta?.day, meta?.createdAt)
  if (ymd) params.set('date', ymd)
  if (hm) params.set('time', hm)
  if (fiscalReceipt.fiscalNumber?.trim()) params.set('fn', fiscalReceipt.fiscalNumber.trim())
  if (typeof meta?.total === 'number' && Number.isFinite(meta.total) && meta.total > 0) {
    params.set('sm', meta.total.toFixed(2))
  }
  return `https://cabinet.tax.gov.ua/cashregs/check?${params.toString()}`
}

export function buildCheckboxReceiptUrl(fiscalReceipt: PosFiscalReceipt | null | undefined): string | null {
  if (!fiscalReceipt || fiscalReceipt.isStub) return null
  const existing = safeHttpUrl(fiscalReceipt.receiptUrl)
  if (existing && /^https:\/\/check\.checkbox\.ua\//i.test(existing)) {
    return existing
  }
  const pid = fiscalReceipt.providerReceiptId?.trim()
  if (pid && /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(pid)) {
    return `https://check.checkbox.ua/${pid}`
  }
  return null
}

export function resolveFiscalReceiptLinks(
  fiscalReceipt: PosFiscalReceipt | null | undefined,
  meta?: { day?: string | null; createdAt?: string | null; total?: number | null },
): { dpsUrl: string | null; checkboxUrl: string | null; fallbackUrl: string | null } {
  if (!fiscalReceipt || fiscalReceipt.isStub) {
    return { dpsUrl: null, checkboxUrl: null, fallbackUrl: null }
  }
  const dpsUrl = buildDpsReceiptUrl(fiscalReceipt, meta)
  const checkboxUrl = buildCheckboxReceiptUrl(fiscalReceipt)
  const fallbackUrl = safeHttpUrl(fiscalReceipt.receiptUrl)
  return { dpsUrl, checkboxUrl, fallbackUrl }
}

async function renderFiscalBlock(
  fiscalReceipt: PosFiscalReceipt | null,
  meta?: { day?: string | null; createdAt?: string | null; total?: number | null },
  width: ThermalWidth = '80mm',
): Promise<string> {
  if (!fiscalReceipt) return ''
  const { dpsUrl, fallbackUrl } = resolveFiscalReceiptLinks(fiscalReceipt, meta)
  const qrUrl = dpsUrl ?? fallbackUrl
  const qrSvg = qrUrl ? await makeQrSvg(qrUrl, width === '58mm' ? 'L' : 'M') : ''
  return `
    <div class="sep"></div>
    <div class="fiscal">
      <div class="center bold">ФІСКАЛЬНИЙ ЧЕК${fiscalReceipt.isStub ? ' (ТЕСТ)' : ' (ДПС)'}</div>
      ${fiscalReceipt.fiscalNumber ? `<div class="center muted">ФН ПРРО: ${escapeHtml(fiscalReceipt.fiscalNumber)}</div>` : ''}
      <div class="center">Фіскальний код: <strong>${escapeHtml(fiscalReceipt.fiscalCode ?? fiscalReceipt.providerReceiptId)}</strong></div>
      ${qrSvg ? `<div class="qr">${qrSvg}</div>` : ''}
      ${dpsUrl ? `<div class="center muted small">Перевірка ДПС: cabinet.tax.gov.ua/cashregs/check</div>` : qrUrl ? `<div class="center muted small">${escapeHtml(qrUrl)}</div>` : ''}
    </div>`
}

export async function printThermalReceipt(payload: ThermalReceiptPayload, width: ThermalWidth): Promise<void> {
  const title = payload.isReturn
    ? payload.fiscalReceipt ? 'ФІСКАЛЬНИЙ ЧЕК ПОВЕРНЕННЯ' : 'ЧЕК ПОВЕРНЕННЯ'
    : payload.fiscalReceipt ? 'ФІСКАЛЬНИЙ ЧЕК' : payload.debtAmount && payload.debtAmount > 0 ? 'ТОВАРНИЙ ЧЕК (У БОРГ)' : 'ТОВАРНИЙ ЧЕК'

  const linesHtml = payload.lines
    .map(
      (line) => `
      <div class="item">
        <div class="item-name">${escapeHtml(line.name)}</div>
        <div class="item-calc">
          <span>${escapeHtml(formatPosQty(line.quantity))} × ${escapeHtml(formatPosMoney(line.price))}</span>
          <strong>${escapeHtml(formatPosMoney(line.total))} ₴</strong>
        </div>
      </div>`,
    )
    .join('')

  const discountHtml =
    !payload.isReturn && payload.discountPercent > 0 && payload.discountAmount > 0
      ? `
      <div class="row"><span>Сума без знижки</span><span>${escapeHtml(formatPosMoney(payload.subtotal))} ₴</span></div>
      <div class="row"><span>Знижка ${escapeHtml(String(payload.discountPercent))}%</span><span>−${escapeHtml(formatPosMoney(payload.discountAmount))} ₴</span></div>`
      : ''

  const paymentRows: string[] = []
  if (payload.cashAmount > 0) {
    paymentRows.push(`<div class="row"><span>Готівка</span><span>${escapeHtml(formatPosMoney(payload.cashAmount))} ₴</span></div>`)
  }
  if (payload.cardAmount > 0) {
    paymentRows.push(`<div class="row"><span>Картка</span><span>${escapeHtml(formatPosMoney(payload.cardAmount))} ₴</span></div>`)
  }
  if (payload.giftCertificateAmount && payload.giftCertificateAmount > 0) {
    paymentRows.push(
      `<div class="row"><span>Сертифікат${payload.giftCertificateCode ? ` ${escapeHtml(payload.giftCertificateCode)}` : ''}</span><span>${escapeHtml(formatPosMoney(payload.giftCertificateAmount))} ₴</span></div>`,
    )
  }
  if (payload.debtAmount && payload.debtAmount > 0) {
    paymentRows.push(
      `<div class="row bold"><span>${payload.isReturn ? 'У рахунок боргу' : 'У БОРГ'}</span><span>${escapeHtml(formatPosMoney(payload.debtAmount))} ₴</span></div>`,
    )
  }
  if (payload.changeDue && payload.changeDue > 0) {
    paymentRows.push(`<div class="row"><span>Решта</span><span>${escapeHtml(formatPosMoney(payload.changeDue))} ₴</span></div>`)
  }

  const fiscalHtml = await renderFiscalBlock(payload.fiscalReceipt, {
    day: payload.day,
    createdAt: payload.createdAt,
    total: payload.total,
  }, width)

  const body = `
    <div class="center bold">${escapeHtml(payload.organization)}</div>
    ${payload.organizationTaxId ? `<div class="center">Код ЄДРПОУ / РНОКПП: ${escapeHtml(payload.organizationTaxId)}</div>` : ''}
    ${payload.store ? `<div class="center muted">${escapeHtml(payload.store)}</div>` : ''}
    <div class="sep"></div>
    <div class="center title">${escapeHtml(title)}</div>
    <div class="row"><span>Чек №</span><strong>${escapeHtml(payload.number)}</strong></div>
    <div class="row"><span>Дата</span><span>${escapeHtml(formatPosDateTime(payload.day, payload.createdAt))}</span></div>
    ${payload.partnerTitle && payload.partnerTitle !== 'Кінцевий споживач' ? `<div class="row"><span>Клієнт</span><span>${escapeHtml(payload.partnerTitle)}</span></div>` : ''}
    ${payload.partnerPhone ? `<div class="row"><span>Тел.</span><span>${escapeHtml(payload.partnerPhone)}</span></div>` : ''}
    ${payload.orderNumber ? `<div class="row"><span>Самовивіз</span><span>#${escapeHtml(payload.orderNumber)}</span></div>` : ''}
    ${payload.saleNumber ? `<div class="row"><span>До чека</span><span>${escapeHtml(payload.saleNumber)}</span></div>` : ''}
    ${payload.reason ? `<div class="small muted">Причина: ${escapeHtml(payload.reason)}</div>` : ''}
    <div class="sep"></div>
    ${linesHtml}
    <div class="sep"></div>
    ${discountHtml}
    <div class="total">
      <span>${payload.isReturn ? 'ДО ПОВЕРНЕННЯ' : 'ДО СПЛАТИ'}</span>
      <span>${escapeHtml(formatPosMoney(payload.total))} ₴</span>
    </div>
    ${paymentRows.join('')}
    ${fiscalHtml}
    <div class="sep"></div>
    <div class="footer">${payload.isReturn ? 'Повернення оформлено' : 'Дякуємо за покупку!'}</div>
  `

  printHtmlDocument(wrapThermalDocument(payload.number, width, body))
}

export async function printDebtRepaymentReceipt(repayment: PosDebtRepayment, width: ThermalWidth): Promise<void> {
  const fiscalHtml = await renderFiscalBlock(repayment.fiscalReceipt, {
    day: repayment.day,
    createdAt: repayment.createdAt,
    total: repayment.totalAmount,
  }, width)
  const allocHtml = repayment.allocations
    .map(
      (a) => `<div class="row"><span>${escapeHtml(a.number)}</span><span>${escapeHtml(formatPosMoney(a.amount))} ₴</span></div>`,
    )
    .join('')

  const body = `
    <div class="center bold">${escapeHtml(repayment.organization)}</div>
    ${repayment.organizationTaxId ? `<div class="center">Код ЄДРПОУ / РНОКПП: ${escapeHtml(repayment.organizationTaxId)}</div>` : ''}
    <div class="sep"></div>
    <div class="center title">${repayment.fiscalReceipt ? 'ФІСКАЛЬНИЙ ЧЕК ОПЛАТИ БОРГУ' : 'КВИТАНЦІЯ ПРО ОПЛАТУ БОРГУ'}</div>
    <div class="row"><span>№</span><strong>${escapeHtml(repayment.number)}</strong></div>
    <div class="row"><span>Дата</span><span>${escapeHtml(formatPosDateTime(repayment.day, repayment.createdAt))}</span></div>
    <div class="row"><span>Клієнт</span><strong>${escapeHtml(repayment.partnerTitle)}</strong></div>
    ${repayment.partnerPhone ? `<div class="row"><span>Тел.</span><span>${escapeHtml(repayment.partnerPhone)}</span></div>` : ''}
    <div class="sep"></div>
    <div class="bold">Оплачено за чеками:</div>
    ${allocHtml}
    <div class="sep"></div>
    <div class="total"><span>СПЛАЧЕНО</span><span>${escapeHtml(formatPosMoney(repayment.totalAmount))} ₴</span></div>
    ${repayment.cashAmount > 0 ? `<div class="row"><span>Готівка</span><span>${escapeHtml(formatPosMoney(repayment.cashAmount))} ₴</span></div>` : ''}
    ${repayment.cardAmount > 0 ? `<div class="row"><span>Картка</span><span>${escapeHtml(formatPosMoney(repayment.cardAmount))} ₴</span></div>` : ''}
    ${repayment.note ? `<div class="small muted">Коментар: ${escapeHtml(repayment.note)}</div>` : ''}
    ${fiscalHtml}
    <div class="sep"></div>
    <div class="footer">Касир: ${escapeHtml(repayment.createdBy)}</div>
  `
  printHtmlDocument(wrapThermalDocument(repayment.number, width, body))
}

// A shift opened within a calendar period resets the drawer, not the sales totals.
export function reportCashAdjustment(report: PosXReport): number {
  if (report.cashMovementOnly) return 0
  const movement = report.netCashReceipts + report.cashInTotal - report.cashOutTotal
  return Math.round((report.expectedCashInDrawer - report.openingCash - movement) * 100) / 100
}

export function printXReportReceipt(
  report: PosXReport,
  width: ThermalWidth,
  closedShift?: PosStoreShift | null,
): void {
  const adjustment = reportCashAdjustment(report)
  const isZ = Boolean(closedShift && closedShift.status === 'closed')
  const title = isZ ? 'ПІДСУМОК ЗАКРИТТЯ ЗМІНИ' : 'ПРОМІЖНИЙ ЗВІТ КАСИ'

  const cashOpsHtml = report.cashOperations.length > 0
    ? `<div class="sep"></div><div class="bold">Операції з готівкою:</div>` +
      report.cashOperations
        .map(
          (op) => `<div class="row"><span>${op.kind === 'cash_in' ? '+ ' : '− '}${escapeHtml(op.reason)}</span><span>${escapeHtml(formatPosMoney(op.amount))} ₴</span></div>`,
        )
        .join('')
    : ''

  const closeSection = isZ && closedShift
    ? `
      <div class="sep"></div>
      <div class="row"><span>Мало бути в касі</span><strong>${escapeHtml(formatPosMoney(closedShift.expectedClosingCash ?? report.expectedCashInDrawer))} ₴</strong></div>
      <div class="row"><span>Перераховано в касі</span><strong>${closedShift.closingCash == null ? '—' : escapeHtml(formatPosMoney(closedShift.closingCash)) + ' ₴'}</strong></div>
      <div class="row bold"><span>Різниця</span><span>${closedShift.cashDifference == null ? '—' : (closedShift.cashDifference > 0 ? '+' : '') + escapeHtml(formatPosMoney(closedShift.cashDifference)) + ' ₴'}</span></div>
      ${closedShift.closingNote ? `<div class="small muted">Примітка: ${escapeHtml(closedShift.closingNote)}</div>` : ''}`
    : ''

  const checkboxBlock = report.checkboxReportText
    ? `<div class="sep"></div><div class="center bold">ЗВІТ ФІСКАЛЬНОЇ КАСИ</div><pre class="pre">${escapeHtml(report.checkboxReportText)}</pre>`
    : ''

  const body = `
    <div class="center bold">${escapeHtml(report.organization)}</div>
    ${report.organizationTaxId ? `<div class="center">Код ЄДРПОУ / РНОКПП: ${escapeHtml(report.organizationTaxId)}</div>` : ''}
    ${report.store ? `<div class="center muted">${escapeHtml(report.store)}</div>` : ''}
    <div class="sep"></div>
    <div class="center title">${title}</div>
    <div class="center small muted">${escapeHtml(report.scopeLabel)}</div>
    <div class="row"><span>Сформовано</span><span>${escapeHtml(formatPosDateTime(null, report.generatedAt))}</span></div>
    <div class="sep"></div>
    ${report.openingCashUnknown
      ? '<div class="small">Початковий залишок невідомий.</div>'
      : `<div class="row"><span>Було в касі на початку</span><strong>${escapeHtml(formatPosMoney(report.openingCash))} ₴</strong></div>`}
    <div class="sep"></div>
    <div class="bold">ПРОДАЖІ (${report.salesCount} чек.)</div>
    <div class="row"><span>Готівка</span><span>${escapeHtml(formatPosMoney(report.salesCash))} ₴</span></div>
    <div class="row"><span>Картка</span><span>${escapeHtml(formatPosMoney(report.salesCard))} ₴</span></div>
    ${report.salesCertificate > 0 ? `<div class="row"><span>Сертифікатами</span><span>${escapeHtml(formatPosMoney(report.salesCertificate))} ₴</span></div>` : ''}
    ${report.salesDebt > 0 ? `<div class="row"><span>У борг</span><span>${escapeHtml(formatPosMoney(report.salesDebt))} ₴</span></div>` : ''}
    ${report.discountsTotal > 0 ? `<div class="row"><span>Знижки</span><span>−${escapeHtml(formatPosMoney(report.discountsTotal))} ₴</span></div>` : ''}
    <div class="row bold"><span>Разом продажів</span><span>${escapeHtml(formatPosMoney(report.salesTotal))} ₴</span></div>
    ${report.returnsCount > 0 ? `
      <div class="sep"></div>
      <div class="bold">ПОВЕРНЕННЯ (${report.returnsCount})</div>
      <div class="row"><span>Готівка</span><span>−${escapeHtml(formatPosMoney(report.returnsCash))} ₴</span></div>
      <div class="row"><span>Картка</span><span>−${escapeHtml(formatPosMoney(report.returnsCard))} ₴</span></div>
      <div class="row bold"><span>Разом повернень</span><span>−${escapeHtml(formatPosMoney(report.returnsTotal))} ₴</span></div>` : ''}
    ${report.debtRepaymentsCount > 0 ? `
      <div class="sep"></div>
      <div class="bold">ОПЛАТА БОРГІВ (${report.debtRepaymentsCount})</div>
      <div class="row"><span>Готівка</span><span>+${escapeHtml(formatPosMoney(report.debtRepaymentsCash))} ₴</span></div>
      <div class="row"><span>Картка</span><span>+${escapeHtml(formatPosMoney(report.debtRepaymentsCard))} ₴</span></div>` : ''}
    ${report.importedDebtRepayments?.map((op) =>
      `<div class="row small"><span>${escapeHtml(op.reason)}</span><span>${escapeHtml(formatPosMoney(op.amount))} ₴</span></div>`
    ).join('') ?? ''}
    ${report.certificateSalesCount > 0 ? `
      <div class="sep"></div>
      <div class="bold">ПРОДАЖ СЕРТИФІКАТІВ (${report.certificateSalesCount})</div>
      <div class="row"><span>Готівка</span><span>+${escapeHtml(formatPosMoney(report.certificateSalesCash))} ₴</span></div>
      <div class="row"><span>Картка</span><span>+${escapeHtml(formatPosMoney(report.certificateSalesCard))} ₴</span></div>` : ''}
    <div class="sep"></div>
    <div class="row"><span>Додали в касу (${report.cashInCount})</span><span>+${escapeHtml(formatPosMoney(report.cashInTotal))} ₴</span></div>
    <div class="row"><span>Забрали з каси (${report.cashOutCount})</span><span>−${escapeHtml(formatPosMoney(report.cashOutTotal))} ₴</span></div>
    ${cashOpsHtml}
    <div class="sep"></div>
    <div class="row bold"><span>Разом карткою</span><span>${escapeHtml(formatPosMoney(report.netCardReceipts))} ₴</span></div>
    <div class="row bold"><span>Оборот готівкою</span><span>${escapeHtml(formatPosMoney(report.netCashReceipts))} ₴</span></div>
    ${adjustment !== 0 ? `<div class="row"><span>Коригування при відкритті зміни</span><span>${escapeHtml(formatPosMoney(adjustment))} ₴</span></div>` : ''}
    <div class="total"><span>${report.cashMovementOnly ? 'ЧИСТИЙ РУХ ГОТІВКИ' : isZ ? 'ОЧІКУВАНО В КАСІ' : 'МАЄ БУТИ В КАСІ'}</span><span>${escapeHtml(formatPosMoney(report.expectedCashInDrawer))} ₴</span></div>
    ${closeSection}
    ${checkboxBlock}
    <div class="sep"></div>
    <div class="footer">Poli-Valko · Каса</div>
  `
  printHtmlDocument(wrapThermalDocument(title, width, body))
}

export function printCashOperationSlip(op: PosCashOperation, width: ThermalWidth): void {
  const title = op.kind === 'cash_in' ? 'ДОДАВАННЯ ГОТІВКИ В КАСУ' : 'ЗНЯТТЯ ГОТІВКИ З КАСИ'
  const body = `
    <div class="center bold">${escapeHtml(op.organization)}</div>
    <div class="center muted">${escapeHtml(op.store)}</div>
    <div class="sep"></div>
    <div class="center title">${title}</div>
    <div class="row"><span>Дата</span><span>${escapeHtml(formatPosDateTime(op.day, op.createdAt))}</span></div>
    <div class="row"><span>Каса</span><span>${escapeHtml(op.cashAccountTitle)}</span></div>
    ${op.counterpartyAccountTitle ? `<div class="row"><span>${op.kind === 'cash_in' ? 'Звідки' : 'Куди'}</span><span>${escapeHtml(op.counterpartyAccountTitle)}</span></div>` : ''}
    <div class="sep"></div>
    <div class="total"><span>СУМА</span><span>${op.kind === 'cash_in' ? '+' : '−'}${escapeHtml(formatPosMoney(op.amount))} ₴</span></div>
    <div class="small">Причина: ${escapeHtml(op.reason)}</div>
    ${op.fiscalCode ? `<div class="sep"></div><div class="center">Фіскальний чек: <strong>${escapeHtml(op.fiscalCode)}</strong></div>` : ''}
    <div class="sep"></div>
    <div class="footer">Касир: ${escapeHtml(op.createdBy)}</div>
  `
  printHtmlDocument(wrapThermalDocument(title, width, body))
}

export async function printGiftCertificateReceipt(cert: PosGiftCertificate, width: ThermalWidth): Promise<void> {
  const codeQr = await makeQrSvg(cert.code)
  const fiscalHtml = await renderFiscalBlock(cert.fiscalReceipt, {
    day: cert.issuedDay,
    createdAt: cert.createdAt,
    total: cert.nominalAmount,
  }, width)

  const body = `
    <div class="center bold">${escapeHtml(cert.organization)}</div>
    ${cert.organizationTaxId ? `<div class="center">Код ЄДРПОУ / РНОКПП: ${escapeHtml(cert.organizationTaxId)}</div>` : ''}
    <div class="center muted">${escapeHtml(cert.store)}</div>
    <div class="sep"></div>
    <div class="center title">ПОДАРУНКОВИЙ СЕРТИФІКАТ</div>
    <div class="center big-code">${escapeHtml(cert.code)}</div>
    ${codeQr ? `<div class="qr">${codeQr}</div>` : ''}
    <div class="sep"></div>
    <div class="total"><span>НОМІНАЛ</span><span>${escapeHtml(formatPosMoney(cert.nominalAmount))} ₴</span></div>
    <div class="row"><span>Дата видачі</span><span>${escapeHtml(formatPosDateTime(cert.issuedDay, cert.createdAt))}</span></div>
    ${cert.expiresOn ? `<div class="row"><span>Дійсний до</span><strong>${escapeHtml(formatPosDateTime(cert.expiresOn, null))}</strong></div>` : '<div class="row"><span>Термін дії</span><span>Безстроковий</span></div>'}
    ${cert.recipientName ? `<div class="row"><span>Отримувач</span><span>${escapeHtml(cert.recipientName)}</span></div>` : ''}
    ${cert.buyerName ? `<div class="row"><span>Покупець</span><span>${escapeHtml(cert.buyerName)}</span></div>` : ''}
    ${cert.cashAmount > 0 ? `<div class="row"><span>Сплачено готівкою</span><span>${escapeHtml(formatPosMoney(cert.cashAmount))} ₴</span></div>` : ''}
    ${cert.cardAmount > 0 ? `<div class="row"><span>Сплачено карткою</span><span>${escapeHtml(formatPosMoney(cert.cardAmount))} ₴</span></div>` : ''}
    ${fiscalHtml}
    <div class="sep"></div>
    <div class="footer">Пред’явіть цей код на касі під час оплати!</div>
  `
  printHtmlDocument(wrapThermalDocument(`Сертифікат ${cert.code}`, width, body))
}
