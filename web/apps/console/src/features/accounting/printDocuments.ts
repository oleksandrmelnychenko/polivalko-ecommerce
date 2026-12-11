import { printHtmlDocument, renderNbuPaymentQrSvg } from '@/shared/lib/barcodes'
import { uahInWords } from '@/shared/lib/moneyWordsUk'
import type { OrganizationRequisitesRow } from './OrganizationsPage'
import { currencyLabel, type Card, type Doc } from './api'

export type DocumentPrintKind =
  | 'waybill'        // Видаткова накладна
  | 'bill'           // Рахунок на оплату (з QR НБУ)
  | 'incoming'       // Прибуткова накладна
  | 'customerReturn' // Повернення від покупця
  | 'supplierReturn' // Повернення постачальнику
  | 'income'         // Акт оприбуткування
  | 'writeOff'       // Акт списання
  | 'transfer'       // Накладна внутрішнього переміщення
  | 'inventory'      // Інвентаризаційна відомість

type ExtendedLine = Card['lines'][number] & {
  barcode?: string | null
  unit?: string | null
  retailPrice?: string | null
}

function esc(value: string | null | undefined): string {
  return (value ?? '').replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/"/g, '&quot;')
}

const moneyFmt = new Intl.NumberFormat('uk-UA', { minimumFractionDigits: 2, maximumFractionDigits: 2 })
const qtyFmt = new Intl.NumberFormat('uk-UA', { maximumFractionDigits: 3 })

function fmtMoney(value: string | number | null | undefined): string {
  const num = typeof value === 'number' ? value : Number(String(value ?? '0').replace(',', '.'))
  if (!Number.isFinite(num)) return '0,00'
  return moneyFmt.format(num)
}

function fmtQty(value: string | number | null | undefined): string {
  const num = typeof value === 'number' ? value : Number(String(value ?? '0').replace(',', '.'))
  if (!Number.isFinite(num)) return '0'
  return qtyFmt.format(num)
}

function fmtDateUk(day: string | null | undefined): string {
  if (!day) return '—'
  const match = /^(\d{4})-(\d{2})-(\d{2})/.exec(day)
  if (!match) return day
  return `${match[3]}.${match[2]}.${match[1]}`
}

function renderPartyCard(role: string, name: string, lines: string[]): string {
  return `<div class="party-card">
    <div class="party-role">${esc(role)}</div>
    <div class="party-name">${esc(name)}</div>
    ${lines.length ? `<div class="party-lines">${lines.join('<br/>')}</div>` : ''}
  </div>`
}

function orgLines(org: OrganizationRequisitesRow | null, extra: string[] = []): string[] {
  const lines: string[] = []
  if (org?.taxId) lines.push(`Код ЄДРПОУ / РНОКПП: <strong>${esc(org.taxId)}</strong>`)
  if (org?.iban) lines.push(`IBAN: <span class="mono">${esc(org.iban)}</span>`)
  if (org?.bankName) lines.push(`Банк: ${esc(org.bankName)}`)
  if (org?.address) lines.push(`Адреса: ${esc(org.address)}`)
  const contacts = [org?.phone ? `Тел.: ${org.phone}` : '', org?.email ?? ''].filter(Boolean).join(' · ')
  if (contacts) lines.push(esc(contacts))
  for (const item of extra) {
    if (item) lines.push(item)
  }
  return lines
}

const PRINT_STYLES = `
  @page { size: A4 portrait; margin: 11mm 13mm; }
  * { box-sizing: border-box; -webkit-print-color-adjust: exact; print-color-adjust: exact; }
  html, body {
    margin: 0; padding: 0;
    font-family: 'Onest', -apple-system, BlinkMacSystemFont, "Segoe UI", Roboto, Arial, sans-serif;
    font-size: 9.6pt; line-height: 1.4; color: #16181d; background: #fff;
  }
  .brand-bar {
    height: 3.5px;
    border-radius: 99px;
    background: linear-gradient(90deg, #1f5e0e 0%, #1f5e0e 58%, #0099d6 58%, #0099d6 100%);
    margin-bottom: 12px;
  }
  .doc-header {
    display: flex; justify-content: space-between; align-items: flex-start; gap: 14px;
    border-bottom: 1px solid #d9e2ec; padding-bottom: 11px; margin-bottom: 12px;
  }
  .brand-lockup {
    display: flex; align-items: center; gap: 11px; min-width: 0;
  }
  .brand-logo {
    width: 82px; height: auto; object-fit: contain; flex: 0 0 auto;
  }
  .brand-name {
    font-size: 12.5pt; font-weight: 800; color: #1f5e0e; letter-spacing: -0.01em; line-height: 1.15;
  }
  .brand-tagline {
    font-size: 8.2pt; font-weight: 600; color: #007fb3; margin-top: 1px;
  }
  .brand-contacts {
    font-size: 7.8pt; color: #4b5563; margin-top: 3px; line-height: 1.3;
  }
  .title-cluster {
    display: flex; align-items: flex-start; gap: 10px; flex: 0 0 auto;
  }
  .title-block { text-align: right; }
  .doc-badge {
    display: inline-block; font-size: 7.4pt; font-weight: 700; text-transform: uppercase;
    letter-spacing: 0.05em; padding: 2px 8px; border-radius: 999px;
    background: #e6f6fc; color: #0073a3; margin-bottom: 4px;
  }
  .doc-title {
    margin: 0; font-size: 13pt; font-weight: 700; color: #111827; line-height: 1.2;
  }
  .doc-subtitle {
    margin: 2px 0 0; font-size: 8.8pt; color: #4b5563;
  }
  .qr-box {
    text-align: center; flex: 0 0 auto; width: 92px;
    border: 1px solid #b9dce9; border-radius: 7px; padding: 5px; background: #f7fcfe;
  }
  .qr-box svg { width: 76px; height: 76px; display: block; margin: 0 auto; }
  .qr-caption { font-size: 6.8pt; color: #006b96; font-weight: 600; line-height: 1.18; margin-top: 3px; }
  .parties-grid {
    display: grid; grid-template-columns: 1fr 1fr; gap: 10px; margin-bottom: 12px;
  }
  .parties-grid.single { grid-template-columns: 1fr; }
  .party-card {
    border: 1px solid #dce4ec; border-radius: 7px; background: #fafcfd; padding: 8px 11px;
  }
  .party-role {
    font-size: 7.4pt; text-transform: uppercase; letter-spacing: 0.05em;
    font-weight: 700; color: #1f5e0e; margin-bottom: 3px;
  }
  .party-name { font-size: 9.8pt; font-weight: 700; color: #111827; }
  .party-lines { font-size: 8.5pt; color: #374151; margin-top: 3px; line-height: 1.38; }
  .callout {
    margin: 0 0 11px; padding: 6px 10px; border-radius: 6px; font-size: 8.6pt;
    border: 1px solid #b8dfee; background: #f2fafe; color: #103b4d;
  }
  .callout-warm {
    border-color: #e6d5b8; background: #fdfaf3; color: #593c10;
  }
  .callout-danger {
    border-color: #f5b5b5; background: #fff2f2; color: #9b1c1c; font-weight: 700;
  }
  .doc-watermark {
    position: fixed; inset: 0; display: flex; align-items: center; justify-content: center;
    pointer-events: none; z-index: 0;
  }
  .doc-watermark span {
    font-size: 56pt; font-weight: 800; letter-spacing: 0.1em; text-transform: uppercase;
    color: rgba(185, 28, 28, 0.08); transform: rotate(-28deg); white-space: nowrap;
  }
  .doc-watermark.draft span {
    color: rgba(146, 64, 14, 0.08);
  }
  .items {
    width: 100%; border-collapse: collapse; margin: 4px 0 12px; font-size: 8.8pt;
  }
  .items th {
    background: #eef5ec; color: #163f0a; border: 0.6pt solid #b9ceb3;
    padding: 5.5px 6px; font-weight: 700; text-align: left;
  }
  .items td {
    border: 0.6pt solid #d5dde3; padding: 5px 6px; vertical-align: top;
  }
  .items tbody tr:nth-child(even) { background: #fafcfb; }
  .items thead { display: table-header-group; }
  .items tr { break-inside: avoid; page-break-inside: avoid; }
  .num { text-align: right; white-space: nowrap; font-variant-numeric: tabular-nums; }
  .center { text-align: center; }
  .mono { font-family: 'JetBrains Mono', ui-monospace, SFMono-Regular, Menlo, monospace; font-size: 8.2pt; font-variant-numeric: tabular-nums; }
  .totals-bar {
    display: flex; justify-content: space-between; align-items: flex-end; gap: 16px;
    padding-top: 9px; margin-top: 8px; border-top: 1.8pt solid #1f5e0e;
    break-inside: avoid; page-break-inside: avoid;
  }
  .totals-left { font-size: 8.6pt; color: #374151; line-height: 1.4; }
  .totals-words { margin-top: 3px; font-size: 9.4pt; font-weight: 700; color: #111827; }
  .totals-right { text-align: right; flex: 0 0 auto; }
  .totals-label { font-size: 7.6pt; text-transform: uppercase; letter-spacing: 0.05em; color: #4b5563; }
  .totals-amount { font-size: 15pt; font-weight: 800; color: #1f5e0e; font-variant-numeric: tabular-nums; line-height: 1.15; }
  .signatures {
    display: grid; grid-template-columns: 1fr 1fr; gap: 28px;
    margin-top: 26px; break-inside: avoid; page-break-inside: avoid;
  }
  .sig-col { font-size: 9pt; }
  .sig-title { font-weight: 700; color: #1f2937; }
  .sig-line { margin-top: 24px; border-bottom: 0.7pt solid #374151; height: 1px; }
  .sig-hint { font-size: 7.5pt; color: #6b7280; margin-top: 3px; display: flex; justify-content: space-between; }
`

export function resolveDefaultPrintKind(doc: Doc): DocumentPrintKind {
  if (doc.entityType === 'invoice' && doc.kind === 'in') return 'incoming'
  if (doc.entityType === 'invoice' && doc.kind === 'out') return 'waybill'
  if (doc.entityType === 'customerReturn') return 'customerReturn'
  if (doc.entityType === 'supplierReturn') return 'supplierReturn'
  if (doc.entityType === 'stockOperation') {
    if (doc.kind === 'writeOff') return 'writeOff'
    if (doc.kind === 'transfer') return 'transfer'
    if (doc.kind === 'inventory') return 'inventory'
    return 'income'
  }
  return 'waybill'
}

function brandHeaderHtml(org: OrganizationRequisitesRow | null, badge: string, title: string, dateLine: string, qrSvg?: string | null): string {
  const addr = org?.address || 'м. Буча, вул. Депутатська, 1-В, пав. 8–12'
  const phone = org?.phone || '+38 (073) 818-52-22'
  return `
    <div class="brand-bar"></div>
    <header class="doc-header">
      <div class="brand-lockup">
        <img class="brand-logo" src="/print-logo.png" alt="Poli-Valko" />
        <div>
          <div class="brand-name">POLI-VALKO</div>
          <div class="brand-tagline">Системи поливу · Сад · Інструмент</div>
          <div class="brand-contacts">${esc(addr)}<br/>${esc(phone)} · poli-valko.com</div>
        </div>
      </div>
      <div class="title-cluster">
        <div class="title-block">
          <div class="doc-badge">${esc(badge)}</div>
          <h1 class="doc-title">${esc(title)}</h1>
          <p class="doc-subtitle">${dateLine}</p>
        </div>
        ${qrSvg ? `<div class="qr-box">${qrSvg}<div class="qr-caption">QR НБУ<br/>Приват24 / mono</div></div>` : ''}
      </div>
    </header>
  `
}

export function shouldRenderPaymentQr(status: string | null | undefined, iban: string | null | undefined): boolean {
  return Boolean(iban?.trim()) && status !== 'cancelled'
}

export async function printAccountingDocument(
  card: Card,
  kind: DocumentPrintKind,
  org: OrganizationRequisitesRow | null,
): Promise<void> {
  const { document: doc } = card
  const lines = card.lines as ExtendedLine[]
  const docNum = doc.number || doc.sourceId
  const dateStr = fmtDateUk(doc.day)
  const amountNum = Number(String(doc.amount ?? '0').replace(',', '.')) || 0
  const vatNote = org?.vatNote?.trim() || 'Без ПДВ'
  const storeName = lines.find((l) => l.store)?.store || 'Головний Буча'
  const parentDoc = card.parents?.[0]
  const orgTitle = org?.fullName || org?.title || doc.organization || 'Poli-Valko'

  const meta: Record<DocumentPrintKind, { badge: string; title: string; totalLabel: string }> = {
    waybill: { badge: 'Реалізація товару', title: `Видаткова накладна № ${docNum}`, totalLabel: 'Разом до сплати' },
    bill: { badge: 'Рахунок до сплати', title: `Рахунок на оплату № ${docNum}`, totalLabel: 'Разом до сплати' },
    incoming: { badge: 'Надходження на склад', title: `Прибуткова накладна № ${docNum}`, totalLabel: 'Усього за надходженням' },
    customerReturn: { badge: 'Повернення від покупця', title: `Накладна на повернення № ${docNum}`, totalLabel: 'Сума повернення' },
    supplierReturn: { badge: 'Повернення постачальнику', title: `Повернення постачальнику № ${docNum}`, totalLabel: 'Сума повернення' },
    income: { badge: 'Складський облік', title: `Акт оприбуткування № ${docNum}`, totalLabel: 'Усього на суму' },
    writeOff: { badge: 'Складський облік', title: `Акт списання товарів № ${docNum}`, totalLabel: 'Списано за собівартістю' },
    transfer: { badge: 'Внутрішнє переміщення', title: `Накладна переміщення № ${docNum}`, totalLabel: 'Усього на суму' },
    inventory: { badge: 'Інвентаризація складу', title: `Інвентаризаційна відомість № ${docNum}`, totalLabel: 'Загальна сума' },
  }

  const isCancelledDoc = doc.status === 'cancelled'
  const isDraftWaybill = doc.status === 'draft' && kind !== 'bill'

  let qrSvg: string | null = null
  const paymentPurpose = `Оплата згідно з рахунком № ${docNum} від ${dateStr} р. (${vatNote})`
  if (kind === 'bill' && shouldRenderPaymentQr(doc.status, org?.iban)) {
    qrSvg = await renderNbuPaymentQrSvg({
      recipientName: orgTitle,
      iban: org!.iban!,
      taxId: org?.taxId ?? null,
      amount: amountNum,
      purpose: paymentPurpose,
    })
  }

  const isSupplierFlow = kind === 'incoming' || kind === 'supplierReturn'
  const isStockOp = kind === 'income' || kind === 'writeOff' || kind === 'transfer' || kind === 'inventory'

  let partiesHtml = ''
  if (isStockOp) {
    partiesHtml = `<div class="parties-grid single">
      ${renderPartyCard('Організація та склад', orgTitle, [
        ...orgLines(org),
        `Склад: <strong>${esc(storeName)}</strong>`,
      ])}
    </div>`
  } else if (isSupplierFlow) {
    partiesHtml = `<div class="parties-grid">
      ${renderPartyCard('Постачальник', doc.partnerTitle || '—', [
        doc.agreement ? `Договір: ${esc(doc.agreement)}` : '',
        `Валюта: ${esc(doc.currency || 'UAH')}`,
      ].filter(Boolean))}
      ${renderPartyCard('Отримувач', orgTitle, [
        ...orgLines(org),
        `Склад: <strong>${esc(storeName)}</strong>`,
      ])}
    </div>`
  } else {
    partiesHtml = `<div class="parties-grid">
      ${renderPartyCard(kind === 'bill' ? 'Отримувач (Постачальник)' : 'Постачальник', orgTitle, [
        ...orgLines(org),
        kind === 'waybill' ? `Склад відвантаження: ${esc(storeName)}` : '',
      ].filter(Boolean))}
      ${renderPartyCard(kind === 'bill' ? 'Платник' : 'Покупець', doc.partnerTitle || 'Кінцевий споживач', [
        doc.agreement ? `Договір: ${esc(doc.agreement)}` : '',
        kind === 'bill' ? 'Рахунок дійсний протягом 3 банківських днів' : '',
        `Статус ПДВ: ${esc(vatNote)}`,
      ].filter(Boolean))}
    </div>`
  }

  const isInventory = kind === 'inventory'
  const tableHeader = isInventory
    ? `<tr>
        <th class="center" style="width:28px">№</th>
        <th style="width:88px">Артикул</th>
        <th>Найменування товару</th>
        <th class="center" style="width:40px">Од.</th>
        <th class="num" style="width:62px">К-сть</th>
        <th class="num" style="width:62px">Факт</th>
        <th class="num" style="width:78px">Ціна, грн</th>
        <th class="num" style="width:88px">Сума, грн</th>
      </tr>`
    : `<tr>
        <th class="center" style="width:28px">№</th>
        <th style="width:92px">Артикул</th>
        <th>Найменування товару</th>
        <th class="center" style="width:42px">Од.</th>
        <th class="num" style="width:64px">К-сть</th>
        <th class="num" style="width:82px">Ціна, грн</th>
        <th class="num" style="width:92px">Сума, грн</th>
      </tr>`

  const tableRows = lines
    .map((l, idx) => {
      const unit = l.unit || 'шт'
      const code = l.sku || l.barcode || '—'
      if (isInventory) {
        return `<tr>
          <td class="center">${idx + 1}</td>
          <td class="mono">${esc(code)}</td>
          <td>${esc(l.product || l.productRef || '—')}</td>
          <td class="center">${esc(unit)}</td>
          <td class="num">${fmtQty(l.quantity)}</td>
          <td class="num"></td>
          <td class="num">${l.price ? fmtMoney(l.price) : '—'}</td>
          <td class="num">${l.total ? `<strong>${fmtMoney(l.total)}</strong>` : '—'}</td>
        </tr>`
      }
      return `<tr>
        <td class="center">${idx + 1}</td>
        <td class="mono">${esc(code)}</td>
        <td>${esc(l.product || l.productRef || '—')}</td>
        <td class="center">${esc(unit)}</td>
        <td class="num">${fmtQty(l.quantity)}</td>
        <td class="num">${l.price ? fmtMoney(l.price) : '—'}</td>
        <td class="num">${l.total ? `<strong>${fmtMoney(l.total)}</strong>` : '—'}</td>
      </tr>`
    })
    .join('')

  const leftSig =
    kind === 'incoming'
      ? { title: 'Здав(ла) постачальник:', name: doc.partnerTitle || '' }
      : kind === 'bill'
        ? { title: 'Виписав(ла):', name: org?.signatory || orgTitle }
        : isStockOp
          ? { title: 'Комірник / відповідальний:', name: org?.signatory || '' }
          : { title: 'Відпустив(ла):', name: org?.signatory || orgTitle }

  const rightSig =
    kind === 'incoming'
      ? { title: 'Прийняв(ла) на склад:', name: org?.signatory || orgTitle }
      : kind === 'bill'
        ? null
        : isStockOp
          ? { title: 'Затвердив(ла) керівник:', name: orgTitle }
          : { title: 'Отримав(ла):', name: doc.partnerTitle || '' }


  const statusWatermarkHtml = isCancelledDoc
    ? '<div class="doc-watermark"><span>СКАСОВАНО</span></div>'
    : isDraftWaybill
      ? '<div class="doc-watermark draft"><span>ЧЕРНЕТКА</span></div>'
      : ''
  const statusBannerHtml = isCancelledDoc
    ? '<div class="callout callout-danger">УВАГА: проведення документа скасовано — недійсний для відвантаження й розрахунків.</div>'
    : isDraftWaybill
      ? '<div class="callout callout-warm"><strong>ЧЕРНЕТКА:</strong> документ ще не проведено на складі.</div>'
      : ''

  const html = `<!doctype html>
<html lang="uk">
<head>
<meta charset="utf-8" />
<title>${esc(meta[kind].title)}</title>
<style>${PRINT_STYLES}</style>
</head>
<body>
  ${statusWatermarkHtml}
  ${brandHeaderHtml(org, meta[kind].badge, meta[kind].title, `від <strong>${esc(dateStr)} р.</strong>`, qrSvg)}

  ${statusBannerHtml}
  ${partiesHtml}

  ${kind === 'bill' ? `<div class="callout"><strong>Призначення платежу:</strong> ${esc(paymentPurpose)}</div>` : ''}
  ${parentDoc ? `<div class="callout callout-warm"><strong>Документ-підстава:</strong> Документ № ${esc(parentDoc.number || parentDoc.sourceId)} від ${esc(fmtDateUk(parentDoc.day))} р.</div>` : ''}

  <table class="items">
    <thead>${tableHeader}</thead>
    <tbody>${tableRows || `<tr><td colspan="${isInventory ? 8 : 7}" class="center">Позицій немає</td></tr>`}</tbody>
  </table>

  <div class="totals-bar">
    <div class="totals-left">
      <div>Усього найменувань: <strong>${lines.length}</strong> · Статус ПДВ: <strong>${esc(vatNote)}</strong></div>
      ${amountNum > 0 ? `<div class="totals-words">${esc(uahInWords(amountNum))}</div>` : ''}
    </div>
    <div class="totals-right">
      <div class="totals-label">${esc(meta[kind].totalLabel)}</div>
      <div class="totals-amount">${fmtMoney(amountNum)} грн</div>
    </div>
  </div>

  <div class="signatures">
    <div class="sig-col">
      <div class="sig-title">${esc(leftSig.title)}</div>
      <div class="sig-line"></div>
      <div class="sig-hint"><span>підпис / М.П.</span><span>${esc(leftSig.name)}</span></div>
    </div>
    ${rightSig ? `<div class="sig-col">
      <div class="sig-title">${esc(rightSig.title)}</div>
      <div class="sig-line"></div>
      <div class="sig-hint"><span>підпис / М.П.</span><span>${esc(rightSig.name)}</span></div>
    </div>` : ''}
  </div>
</body>
</html>`

  printHtmlDocument(html)
}

export type PartnerReconciliationActParams = {
  partnerTitle: string
  org: OrganizationRequisitesRow | null
  organizationTitle?: string | null
  periodLabel: string
  currency?: string | null
  rows: Array<{ day: string; title: string; debit: number; credit: number }>
  openingBalance?: number
  showOpeningRow?: boolean
}

export function buildPartnerReconciliationActHtml(params: PartnerReconciliationActParams): string {
  const {
    partnerTitle,
    org,
    organizationTitle,
    periodLabel,
    currency = 'UAH',
    rows,
    openingBalance = 0,
    showOpeningRow = false,
  } = params
  const openingCents = Math.round((Number(openingBalance) || 0) * 100)
  let totalDebitCents = 0
  let totalCreditCents = 0
  for (const r of rows) {
    totalDebitCents += Math.round((Number(r.debit) || 0) * 100)
    totalCreditCents += Math.round((Number(r.credit) || 0) * 100)
  }
  const totalDebit = totalDebitCents / 100
  const totalCredit = totalCreditCents / 100
  const closingCents = openingCents + totalDebitCents - totalCreditCents
  const closing = closingCents / 100
  const orgTitle = org?.fullName || org?.title || organizationTitle || 'Poli-Valko'
  const normalizedCurrency = (currency ?? 'UAH').trim().toUpperCase()
  const isUah = normalizedCurrency === '' || normalizedCurrency === 'UAH' || normalizedCurrency === '980'
  const curLabel = currencyLabel(normalizedCurrency) || 'грн'
  const renderOpeningRow = showOpeningRow || openingCents !== 0

  return `<!doctype html>
<html lang="uk">
<head>
<meta charset="utf-8" />
<title>Акт звірки · ${esc(partnerTitle)}</title>
<style>${PRINT_STYLES}</style>
</head>
<body>
  ${brandHeaderHtml(org, 'Взаєморозрахунки', 'Акт звірки взаєморозрахунків', `Період: <strong>${esc(periodLabel)}</strong> · Валюта: <strong>${esc(curLabel)}</strong>`)}

  <div class="parties-grid">
    ${renderPartyCard('Організація', orgTitle, orgLines(org))}
    ${renderPartyCard('Контрагент', partnerTitle, [])}
  </div>

  <table class="items">
    <thead>
      <tr>
        <th style="width:82px">Дата</th>
        <th>Документ / операція</th>
        <th class="num" style="width:120px">Дебет (відвантаж. / опл. постач.), ${esc(curLabel)}</th>
        <th class="num" style="width:120px">Кредит (надходження / опл. від пок.), ${esc(curLabel)}</th>
      </tr>
    </thead>
    <tbody>
      ${renderOpeningRow ? `<tr>
        <td>—</td>
        <td><strong>Сальдо на початок періоду</strong></td>
        <td class="num"><strong>${openingCents > 0 ? fmtMoney(openingCents / 100) : '—'}</strong></td>
        <td class="num"><strong>${openingCents < 0 ? fmtMoney(Math.abs(openingCents) / 100) : '—'}</strong></td>
      </tr>` : ''}
      ${rows.length ? rows.map((r) => `<tr>
        <td>${esc(fmtDateUk(r.day))}</td>
        <td>${esc(r.title)}</td>
        <td class="num">${r.debit ? fmtMoney(r.debit) : '—'}</td>
        <td class="num">${r.credit ? fmtMoney(r.credit) : '—'}</td>
      </tr>`).join('') : '<tr><td colspan="4" class="center">Операцій за обраний період немає</td></tr>'}
      <tr>
        <td colspan="2"><strong>Обороти за період</strong></td>
        <td class="num"><strong>${fmtMoney(totalDebit)}</strong></td>
        <td class="num"><strong>${fmtMoney(totalCredit)}</strong></td>
      </tr>
    </tbody>
  </table>

  <div class="totals-bar">
    <div class="totals-left">
      <div>${closingCents > 0 ? 'Сальдо на користь організації' : closingCents < 0 ? 'Сальдо на користь контрагента' : 'Заборгованість відсутня'}</div>
      ${isUah ? `<div class="totals-words">${esc(uahInWords(Math.abs(closing)))}</div>` : ''}
    </div>
    <div class="totals-right">
      <div class="totals-label">Кінцеве сальдо</div>
      <div class="totals-amount">${fmtMoney(Math.abs(closing))} ${esc(curLabel)}</div>
    </div>
  </div>

  <div class="signatures">
    <div class="sig-col">
      <div class="sig-title">Від організації:</div>
      <div class="sig-line"></div>
      <div class="sig-hint"><span>підпис / М.П.</span><span>${esc(org?.signatory || orgTitle)}</span></div>
    </div>
    <div class="sig-col">
      <div class="sig-title">Від контрагента:</div>
      <div class="sig-line"></div>
      <div class="sig-hint"><span>підпис / М.П.</span><span>${esc(partnerTitle)}</span></div>
    </div>
  </div>
</body>
</html>`
}

export function printPartnerReconciliationAct(params: PartnerReconciliationActParams): void {
  printHtmlDocument(buildPartnerReconciliationActHtml(params))
}

export type PrintablePaymentBill = {
  number: string
  day: string
  validUntil?: string | null
  status: string
  organization: string
  buyerName: string
  buyerTaxId?: string | null
  buyerPhone?: string | null
  note?: string | null
  total: number
  lines: Array<{
    position: number
    sku?: string | null
    title: string
    unit: string
    quantity: number
    price: number
    total: number
  }>
}

export async function printPaymentBill(
  bill: PrintablePaymentBill,
  org: OrganizationRequisitesRow | null,
): Promise<void> {
  const dateStr = fmtDateUk(bill.day)
  const validUntilStr = bill.validUntil ? fmtDateUk(bill.validUntil) : null
  const amountNum = Number(bill.total) || 0
  const vatNote = org?.vatNote?.trim() || 'Без ПДВ'
  const orgTitle = org?.fullName || org?.title || bill.organization || 'Poli-Valko'
  const paymentPurpose = `Оплата згідно з рахунком № ${bill.number} від ${dateStr} р. (${vatNote})`

  const isCancelled = bill.status === 'cancelled'
  let qrSvg: string | null = null
  if (shouldRenderPaymentQr(bill.status, org?.iban)) {
    qrSvg = await renderNbuPaymentQrSvg({
      recipientName: orgTitle,
      iban: org!.iban!,
      taxId: org?.taxId ?? null,
      amount: amountNum,
      purpose: paymentPurpose,
    })
  }

  const buyerLines = [
    bill.buyerTaxId ? `Код ЄДРПОУ / РНОКПП: <strong>${esc(bill.buyerTaxId)}</strong>` : '',
    bill.buyerPhone ? `Тел.: ${esc(bill.buyerPhone)}` : '',
    validUntilStr ? `Рахунок дійсний до <strong>${esc(validUntilStr)} р.</strong>` : 'Рахунок дійсний протягом 3 банківських днів',
    `Статус ПДВ: ${esc(vatNote)}`,
  ].filter(Boolean)

  const tableRows = bill.lines
    .map(
      (l, idx) => `<tr>
        <td class="center">${idx + 1}</td>
        <td class="mono">${esc(l.sku || '—')}</td>
        <td>${esc(l.title)}</td>
        <td class="center">${esc(l.unit || 'шт')}</td>
        <td class="num">${fmtQty(l.quantity)}</td>
        <td class="num">${fmtMoney(l.price)}</td>
        <td class="num"><strong>${fmtMoney(l.total)}</strong></td>
      </tr>`,
    )
    .join('')

  const html = `<!doctype html>
<html lang="uk">
<head>
<meta charset="utf-8" />
<title>Рахунок на оплату № ${esc(bill.number)}</title>
<style>${PRINT_STYLES}</style>
</head>
<body>
  ${isCancelled ? '<div class="doc-watermark"><span>СКАСОВАНО</span></div>' : ''}
  ${brandHeaderHtml(org, 'Рахунок до сплати', `Рахунок на оплату № ${bill.number}`, `від <strong>${esc(dateStr)} р.</strong>`, qrSvg)}
  ${isCancelled ? '<div class="callout callout-danger">УВАГА: рахунок скасовано — недійсний для оплати.</div>' : ''}
  <div class="parties-grid">
    ${renderPartyCard('Отримувач (Постачальник)', orgTitle, orgLines(org))}
    ${renderPartyCard('Платник', bill.buyerName || 'Кінцевий споживач', buyerLines)}
  </div>
  <div class="callout"><strong>Призначення платежу:</strong> ${esc(paymentPurpose)}</div>
  ${bill.note ? `<div class="callout callout-warm"><strong>Примітка:</strong> ${esc(bill.note)}</div>` : ''}
  <table class="items">
    <thead>
      <tr>
        <th class="center" style="width:28px">№</th>
        <th style="width:92px">Артикул</th>
        <th>Найменування товару / послуги</th>
        <th class="center" style="width:42px">Од.</th>
        <th class="num" style="width:64px">К-сть</th>
        <th class="num" style="width:82px">Ціна, грн</th>
        <th class="num" style="width:92px">Сума, грн</th>
      </tr>
    </thead>
    <tbody>${tableRows || '<tr><td colspan="7" class="center">Позицій немає</td></tr>'}</tbody>
  </table>
  <div class="totals-bar">
    <div class="totals-left">
      <div>Усього найменувань: <strong>${bill.lines.length}</strong> · Статус ПДВ: <strong>${esc(vatNote)}</strong></div>
      ${amountNum > 0 ? `<div class="totals-words">${esc(uahInWords(amountNum))}</div>` : ''}
    </div>
    <div class="totals-right">
      <div class="totals-label">Разом до сплати</div>
      <div class="totals-amount">${fmtMoney(amountNum)} грн</div>
    </div>
  </div>
  <div class="signatures">
    <div class="sig-col">
      <div class="sig-title">Виписав(ла):</div>
      <div class="sig-line"></div>
      <div class="sig-hint"><span>підпис / М.П.</span><span>${esc(org?.signatory || orgTitle)}</span></div>
    </div>
  </div>
</body>
</html>`

  printHtmlDocument(html)
}
