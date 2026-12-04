import { printHtmlDocument, renderNbuPaymentQrSvg } from '@/shared/lib/barcodes'
import { uahInWords } from '@/shared/lib/moneyWordsUk'
import type { OrganizationRequisitesRow } from './OrganizationsPage'
import type { Card, Doc } from './api'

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

function fmtMoney(value: string | number | null | undefined): string {
  const num = typeof value === 'number' ? value : Number(String(value ?? '0').replace(',', '.'))
  if (!Number.isFinite(num)) return '0,00'
  return new Intl.NumberFormat('uk-UA', { minimumFractionDigits: 2, maximumFractionDigits: 2 }).format(num)
}

function fmtQty(value: string | number | null | undefined): string {
  const num = typeof value === 'number' ? value : Number(String(value ?? '0').replace(',', '.'))
  if (!Number.isFinite(num)) return '0'
  return new Intl.NumberFormat('uk-UA', { maximumFractionDigits: 3 }).format(num)
}

function fmtDateUk(day: string | null | undefined): string {
  if (!day) return '—'
  const match = /^(\d{4})-(\d{2})-(\d{2})/.exec(day)
  if (!match) return day
  return `${match[3]}.${match[2]}.${match[1]}`
}

function renderOrgBlock(org: OrganizationRequisitesRow | null, fallbackName: string | null | undefined): string {
  const name = org?.fullName || org?.title || fallbackName || '—'
  const lines: string[] = [`<strong>${esc(name)}</strong>`]
  if (org?.taxId) lines.push(`ІПН / ЄДРПОУ: <strong>${esc(org.taxId)}</strong>`)
  if (org?.iban) lines.push(`IBAN: <span class="mono">${esc(org.iban)}</span>${org.bankName ? `, ${esc(org.bankName)}` : ''}`)
  if (org?.address) lines.push(`Адреса: ${esc(org.address)}`)
  const contacts = [org?.phone ? `тел. ${org.phone}` : '', org?.email ?? ''].filter(Boolean).join(' · ')
  if (contacts) lines.push(esc(contacts))
  return lines.join('<br/>')
}

const PRINT_STYLES = `
  @page { size: A4 portrait; margin: 12mm 14mm; }
  * { box-sizing: border-box; }
  html, body {
    margin: 0; padding: 0;
    font-family: -apple-system, BlinkMacSystemFont, "Segoe UI", Roboto, Arial, sans-serif;
    font-size: 10pt; line-height: 1.38; color: #111; background: #fff;
  }
  .doc-header {
    display: flex; justify-content: space-between; align-items: flex-start; gap: 16px;
    border-bottom: 2px solid #111; padding-bottom: 8px; margin-bottom: 12px;
  }
  .doc-title { margin: 0; font-size: 14pt; font-weight: 700; letter-spacing: 0.01em; }
  .doc-subtitle { margin: 2px 0 0; font-size: 9pt; color: #444; }
  .qr-box { text-align: center; flex: 0 0 auto; width: 108px; }
  .qr-box svg { width: 96px; height: 96px; display: block; margin: 0 auto; }
  .qr-caption { font-size: 7.2pt; color: #444; line-height: 1.2; margin-top: 2px; }
  .parties {
    width: 100%; border-collapse: collapse; margin-bottom: 12px; font-size: 9.2pt;
  }
  .parties td { vertical-align: top; padding: 3px 6px 3px 0; }
  .parties .label { width: 135px; color: #444; font-weight: 600; white-space: nowrap; }
  .items {
    width: 100%; border-collapse: collapse; margin: 10px 0 12px; font-size: 9pt;
  }
  .items th, .items td { border: 0.6pt solid #333; padding: 4px 6px; vertical-align: top; }
  .items th { background: #f2f3f5; font-weight: 700; text-align: left; }
  .items thead { display: table-header-group; }
  .items tr { break-inside: avoid; page-break-inside: avoid; }
  .num { text-align: right; white-space: nowrap; font-variant-numeric: tabular-nums; }
  .center { text-align: center; }
  .mono { font-family: ui-monospace, SFMono-Regular, Menlo, monospace; font-size: 8.5pt; }
  .totals { margin: 10px 0 14px; font-size: 9.6pt; }
  .totals-row { display: flex; justify-content: flex-end; gap: 24px; margin-bottom: 4px; }
  .totals-row strong { font-variant-numeric: tabular-nums; }
  .words { margin-top: 8px; padding-top: 6px; border-top: 0.6pt solid #999; font-size: 9.5pt; }
  .note-box { margin: 10px 0; padding: 7px 10px; border: 0.6pt solid #bbb; background: #fafafa; font-size: 8.8pt; }
  .signatures {
    display: grid; grid-template-columns: 1fr 1fr; gap: 32px;
    margin-top: 28px; break-inside: avoid; page-break-inside: avoid;
  }
  .sig-col { font-size: 9.2pt; }
  .sig-line { margin-top: 26px; border-bottom: 0.7pt solid #222; height: 1px; }
  .sig-hint { font-size: 7.8pt; color: #555; margin-top: 3px; display: flex; justify-content: space-between; }
  .stamp { margin-top: 20px; font-size: 7.8pt; color: #777; text-align: right; }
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

  const titles: Record<DocumentPrintKind, string> = {
    waybill: `Видаткова накладна № ${docNum}`,
    bill: `Рахунок на оплату № ${docNum}`,
    incoming: `Прибуткова накладна № ${docNum}`,
    customerReturn: `Накладна на повернення від покупця № ${docNum}`,
    supplierReturn: `Накладна на повернення постачальнику № ${docNum}`,
    income: `Акт оприбуткування товарів № ${docNum}`,
    writeOff: `Акт списання товарів № ${docNum}`,
    transfer: `Накладна внутрішнього переміщення № ${docNum}`,
    inventory: `Інвентаризаційна відомість № ${docNum}`,
  }

  let qrSvg: string | null = null
  const paymentPurpose = `Оплата згідно рахунку № ${docNum} від ${dateStr} (${vatNote})`
  if (kind === 'bill' && org?.iban) {
    qrSvg = await renderNbuPaymentQrSvg({
      recipientName: org.fullName || org.title,
      iban: org.iban,
      taxId: org.taxId,
      amount: amountNum,
      purpose: paymentPurpose,
    })
  }

  const isSupplierFlow = kind === 'incoming' || kind === 'supplierReturn'
  const isStockOp = kind === 'income' || kind === 'writeOff' || kind === 'transfer' || kind === 'inventory'

  let partiesRows = ''
  if (isStockOp) {
    partiesRows = `
      <tr><td class="label">Організація:</td><td>${renderOrgBlock(org, doc.organization)}</td></tr>
      <tr><td class="label">Склад:</td><td><strong>${esc(storeName)}</strong></td></tr>
    `
  } else if (isSupplierFlow) {
    partiesRows = `
      <tr><td class="label">Постачальник:</td><td><strong>${esc(doc.partnerTitle || '—')}</strong></td></tr>
      <tr><td class="label">Отримувач:</td><td>${renderOrgBlock(org, doc.organization)}</td></tr>
      <tr><td class="label">Склад:</td><td>${esc(storeName)}</td></tr>
      ${parentDoc ? `<tr><td class="label">Підстава:</td><td>Документ № ${esc(parentDoc.number || parentDoc.sourceId)} від ${esc(fmtDateUk(parentDoc.day))}</td></tr>` : ''}
    `
  } else {
    partiesRows = `
      <tr><td class="label">Постачальник:</td><td>${renderOrgBlock(org, doc.organization)}</td></tr>
      <tr><td class="label">Покупець:</td><td><strong>${esc(doc.partnerTitle || 'Кінцевий споживач')}</strong></td></tr>
      ${doc.agreement ? `<tr><td class="label">Договір:</td><td>${esc(doc.agreement)}</td></tr>` : ''}
      ${kind === 'waybill' ? `<tr><td class="label">Склад відвантаження:</td><td>${esc(storeName)}</td></tr>` : ''}
      ${parentDoc ? `<tr><td class="label">Підстава:</td><td>Документ № ${esc(parentDoc.number || parentDoc.sourceId)} від ${esc(fmtDateUk(parentDoc.day))}</td></tr>` : ''}
    `
  }

  const isInventory = kind === 'inventory'
  const tableHeader = isInventory
    ? `<tr>
        <th class="center" style="width:28px">№</th>
        <th style="width:92px">Артикул</th>
        <th>Найменування товару</th>
        <th class="center" style="width:42px">Од.</th>
        <th class="num" style="width:68px">К-сть</th>
        <th class="num" style="width:68px">Факт</th>
        <th class="num" style="width:82px">Ціна, грн</th>
        <th class="num" style="width:92px">Сума, грн</th>
      </tr>`
    : `<tr>
        <th class="center" style="width:28px">№</th>
        <th style="width:96px">Артикул</th>
        <th>Найменування товару</th>
        <th class="center" style="width:44px">Од.</th>
        <th class="num" style="width:68px">К-сть</th>
        <th class="num" style="width:86px">Ціна, грн</th>
        <th class="num" style="width:96px">Сума, грн</th>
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
          <td class="num">${fmtMoney(l.price)}</td>
          <td class="num">${fmtMoney(l.total)}</td>
        </tr>`
      }
      return `<tr>
        <td class="center">${idx + 1}</td>
        <td class="mono">${esc(code)}</td>
        <td>${esc(l.product || l.productRef || '—')}</td>
        <td class="center">${esc(unit)}</td>
        <td class="num">${fmtQty(l.quantity)}</td>
        <td class="num">${fmtMoney(l.price)}</td>
        <td class="num">${fmtMoney(l.total)}</td>
      </tr>`
    })
    .join('')

  const leftSig =
    kind === 'incoming'
      ? { title: 'Здав(ла) (постачальник):', name: doc.partnerTitle || '' }
      : kind === 'bill'
        ? { title: 'Виписав(ла):', name: org?.signatory || org?.fullName || org?.title || '' }
        : kind === 'inventory' || kind === 'writeOff' || kind === 'income'
          ? { title: 'Комірник / відповідальний:', name: org?.signatory || '' }
          : { title: 'Відпустив(ла):', name: org?.signatory || org?.fullName || org?.title || '' }

  const rightSig =
    kind === 'incoming'
      ? { title: 'Прийняв(ла):', name: org?.signatory || org?.fullName || org?.title || '' }
      : kind === 'bill'
        ? null
        : kind === 'inventory' || kind === 'writeOff' || kind === 'income'
          ? { title: 'Затвердив(ла) керівник:', name: org?.fullName || org?.title || '' }
          : { title: 'Отримав(ла):', name: doc.partnerTitle || '' }

  const printedNow = new Intl.DateTimeFormat('uk-UA', { dateStyle: 'short', timeStyle: 'short' }).format(new Date())

  const html = `<!doctype html>
<html lang="uk">
<head>
<meta charset="utf-8" />
<title>${esc(titles[kind])}</title>
<style>${PRINT_STYLES}</style>
</head>
<body>
  <header class="doc-header">
    <div>
      <h1 class="doc-title">${esc(titles[kind])}</h1>
      <p class="doc-subtitle">від ${esc(dateStr)} р.</p>
    </div>
    ${qrSvg ? `<div class="qr-box">${qrSvg}<div class="qr-caption">QR для оплати<br/>(НБУ · Приват24 / mono)</div></div>` : ''}
  </header>

  <table class="parties"><tbody>${partiesRows}</tbody></table>

  ${kind === 'bill' ? `<div class="note-box"><strong>Призначення платежу:</strong> ${esc(paymentPurpose)}</div>` : ''}

  <table class="items">
    <thead>${tableHeader}</thead>
    <tbody>${tableRows || `<tr><td colspan="${isInventory ? 8 : 7}" class="center">Позицій немає</td></tr>`}</tbody>
  </table>

  <div class="totals">
    <div class="totals-row"><span>Всього (${esc(vatNote)}):</span><strong>${fmtMoney(amountNum)} грн</strong></div>
    <div class="words">
      Всього найменувань: <strong>${lines.length}</strong>, на суму <strong>${fmtMoney(amountNum)} грн</strong><br/>
      <strong>${esc(uahInWords(amountNum))}</strong> (${esc(vatNote)})
    </div>
  </div>

  <div class="signatures">
    <div class="sig-col">
      <div><strong>${esc(leftSig.title)}</strong></div>
      <div class="sig-line"></div>
      <div class="sig-hint"><span>підпис</span><span>${esc(leftSig.name)}</span></div>
    </div>
    ${rightSig ? `<div class="sig-col">
      <div><strong>${esc(rightSig.title)}</strong></div>
      <div class="sig-line"></div>
      <div class="sig-hint"><span>підпис</span><span>${esc(rightSig.name)}</span></div>
    </div>` : ''}
  </div>

  <div class="stamp">Сформовано в системі Poli-Valko · ${esc(printedNow)}</div>
</body>
</html>`

  printHtmlDocument(html)
}

export function printPartnerReconciliationAct(params: {
  partnerTitle: string
  org: OrganizationRequisitesRow | null
  periodLabel: string
  rows: Array<{ day: string; title: string; debit: number; credit: number }>
  openingBalance?: number
}): void {
  const { partnerTitle, org, periodLabel, rows, openingBalance = 0 } = params
  let totalDebit = 0
  let totalCredit = 0
  for (const r of rows) {
    totalDebit += r.debit
    totalCredit += r.credit
  }
  const closing = openingBalance + totalDebit - totalCredit
  const printedNow = new Intl.DateTimeFormat('uk-UA', { dateStyle: 'short', timeStyle: 'short' }).format(new Date())

  const html = `<!doctype html>
<html lang="uk">
<head>
<meta charset="utf-8" />
<title>Акт звірки · ${esc(partnerTitle)}</title>
<style>${PRINT_STYLES}</style>
</head>
<body>
  <header class="doc-header">
    <div>
      <h1 class="doc-title">Акт звірки взаєморозрахунків</h1>
      <p class="doc-subtitle">Період: ${esc(periodLabel)}</p>
    </div>
  </header>

  <table class="parties"><tbody>
    <tr><td class="label">Організація:</td><td>${renderOrgBlock(org, 'Poli-Valko')}</td></tr>
    <tr><td class="label">Контрагент:</td><td><strong>${esc(partnerTitle)}</strong></td></tr>
  </tbody></table>

  <table class="items">
    <thead>
      <tr>
        <th style="width:82px">Дата</th>
        <th>Документ / операція</th>
        <th class="num" style="width:105px">Дебет (відвантаж.), грн</th>
        <th class="num" style="width:105px">Кредит (прихід/опл.), грн</th>
      </tr>
    </thead>
    <tbody>
      ${rows.map((r) => `<tr>
        <td>${esc(fmtDateUk(r.day))}</td>
        <td>${esc(r.title)}</td>
        <td class="num">${r.debit ? fmtMoney(r.debit) : '—'}</td>
        <td class="num">${r.credit ? fmtMoney(r.credit) : '—'}</td>
      </tr>`).join('')}
      <tr>
        <td colspan="2"><strong>Обороти за період</strong></td>
        <td class="num"><strong>${fmtMoney(totalDebit)}</strong></td>
        <td class="num"><strong>${fmtMoney(totalCredit)}</strong></td>
      </tr>
    </tbody>
  </table>

  <div class="totals">
    <div class="words">
      Кінцеве сальдо: <strong>${fmtMoney(Math.abs(closing))} грн</strong>
      (${closing > 0 ? 'на користь організації' : closing < 0 ? 'на користь контрагента' : 'заборгованість відсутня'}).<br/>
      <strong>${esc(uahInWords(Math.abs(closing)))}</strong>
    </div>
  </div>

  <div class="signatures">
    <div class="sig-col">
      <div><strong>Від організації:</strong></div>
      <div class="sig-line"></div>
      <div class="sig-hint"><span>підпис</span><span>${esc(org?.signatory || org?.fullName || org?.title || '')}</span></div>
    </div>
    <div class="sig-col">
      <div><strong>Від контрагента:</strong></div>
      <div class="sig-line"></div>
      <div class="sig-hint"><span>підпис</span><span>${esc(partnerTitle)}</span></div>
    </div>
  </div>

  <div class="stamp">Сформовано в системі Poli-Valko · ${esc(printedNow)}</div>
</body>
</html>`

  printHtmlDocument(html)
}
