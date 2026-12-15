import { ProductMeta } from '@/shared/ui/ProductCode'
import { ActionIcon, Button, Checkbox, Group, NumberInput, Select, Stack, Switch, Table, Text } from '@mantine/core'
import { IconBarcode, IconMinus, IconPlus, IconPrinter } from '@tabler/icons-react'
import { useMemo, useState } from 'react'
import { printHtmlDocument, renderBarcodeSvg } from '@/shared/lib/barcodes'
import { AppEditorModal } from './AppEditorModal'
import { MetricLabel } from './MetricCard'

export type LabelPrintItem = {
  productId?: string | null
  internalCode?: string | null
  article?: string | null
  id: string
  name: string
  sku: string
  barcode: string | null
  price: number | null
  oldPrice?: number | null
  unit?: string | null
  quantity: number
}

function labelArticle(item: LabelPrintItem) {
  const article = item.article === undefined ? item.sku : item.article
  return article && article !== item.internalCode ? article.trim() : ''
}

type LabelFormatKey =
  | 'blister-25x38'
  | 'shelf-50x46'
  | 'shelf-90x50'
  | 'showcase-a6-lg'
  | 'showcase-a6-md'
  | 'a4-3x8'
  | 'a4-4x10'
  | '58x40'
  | '58x30'
  | '40x25'
  | '30x20'

type LabelFormatDef = {
  value: LabelFormatKey
  label: string
  group: 'Цінники Poli-Valko (A4)' | 'Поличні A4' | 'Термоетикетки (Xprinter)'
  kind: 'classic-blister' | 'classic-shelf' | 'classic-a6' | 'a4' | 'thermal'
  widthMm: number
  heightMm: number
  cols?: number
  rows?: number
}

const FORMAT_STORAGE_KEY = 'polivalko.labelFormat'
const DEFAULT_FORMAT: LabelFormatKey = 'blister-25x38'

const FORMAT_OPTIONS: readonly LabelFormatDef[] = [
  {
    value: 'blister-25x38',
    label: 'Блістер 25×38 мм (A4 · 7×7 = 49 шт)',
    group: 'Цінники Poli-Valko (A4)',
    kind: 'classic-blister',
    widthMm: 25,
    heightMm: 38,
    cols: 7,
    rows: 7,
  },
  {
    value: 'shelf-50x46',
    label: 'Поличний 50×46 мм (A4 · 4×6 = 24 шт)',
    group: 'Цінники Poli-Valko (A4)',
    kind: 'classic-shelf',
    widthMm: 50,
    heightMm: 46,
    cols: 4,
    rows: 6,
  },
  {
    value: 'shelf-90x50',
    label: 'Широкий поличний 90×50 мм (A4 · 2×5 = 10 шт)',
    group: 'Цінники Poli-Valko (A4)',
    kind: 'classic-shelf',
    widthMm: 90,
    heightMm: 50,
    cols: 2,
    rows: 5,
  },
  {
    value: 'showcase-a6-lg',
    label: 'Вітринний великий A6 · 99×139 мм (A4 · 2×2 = 4 шт · велика ціна)',
    group: 'Цінники Poli-Valko (A4)',
    kind: 'classic-a6',
    widthMm: 99,
    heightMm: 139,
    cols: 2,
    rows: 2,
  },
  {
    value: 'showcase-a6-md',
    label: 'Вітринний A6 · 99×139 мм (A4 · 2×2 = 4 шт · стандартна ціна)',
    group: 'Цінники Poli-Valko (A4)',
    kind: 'classic-a6',
    widthMm: 99,
    heightMm: 139,
    cols: 2,
    rows: 2,
  },
  {
    value: 'a4-3x8',
    label: 'Поличні цінники A4 (3×8 · 24 шт/арк.)',
    group: 'Поличні A4',
    kind: 'a4',
    widthMm: 64,
    heightMm: 34,
    cols: 3,
    rows: 8,
  },
  {
    value: 'a4-4x10',
    label: 'Етикетки зі штрихкодом A4 (4×10 · 40 шт/арк.)',
    group: 'Поличні A4',
    kind: 'a4',
    widthMm: 48,
    heightMm: 27,
    cols: 4,
    rows: 10,
  },
  {
    value: '58x40',
    label: 'Термоетикетка 58×40 мм (Xprinter)',
    group: 'Термоетикетки (Xprinter)',
    kind: 'thermal',
    widthMm: 58,
    heightMm: 40,
  },
  {
    value: '58x30',
    label: 'Термоетикетка 58×30 мм',
    group: 'Термоетикетки (Xprinter)',
    kind: 'thermal',
    widthMm: 58,
    heightMm: 30,
  },
  {
    value: '40x25',
    label: 'Термоетикетка 40×25 мм',
    group: 'Термоетикетки (Xprinter)',
    kind: 'thermal',
    widthMm: 40,
    heightMm: 25,
  },
  {
    value: '30x20',
    label: 'Мініетикетка 30×20 мм',
    group: 'Термоетикетки (Xprinter)',
    kind: 'thermal',
    widthMm: 30,
    heightMm: 20,
  },
]

const FORMAT_GROUPS = [
  'Цінники Poli-Valko (A4)',
  'Поличні A4',
  'Термоетикетки (Xprinter)',
] as const

const SELECT_FORMAT_DATA = FORMAT_GROUPS.map((group) => ({
  group,
  items: FORMAT_OPTIONS.filter((f) => f.group === group).map((f) => ({ value: f.value, label: f.label })),
}))

function loadInitialFormat(): LabelFormatKey {
  try {
    const saved = window.localStorage.getItem(FORMAT_STORAGE_KEY)
    if (saved && FORMAT_OPTIONS.some((f) => f.value === saved)) {
      return saved as LabelFormatKey
    }
  } catch {
    // ignore storage errors
  }
  return DEFAULT_FORMAT
}

function saveFormat(format: LabelFormatKey) {
  try {
    window.localStorage.setItem(FORMAT_STORAGE_KEY, format)
  } catch {
    // ignore storage errors
  }
}

function isClassicFormat(formatKey: LabelFormatKey): boolean {
  return (
    formatKey === 'blister-25x38' ||
    formatKey === 'shelf-50x46' ||
    formatKey === 'shelf-90x50' ||
    formatKey === 'showcase-a6-lg' ||
    formatKey === 'showcase-a6-md'
  )
}

function escapeHtml(value: string): string {
  return value.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/"/g, '&quot;')
}

function formatPriceUah(price: number | null): string {
  if (price === null || !Number.isFinite(price)) return ''
  return new Intl.NumberFormat('uk-UA', { minimumFractionDigits: 2, maximumFractionDigits: 2 }).format(price) + ' ₴'
}

function formatClassicPriceNumber(price: number): { text: string; digits: number } {
  const rounded = Math.round(price * 100) / 100
  const isWhole = Math.abs(rounded - Math.round(rounded)) < 0.001
  const text = isWhole ? String(Math.round(rounded)) : rounded.toFixed(2).replace('.', ',')
  const digits = text.replace(/\D/g, '').length
  return { text, digits }
}

function hasValidOldPrice(item: LabelPrintItem): boolean {
  return (
    item.price !== null &&
    Number.isFinite(item.price) &&
    item.oldPrice != null &&
    Number.isFinite(item.oldPrice) &&
    item.oldPrice > item.price
  )
}

function buildBlisterHtml(
  expanded: LabelPrintItem[],
  options: { showPrice: boolean; showSku: boolean },
): string {
  const cards = expanded
    .map((item) => {
      const nameSize = item.name.length > 52 ? '7.8pt' : '9pt'
      let priceHtml = ''
      if (options.showPrice && item.price !== null && Number.isFinite(item.price)) {
        const formatted = formatClassicPriceNumber(item.price)
        const numSize = formatted.digits >= 5 ? '11.5pt' : '13.5pt'
        const curSize = formatted.digits >= 5 ? '8pt' : '9pt'
        const oldHtml = hasValidOldPrice(item)
          ? `<div class="b-old">${escapeHtml(formatClassicPriceNumber(item.oldPrice!).text)}грн</div>`
          : ''
        priceHtml = `${oldHtml}<div class="b-price-line"><span class="b-num" style="font-size:${numSize}">${escapeHtml(formatted.text)}</span><span class="b-cur" style="font-size:${curSize}">грн</span></div>`
      }
      const skuHtml = options.showSku && labelArticle(item) ? `<div class="b-sku-text">Арт. ${escapeHtml(labelArticle(item))}</div>` : ''
      return `<table class="blister" cellspacing="0" cellpadding="0">
        <tbody>
          <tr class="b-name"><td><div class="b-name-text" style="font-size:${nameSize}">${escapeHtml(item.name)}</div></td></tr>
          <tr class="b-price"><td>${priceHtml}</td></tr>
          <tr class="b-sku"><td>${skuHtml}</td></tr>
        </tbody>
      </table>`
    })
    .join('')

  return `<!doctype html>
<html lang="uk">
<head>
<meta charset="utf-8" />
<title>Цінники Poli-Valko · Блістер 25×38 мм</title>
<style>
  @page { size: A4 portrait; margin: 5mm; }
  * { box-sizing: border-box; }
  html, body { margin: 0; padding: 0; font-family: 'Onest', Arial, sans-serif; color: #000; background: #fff; }
  .sheet {
    display: grid;
    grid-template-columns: repeat(7, 25mm);
    gap: 0;
    width: 175mm;
    margin: 0 auto;
  }
  .blister {
    width: 25mm;
    height: 38mm;
    border-collapse: collapse;
    table-layout: fixed;
    border: 0.3mm solid #000;
    border-radius: 0;
    background: #fff;
    break-inside: avoid;
    page-break-inside: avoid;
  }
  .blister td {
    text-align: center;
    vertical-align: middle;
    overflow: hidden;
  }
  .b-name td {
    height: 22mm;
    padding: 1mm;
    border-bottom: 0.3mm solid #000;
  }
  .b-name-text {
    font-size: 9pt;
    font-weight: 500;
    line-height: 1.08;
    text-align: center;
    display: -webkit-box;
    -webkit-line-clamp: 4;
    -webkit-box-orient: vertical;
    overflow: hidden;
    word-break: break-word;
  }
  .b-price td {
    height: 10.5mm;
    padding: 0.4mm 0.8mm;
    border-bottom: 0.3mm solid #000;
  }
  .b-old {
    font-size: 6.8pt;
    font-weight: 600;
    line-height: 1;
    text-decoration: line-through;
    color: #333;
    margin-bottom: 0.3mm;
  }
  .b-price-line {
    line-height: 1;
    white-space: nowrap;
  }
  .b-num {
    font-weight: 900;
    letter-spacing: -0.02em;
  }
  .b-cur {
    font-weight: 700;
  }
  .b-sku td {
    height: 5.5mm;
    padding: 0 0.8mm;
  }
  .b-sku-text {
    font-size: 7.5pt;
    font-weight: 700;
    line-height: 1;
    white-space: nowrap;
    overflow: hidden;
    text-overflow: ellipsis;
  }
</style>
</head>
<body><div class="sheet">${cards}</div></body>
</html>`
}

function buildShelfClassicHtml(
  expanded: LabelPrintItem[],
  variant: 'shelf-50x46' | 'shelf-90x50',
  options: { showPrice: boolean; showSku: boolean },
): string {
  const is50 = variant === 'shelf-50x46'
  const pageMargin = is50 ? '4mm' : '5mm'
  const cols = is50 ? 4 : 2
  const widthMm = is50 ? 50 : 90
  const heightMm = is50 ? 46 : 50
  const sheetWidthMm = cols * widthMm
  const leftMm = is50 ? 34 : 70
  const rightMm = is50 ? 16 : 20
  const nameRowMm = is50 ? 9 : 9.5
  const priceRowMm = is50 ? 15.5 : 16.5
  const footRowMm = is50 ? 21.5 : 24
  const barcodeHeightPx = is50 ? 55 : 60
  const barcodeHeightMm = is50 ? 18.5 : 20

  const cards = expanded
    .map((item) => {
      const code = (item.barcode?.trim() || item.sku.trim()).trim()
      const svg = code ? renderBarcodeSvg(code, { height: barcodeHeightPx, showText: false }) : ''
      const nameSize = is50
        ? item.name.length > 42
          ? '7.2pt'
          : '8.2pt'
        : item.name.length > 65
          ? '8.5pt'
          : '9.5pt'

      let priceHtml = ''
      if (options.showPrice && item.price !== null && Number.isFinite(item.price)) {
        const formatted = formatClassicPriceNumber(item.price)
        const numSize = is50
          ? formatted.digits >= 5
            ? '13pt'
            : '15pt'
          : formatted.digits >= 5
            ? '14pt'
            : '16.5pt'
        const oldHtml = hasValidOldPrice(item)
          ? `<div class="sh-old">${escapeHtml(formatClassicPriceNumber(item.oldPrice!).text)} грн</div>`
          : ''
        const prefixHtml = is50 ? '<span class="sh-prefix">Ціна: </span>' : ''
        priceHtml = `${oldHtml}<div class="sh-price-line">${prefixHtml}<span class="sh-num" style="font-size:${numSize}">${escapeHtml(formatted.text)} грн</span></div>`
      }

      const skuHtml = options.showSku && labelArticle(item) ? `<div class="sh-sku-text">Арт. ${escapeHtml(labelArticle(item))}</div>` : ''

      return `<table class="shelf-card" cellspacing="0" cellpadding="0">
        <colgroup><col style="width:${leftMm}mm" /><col style="width:${rightMm}mm" /></colgroup>
        <tbody>
          <tr class="sh-name"><td colspan="2"><div class="sh-name-text" style="font-size:${nameSize}">${escapeHtml(item.name)}</div></td></tr>
          <tr class="sh-price"><td colspan="2">${priceHtml}</td></tr>
          <tr class="sh-foot">
            <td class="sh-barcode"><div class="sh-barcode-wrap">${svg}</div></td>
            <td class="sh-sku">${skuHtml}</td>
          </tr>
        </tbody>
      </table>`
    })
    .join('')

  return `<!doctype html>
<html lang="uk">
<head>
<meta charset="utf-8" />
<title>Цінники Poli-Valko · Поличний ${widthMm}×${heightMm} мм</title>
<style>
  @page { size: A4 portrait; margin: ${pageMargin}; }
  * { box-sizing: border-box; }
  html, body { margin: 0; padding: 0; font-family: 'Onest', Arial, sans-serif; color: #000; background: #fff; }
  .sheet {
    display: grid;
    grid-template-columns: repeat(${cols}, ${widthMm}mm);
    gap: 0;
    width: ${sheetWidthMm}mm;
    margin: 0 auto;
  }
  .shelf-card {
    width: ${widthMm}mm;
    height: ${heightMm}mm;
    border-collapse: collapse;
    table-layout: fixed;
    border: 0.3mm solid #000;
    border-radius: 0;
    background: #fff;
    break-inside: avoid;
    page-break-inside: avoid;
  }
  .sh-name td {
    height: ${nameRowMm}mm;
    padding: ${is50 ? '0.8mm 1.5mm' : '1mm 2mm'};
    text-align: center;
    vertical-align: middle;
    border-bottom: 0.3mm solid #000;
    overflow: hidden;
  }
  .sh-name-text {
    font-weight: 700;
    line-height: ${is50 ? '1.08' : '1.1'};
    text-align: center;
    display: -webkit-box;
    -webkit-line-clamp: 2;
    -webkit-box-orient: vertical;
    overflow: hidden;
    word-break: break-word;
  }
  .sh-price td {
    height: ${priceRowMm}mm;
    padding: ${is50 ? '0.5mm 1.5mm' : '0.5mm 2mm'};
    text-align: center;
    vertical-align: middle;
    border-bottom: 0.3mm solid #000;
    overflow: hidden;
  }
  .sh-old {
    font-size: ${is50 ? '7.2pt' : '8.2pt'};
    font-weight: 600;
    line-height: 1;
    text-decoration: line-through;
    color: #333;
    margin-bottom: 0.6mm;
  }
  .sh-price-line {
    line-height: 1.05;
    white-space: nowrap;
  }
  .sh-prefix {
    font-size: 8pt;
    font-weight: 700;
  }
  .sh-num {
    font-weight: 900;
    letter-spacing: -0.02em;
  }
  .sh-foot td {
    height: ${footRowMm}mm;
    vertical-align: middle;
    overflow: hidden;
  }
  .sh-barcode {
    width: ${leftMm}mm;
    padding: ${is50 ? '1mm 1.5mm' : '1.5mm 4mm'};
    border-right: 0.3mm solid #000;
    text-align: center;
  }
  .sh-barcode-wrap {
    height: ${barcodeHeightMm}mm;
    width: 100%;
    display: flex;
    align-items: center;
    justify-content: center;
  }
  .sh-barcode-wrap svg {
    width: 100%;
    height: 100%;
  }
  .sh-sku {
    width: ${rightMm}mm;
    padding: ${is50 ? '0 1mm' : '0 1.5mm'};
    text-align: center;
  }
  .sh-sku-text {
    font-size: ${is50 ? '8pt' : '8.5pt'};
    font-weight: 700;
    line-height: 1.15;
    word-break: break-word;
  }
</style>
</head>
<body><div class="sheet">${cards}</div></body>
</html>`
}

function buildShowcaseA6Html(
  expanded: LabelPrintItem[],
  variant: 'showcase-a6-lg' | 'showcase-a6-md',
  options: { showPrice: boolean; showSku: boolean },
): string {
  const cards = expanded
    .map((item) => {
      const code = (item.barcode?.trim() || item.sku.trim()).trim()
      const svg = code ? renderBarcodeSvg(code, { height: 70, showText: false }) : ''
      const nameSize = item.name.length > 90 ? '18pt' : item.name.length > 50 ? '22pt' : '28pt'
      let priceHtml = ''
      if (options.showPrice && item.price !== null && Number.isFinite(item.price)) {
        const formatted = formatClassicPriceNumber(item.price)
        const numSize =
          variant === 'showcase-a6-lg'
            ? formatted.digits <= 3
              ? '76pt'
              : formatted.digits === 4
                ? '62pt'
                : '48pt'
            : formatted.digits >= 5
              ? '40pt'
              : '50pt'
        const curSize = variant === 'showcase-a6-lg' ? '30pt' : '24pt'
        const oldHtml = hasValidOldPrice(item)
          ? `<div class="s-old">${escapeHtml(formatClassicPriceNumber(item.oldPrice!).text)} грн</div>`
          : ''
        priceHtml = `${oldHtml}<div class="s-price-line"><span class="s-num" style="font-size:${numSize}">${escapeHtml(formatted.text)}</span><span class="s-cur" style="font-size:${curSize}"> грн</span></div>`
      }
      const skuHtml = options.showSku && labelArticle(item) ? `<div class="s-sku-text">Арт. ${escapeHtml(labelArticle(item))}</div>` : ''

      return `<table class="showcase" cellspacing="0" cellpadding="0">
        <colgroup><col style="width:49.5mm" /><col style="width:49.5mm" /></colgroup>
        <tbody>
          <tr class="s-name"><td colspan="2"><div class="s-name-text" style="font-size:${nameSize}">${escapeHtml(item.name)}</div></td></tr>
          <tr class="s-price"><td colspan="2">${priceHtml}</td></tr>
          <tr class="s-foot">
            <td class="s-barcode"><div class="s-barcode-wrap">${svg}</div></td>
            <td class="s-sku">${skuHtml}</td>
          </tr>
        </tbody>
      </table>`
    })
    .join('')

  return `<!doctype html>
<html lang="uk">
<head>
<meta charset="utf-8" />
<title>Цінники Poli-Valko · Вітринний A6 99×139 мм</title>
<style>
  @page { size: A4 portrait; margin: 5mm; }
  * { box-sizing: border-box; }
  html, body { margin: 0; padding: 0; font-family: 'Onest', Arial, sans-serif; color: #000; background: #fff; }
  .sheet {
    display: grid;
    grid-template-columns: repeat(2, 99mm);
    gap: 2mm;
    justify-content: center;
  }
  .showcase {
    width: 99mm;
    height: 139mm;
    border-collapse: collapse;
    table-layout: fixed;
    border: 0.35mm solid #000;
    border-radius: 0;
    background: #fff;
    break-inside: avoid;
    page-break-inside: avoid;
  }
  .s-name td {
    height: 61mm;
    padding: 4mm;
    text-align: center;
    vertical-align: middle;
    border-bottom: 0.35mm solid #000;
    overflow: hidden;
  }
  .s-name-text {
    font-weight: 700;
    line-height: 1.15;
    text-align: center;
    display: -webkit-box;
    -webkit-line-clamp: 5;
    -webkit-box-orient: vertical;
    overflow: hidden;
    word-break: break-word;
  }
  .s-price td {
    height: 48mm;
    padding: 2mm 4mm;
    text-align: center;
    vertical-align: middle;
    border-bottom: 0.35mm solid #000;
    overflow: hidden;
  }
  .s-old {
    font-size: 18pt;
    font-weight: 600;
    line-height: 1.1;
    text-decoration: line-through;
    color: #333;
    margin-bottom: 1.5mm;
  }
  .s-price-line {
    line-height: 1;
    white-space: nowrap;
  }
  .s-num {
    font-weight: 900;
    letter-spacing: -0.02em;
  }
  .s-cur {
    font-weight: 800;
  }
  .s-foot td {
    height: 30mm;
    vertical-align: middle;
    overflow: hidden;
  }
  .s-barcode {
    width: 49.5mm;
    padding: 2.5mm;
    border-right: 0.35mm solid #000;
    text-align: center;
  }
  .s-barcode-wrap {
    height: 24mm;
    width: 100%;
    display: flex;
    align-items: center;
    justify-content: center;
  }
  .s-barcode-wrap svg {
    width: 100%;
    height: 100%;
  }
  .s-sku {
    width: 49.5mm;
    padding: 0 4mm;
    text-align: left;
  }
  .s-sku-text {
    font-size: 14pt;
    font-weight: 700;
    line-height: 1.2;
    word-break: break-word;
  }
</style>
</head>
<body><div class="sheet">${cards}</div></body>
</html>`
}

function buildLabelHtml(
  items: Array<{ item: LabelPrintItem; copies: number }>,
  formatKey: LabelFormatKey,
  options: { showPrice: boolean; showSku: boolean; showShopName: boolean },
): string {
  const fmt = FORMAT_OPTIONS.find((f) => f.value === formatKey) ?? FORMAT_OPTIONS[0]
  const today = new Intl.DateTimeFormat('uk-UA').format(new Date())
  const expanded: LabelPrintItem[] = []
  for (const { item, copies } of items) {
    const count = Math.max(0, Math.min(500, Math.floor(copies)))
    for (let i = 0; i < count; i++) expanded.push(item)
  }

  if (formatKey === 'blister-25x38') {
    return buildBlisterHtml(expanded, options)
  }

  if (formatKey === 'shelf-50x46' || formatKey === 'shelf-90x50') {
    return buildShelfClassicHtml(expanded, formatKey, options)
  }

  if (formatKey === 'showcase-a6-lg' || formatKey === 'showcase-a6-md') {
    return buildShowcaseA6Html(expanded, formatKey, options)
  }

  const isSmall = fmt.heightMm <= 25

  if (fmt.kind === 'thermal') {
    const is58x40 = formatKey === '58x40'
    const thermalBarcodeHeight = fmt.heightMm <= 20 ? 22 : fmt.heightMm <= 25 ? 28 : fmt.heightMm <= 30 ? 34 : 44
    const thermalCards = expanded
      .map((item) => {
        const code = (item.barcode?.trim() || item.sku.trim()).trim()
        const svg = code ? renderBarcodeSvg(code, { height: thermalBarcodeHeight, showText: false }) : ''
        const formattedPrice =
          options.showPrice && item.price !== null && Number.isFinite(item.price)
            ? formatClassicPriceNumber(item.price)
            : null
        const priceSize =
          fmt.heightMm <= 20
            ? '9.5pt'
            : isSmall
              ? '11pt'
              : is58x40
                ? formattedPrice && formattedPrice.digits >= 5
                  ? '12.5pt'
                  : '14.5pt'
                : '12.5pt'
        return `<article class="t-label">
          ${options.showShopName && !isSmall ? '<div class="t-shop">POLI-VALKO</div>' : ''}
          <div class="t-name">${escapeHtml(item.name)}</div>
          <div class="t-barcode-block">
            ${svg ? `<div class="t-bars">${svg}</div>` : ''}
            ${options.showSku && code ? `<div class="t-code">${escapeHtml(code)}</div>` : ''}
          </div>
          ${formattedPrice ? `<div class="t-price" style="font-size:${priceSize}">${escapeHtml(formattedPrice.text)} грн</div>` : ''}
        </article>`
      })
      .join('')

    return `<!doctype html>
<html lang="uk">
<head>
<meta charset="utf-8" />
<title>Друк етикеток ${fmt.widthMm}×${fmt.heightMm}</title>
<style>
  @page { size: ${fmt.widthMm}mm ${fmt.heightMm}mm; margin: 0; }
  * { box-sizing: border-box; }
  html, body { margin: 0; padding: 0; font-family: 'Onest', Arial, sans-serif; color: #000; background: #fff; }
  .t-label {
    width: ${fmt.widthMm}mm;
    height: ${fmt.heightMm}mm;
    padding: ${isSmall ? '1mm 1.5mm' : '1.6mm 2.2mm'};
    display: flex;
    flex-direction: column;
    justify-content: space-between;
    align-items: center;
    text-align: center;
    overflow: hidden;
    page-break-after: always;
    break-after: page;
  }
  .t-label:last-child { page-break-after: auto; break-after: auto; }
  .t-shop { font-size: 6pt; font-weight: 700; letter-spacing: 0.05em; color: #333; line-height: 1; }
  .t-name {
    width: 100%;
    font-size: ${fmt.heightMm <= 20 ? '6.5pt' : isSmall ? '7.5pt' : is58x40 ? '8.8pt' : '8pt'};
    font-weight: 800;
    line-height: 1.12;
    text-align: center;
    display: -webkit-box;
    -webkit-line-clamp: ${is58x40 ? 3 : 2};
    -webkit-box-orient: vertical;
    overflow: hidden;
    word-break: break-word;
  }
  .t-barcode-block {
    width: 100%;
    display: flex;
    flex-direction: column;
    align-items: center;
    gap: 0.35mm;
  }
  .t-bars {
    width: 100%;
    height: ${fmt.heightMm <= 20 ? '7.5mm' : isSmall ? '9.5mm' : is58x40 ? '13.5mm' : '11mm'};
    display: flex;
    align-items: center;
    justify-content: center;
  }
  .t-bars svg { width: 100%; height: 100%; }
  .t-code {
    font-size: ${isSmall ? '6.5pt' : '8pt'};
    font-weight: 700;
    line-height: 1;
    letter-spacing: 0.03em;
    text-align: center;
  }
  .t-price {
    width: 100%;
    font-weight: 900;
    line-height: 1;
    letter-spacing: -0.02em;
    text-align: center;
    white-space: nowrap;
  }
</style>
</head>
<body>${thermalCards}</body>
</html>`
  }

  const barcodeHeight = fmt.heightMm <= 27 ? 28 : 36

  const renderCard = (item: LabelPrintItem) => {
    const code = (item.barcode?.trim() || item.sku.trim()).trim()
    const svg = code ? renderBarcodeSvg(code, { height: barcodeHeight, showText: true }) : ''
    const priceStr = options.showPrice && item.price !== null ? formatPriceUah(item.price) : ''
    const unitStr = item.unit ? ` / ${escapeHtml(item.unit)}` : ''

    if (formatKey === 'a4-3x8') {
      return `<article class="label label-shelf">
        <div class="shelf-head">
          ${options.showShopName ? '<span class="shop">POLI-VALKO</span>' : '<span></span>'}
          ${options.showSku && labelArticle(item) ? `<span class="sku">Арт. ${escapeHtml(labelArticle(item))}</span>` : ''}
        </div>
        <div class="name">${escapeHtml(item.name)}</div>
        <div class="shelf-bottom">
          <div class="barcode">${svg}</div>
          <div class="price-box">
            ${priceStr ? `<div class="price">${escapeHtml(priceStr)}</div><div class="unit">${unitStr ? `ціна${unitStr}` : today}</div>` : `<div class="unit">${today}</div>`}
          </div>
        </div>
      </article>`
    }

    return `<article class="label ${isSmall ? 'label-compact' : ''}">
      <div class="top-row">
        ${options.showShopName && !isSmall ? '<span class="shop">POLI-VALKO</span>' : ''}
        ${options.showSku && labelArticle(item) ? `<span class="sku">${escapeHtml(labelArticle(item))}</span>` : ''}
      </div>
      <div class="name">${escapeHtml(item.name)}</div>
      ${priceStr ? `<div class="price">${escapeHtml(priceStr)}${unitStr ? `<span class="unit">${unitStr}</span>` : ''}</div>` : ''}
      <div class="barcode">${svg}</div>
    </article>`
  }

  return `<!doctype html>
<html lang="uk">
<head>
<meta charset="utf-8" />
<title>Друк цінників A4</title>
<style>
  @page { size: A4 portrait; margin: 8mm; }
  * { box-sizing: border-box; }
  html, body { margin: 0; padding: 0; font-family: 'Onest', Arial, sans-serif; color: #000; background: #fff; }
  .sheet {
    display: grid;
    grid-template-columns: repeat(${fmt.cols ?? 3}, 1fr);
    gap: 2mm;
  }
  .label {
    height: ${fmt.heightMm}mm;
    border: 0.3mm dashed #777;
    padding: 2mm 2.5mm;
    display: flex;
    flex-direction: column;
    justify-content: space-between;
    overflow: hidden;
    break-inside: avoid;
    page-break-inside: avoid;
  }
  .top-row, .shelf-head { display: flex; justify-content: space-between; align-items: center; font-size: 6.8pt; color: #333; }
  .shop { font-weight: 700; letter-spacing: 0.04em; }
  .sku { font-family: ui-monospace, monospace; }
  .name {
    font-size: ${formatKey === 'a4-3x8' ? '8.5pt' : '7.5pt'};
    font-weight: 600;
    line-height: 1.18;
    display: -webkit-box;
    -webkit-line-clamp: 2;
    -webkit-box-orient: vertical;
    overflow: hidden;
  }
  .shelf-bottom { display: flex; align-items: flex-end; justify-content: space-between; gap: 2mm; }
  .shelf-bottom .barcode { width: 32mm; height: 13mm; flex: 0 0 auto; }
  .price-box { text-align: right; flex: 1 1 auto; }
  .price { font-size: ${formatKey === 'a4-3x8' ? '14pt' : '10.5pt'}; font-weight: 800; line-height: 1.05; }
  .unit { font-size: 6.5pt; color: #444; }
  .barcode { width: 100%; height: 11mm; }
  .barcode svg { width: 100%; height: 100%; }
</style>
</head>
<body><div class="sheet">${expanded.map(renderCard).join('')}</div></body>
</html>`
}

function LabelPreview({
  item,
  format,
  showPrice,
  showSku,
  showShopName,
  barcodeSvg,
  barcodeNoTextSvg,
}: {
  item: LabelPrintItem
  format: LabelFormatKey
  showPrice: boolean
  showSku: boolean
  showShopName: boolean
  barcodeSvg: string
  barcodeNoTextSvg: string
}) {
  if (format === 'blister-25x38') {
    const formatted = item.price !== null && Number.isFinite(item.price) ? formatClassicPriceNumber(item.price) : null
    const showOld = hasValidOldPrice(item)
    return (
      <div
        style={{
          width: 142,
          height: 216,
          background: '#fff',
          color: '#000',
          border: '1.5px solid #000',
          display: 'grid',
          gridTemplateRows: '125px 60px 31px',
          fontFamily: "'Onest', Arial, sans-serif",
        }}
      >
        <div
          style={{
            borderBottom: '1.5px solid #000',
            padding: '6px',
            display: 'flex',
            alignItems: 'center',
            justifyContent: 'center',
            textAlign: 'center',
            fontSize: item.name.length > 52 ? 12 : 13.5,
            fontWeight: 500,
            lineHeight: 1.12,
            overflow: 'hidden',
          }}
        >
          <span
            style={{
              display: '-webkit-box',
              WebkitLineClamp: 4,
              WebkitBoxOrient: 'vertical',
              overflow: 'hidden',
              wordBreak: 'break-word',
            }}
          >
            {item.name}
          </span>
        </div>
        <div
          style={{
            borderBottom: '1.5px solid #000',
            padding: '2px 4px',
            display: 'flex',
            flexDirection: 'column',
            alignItems: 'center',
            justifyContent: 'center',
            lineHeight: 1,
          }}
        >
          {showPrice && formatted ? (
            <>
              {showOld ? (
                <span style={{ fontSize: 10.5, fontWeight: 600, textDecoration: 'line-through', color: '#444', marginBottom: 2 }}>
                  {formatClassicPriceNumber(item.oldPrice!).text}грн
                </span>
              ) : null}
              <span style={{ whiteSpace: 'nowrap' }}>
                <strong style={{ fontSize: formatted.digits >= 5 ? 18 : 22, fontWeight: 900, letterSpacing: '-0.02em' }}>
                  {formatted.text}
                </strong>
                <span style={{ fontSize: formatted.digits >= 5 ? 12 : 13.5, fontWeight: 700 }}>грн</span>
              </span>
            </>
          ) : null}
        </div>
        <div
          style={{
            padding: '0 6px',
            display: 'flex',
            alignItems: 'center',
            justifyContent: 'center',
            fontSize: 11.5,
            fontWeight: 700,
            whiteSpace: 'nowrap',
            overflow: 'hidden',
            textOverflow: 'ellipsis',
          }}
        >
          {showSku && labelArticle(item) ? `Арт. ${labelArticle(item)}` : ''}
        </div>
      </div>
    )
  }

  if (format === 'shelf-50x46' || format === 'shelf-90x50') {
    const is50 = format === 'shelf-50x46'
    const formatted = item.price !== null && Number.isFinite(item.price) ? formatClassicPriceNumber(item.price) : null
    const showOld = hasValidOldPrice(item)
    const numFontSize = formatted
      ? is50
        ? formatted.digits >= 5
          ? 18
          : 21
        : formatted.digits >= 5
          ? 20
          : 23
      : 20

    return (
      <div
        style={{
          width: is50 ? 200 : 306,
          height: is50 ? 184 : 170,
          background: '#fff',
          color: '#000',
          border: '1.5px solid #000',
          display: 'grid',
          gridTemplateRows: is50 ? '36px 62px 86px' : '32px 56px 82px',
          fontFamily: "'Onest', Arial, sans-serif",
        }}
      >
        <div
          style={{
            borderBottom: '1.5px solid #000',
            padding: is50 ? '3px 6px' : '4px 8px',
            display: 'flex',
            alignItems: 'center',
            justifyContent: 'center',
            textAlign: 'center',
            fontSize: is50 ? (item.name.length > 42 ? 10 : 11.5) : item.name.length > 65 ? 11.5 : 13,
            fontWeight: 700,
            lineHeight: 1.08,
            overflow: 'hidden',
          }}
        >
          <span
            style={{
              display: '-webkit-box',
              WebkitLineClamp: 2,
              WebkitBoxOrient: 'vertical',
              overflow: 'hidden',
              wordBreak: 'break-word',
            }}
          >
            {item.name}
          </span>
        </div>
        <div
          style={{
            borderBottom: '1.5px solid #000',
            padding: '2px 6px',
            display: 'flex',
            flexDirection: 'column',
            alignItems: 'center',
            justifyContent: 'center',
            lineHeight: 1.05,
          }}
        >
          {showPrice && formatted ? (
            <>
              {showOld ? (
                <span style={{ fontSize: is50 ? 10 : 11, fontWeight: 600, textDecoration: 'line-through', color: '#444', marginBottom: 2 }}>
                  {formatClassicPriceNumber(item.oldPrice!).text} грн
                </span>
              ) : null}
              <span style={{ whiteSpace: 'nowrap' }}>
                {is50 ? <span style={{ fontSize: 11.5, fontWeight: 700 }}>Ціна: </span> : null}
                <strong style={{ fontSize: numFontSize, fontWeight: 900, letterSpacing: '-0.02em' }}>
                  {formatted.text} грн
                </strong>
              </span>
            </>
          ) : null}
        </div>
        <div style={{ display: 'grid', gridTemplateColumns: is50 ? '68% 32%' : '78% 22%', height: '100%' }}>
          <div
            style={{
              borderRight: '1.5px solid #000',
              padding: is50 ? '4px 6px' : '5px 12px',
              display: 'flex',
              alignItems: 'center',
              justifyContent: 'center',
              overflow: 'hidden',
            }}
          >
            {barcodeNoTextSvg ? (
              <div style={{ width: '100%', height: is50 ? 68 : 66 }} dangerouslySetInnerHTML={{ __html: barcodeNoTextSvg }} />
            ) : (
              <Text size="xs" c="dimmed" ta="center">Штрихкод</Text>
            )}
          </div>
          <div
            style={{
              padding: '0 4px',
              display: 'flex',
              alignItems: 'center',
              justifyContent: 'center',
              textAlign: 'center',
              fontSize: is50 ? 11 : 11.5,
              fontWeight: 700,
              lineHeight: 1.15,
              wordBreak: 'break-word',
            }}
          >
            {showSku && labelArticle(item) ? `Арт. ${labelArticle(item)}` : ''}
          </div>
        </div>
      </div>
    )
  }

  if (format === 'showcase-a6-lg' || format === 'showcase-a6-md') {
    const formatted = item.price !== null && Number.isFinite(item.price) ? formatClassicPriceNumber(item.price) : null
    const showOld = hasValidOldPrice(item)
    const isLarge = format === 'showcase-a6-lg'
    const numFontSize = formatted
      ? isLarge
        ? formatted.digits <= 3
          ? 44
          : formatted.digits === 4
            ? 36
            : 28
        : formatted.digits >= 5
          ? 24
          : 30
      : 30
    const curFontSize = isLarge ? 18 : 15

    return (
      <div
        style={{
          width: 230,
          height: 323,
          background: '#fff',
          color: '#000',
          border: '1.5px solid #000',
          display: 'grid',
          gridTemplateRows: '142px 111px 70px',
          fontFamily: "'Onest', Arial, sans-serif",
        }}
      >
        <div
          style={{
            borderBottom: '1.5px solid #000',
            padding: '10px',
            display: 'flex',
            alignItems: 'center',
            justifyContent: 'center',
            textAlign: 'center',
            fontSize: item.name.length > 90 ? 12 : item.name.length > 50 ? 14 : 17,
            fontWeight: 700,
            lineHeight: 1.15,
            overflow: 'hidden',
          }}
        >
          <span
            style={{
              display: '-webkit-box',
              WebkitLineClamp: 5,
              WebkitBoxOrient: 'vertical',
              overflow: 'hidden',
              wordBreak: 'break-word',
            }}
          >
            {item.name}
          </span>
        </div>
        <div
          style={{
            borderBottom: '1.5px solid #000',
            padding: '6px 8px',
            display: 'flex',
            flexDirection: 'column',
            alignItems: 'center',
            justifyContent: 'center',
            lineHeight: 1,
          }}
        >
          {showPrice && formatted ? (
            <>
              {showOld ? (
                <span style={{ fontSize: 13, fontWeight: 600, textDecoration: 'line-through', color: '#444', marginBottom: 4 }}>
                  {formatClassicPriceNumber(item.oldPrice!).text} грн
                </span>
              ) : null}
              <span style={{ whiteSpace: 'nowrap' }}>
                <strong style={{ fontSize: numFontSize, fontWeight: 900, letterSpacing: '-0.02em' }}>
                  {formatted.text}
                </strong>
                <span style={{ fontSize: curFontSize, fontWeight: 800 }}> грн</span>
              </span>
            </>
          ) : null}
        </div>
        <div style={{ display: 'grid', gridTemplateColumns: '1fr 1fr', height: '100%' }}>
          <div
            style={{
              borderRight: '1.5px solid #000',
              padding: 6,
              display: 'flex',
              alignItems: 'center',
              justifyContent: 'center',
              overflow: 'hidden',
            }}
          >
            {barcodeNoTextSvg ? (
              <div style={{ width: '100%', height: 54 }} dangerouslySetInnerHTML={{ __html: barcodeNoTextSvg }} />
            ) : (
              <Text size="xs" c="dimmed" ta="center">Штрихкод</Text>
            )}
          </div>
          <div
            style={{
              padding: '0 8px',
              display: 'flex',
              alignItems: 'center',
              fontSize: 12,
              fontWeight: 700,
              wordBreak: 'break-word',
            }}
          >
            {showSku && labelArticle(item) ? `Арт. ${labelArticle(item)}` : ''}
          </div>
        </div>
      </div>
    )
  }

  if (format === '58x40' || format === '58x30' || format === '40x25' || format === '30x20') {
    const is58x40 = format === '58x40'
    const isSmall = format === '40x25' || format === '30x20'
    const code = (item.barcode?.trim() || item.sku.trim()).trim()
    const formatted = item.price !== null && Number.isFinite(item.price) ? formatClassicPriceNumber(item.price) : null
    const dims =
      format === '58x40'
        ? { w: 260, h: 180 }
        : format === '58x30'
          ? { w: 260, h: 138 }
          : format === '40x25'
            ? { w: 224, h: 140 }
            : { w: 196, h: 132 }

    return (
      <div
        style={{
          width: dims.w,
          height: dims.h,
          padding: isSmall ? '7px 10px' : '9px 12px',
          borderRadius: 6,
          background: '#fff',
          color: '#000',
          border: '1px solid #bbb',
          display: 'flex',
          flexDirection: 'column',
          justifyContent: 'space-between',
          alignItems: 'center',
          textAlign: 'center',
          fontFamily: "'Onest', Arial, sans-serif",
        }}
      >
        {showShopName && !isSmall ? (
          <div style={{ fontSize: 9, fontWeight: 700, letterSpacing: '0.05em', color: '#444', lineHeight: 1 }}>
            POLI-VALKO
          </div>
        ) : null}
        <div
          style={{
            width: '100%',
            fontSize: format === '30x20' ? 10 : isSmall ? 11 : is58x40 ? 12.5 : 11.5,
            fontWeight: 800,
            lineHeight: 1.12,
            display: '-webkit-box',
            WebkitLineClamp: is58x40 ? 3 : 2,
            WebkitBoxOrient: 'vertical',
            overflow: 'hidden',
            wordBreak: 'break-word',
          }}
        >
          {item.name}
        </div>
        <div style={{ width: '100%', display: 'flex', flexDirection: 'column', alignItems: 'center', gap: 2 }}>
          {barcodeNoTextSvg ? (
            <div style={{ width: '100%', height: is58x40 ? 52 : isSmall ? 36 : 42 }} dangerouslySetInnerHTML={{ __html: barcodeNoTextSvg }} />
          ) : (
            <Text size="xs" c="dimmed" ta="center">Немає штрихкоду / артикулу</Text>
          )}
          {showSku && code ? (
            <div style={{ fontSize: isSmall ? 10 : 12, fontWeight: 700, lineHeight: 1, letterSpacing: '0.03em' }}>
              {code}
            </div>
          ) : null}
        </div>
        {showPrice && formatted ? (
          <div
            style={{
              fontSize: format === '30x20' ? 14 : isSmall ? 16 : is58x40 ? 22 : 18,
              fontWeight: 900,
              lineHeight: 1,
              letterSpacing: '-0.02em',
              whiteSpace: 'nowrap',
            }}
          >
            {formatted.text} грн
          </div>
        ) : null}
      </div>
    )
  }

  return (
    <div
      style={{
        width: 240,
        padding: '10px 12px',
        borderRadius: 8,
        background: 'white',
        border: '1px dashed #999',
        display: 'flex',
        flexDirection: 'column',
        gap: 4,
      }}
    >
      <div style={{ display: 'flex', justifyContent: 'space-between', fontSize: 10, color: '#555' }}>
        <span>{showShopName ? 'POLI-VALKO' : ''}</span>
        <span style={{ fontFamily: 'var(--font-money)' }}>{showSku ? labelArticle(item) : ''}</span>
      </div>
      <div style={{ fontSize: 12, fontWeight: 600, lineHeight: 1.25 }}>{item.name}</div>
      {showPrice && item.price !== null ? (
        <div style={{ fontSize: 16, fontWeight: 800, textAlign: 'right' }}>
          {formatPriceUah(item.price)}
        </div>
      ) : null}
      {barcodeSvg ? (
        <div style={{ height: 54 }} dangerouslySetInnerHTML={{ __html: barcodeSvg }} />
      ) : (
        <Text size="xs" c="dimmed" ta="center">Немає штрихкоду / артикулу</Text>
      )}
    </div>
  )
}

export function LabelPrintModal({
  opened,
  title = 'Друк етикеток і цінників',
  items,
  onClose,
}: {
  opened: boolean
  title?: string
  items: LabelPrintItem[]
  onClose: () => void
}) {
  const [format, setFormat] = useState<LabelFormatKey>(loadInitialFormat)
  const [showPrice, setShowPrice] = useState(true)
  const [showSku, setShowSku] = useState(true)
  const [showShopName, setShowShopName] = useState(false)
  const [counts, setCounts] = useState<Record<string, number>>(() =>
    Object.fromEntries(items.map((item) => [item.id, Math.max(1, Math.round(item.quantity || 1))])),
  )
  const [selected, setSelected] = useState<Record<string, boolean>>(() =>
    Object.fromEntries(items.map((item) => [item.id, true])),
  )

  const classic = isClassicFormat(format)

  const activeItems = useMemo(
    () =>
      items
        .filter((item) => selected[item.id] !== false)
        .map((item) => ({ item, copies: counts[item.id] ?? 1 }))
        .filter((entry) => entry.copies > 0),
    [items, selected, counts],
  )

  const totalLabels = activeItems.reduce((sum, entry) => sum + entry.copies, 0)
  const previewItem = activeItems[0]?.item ?? items[0]
  const previewCode = previewItem ? (previewItem.barcode?.trim() || previewItem.sku.trim()) : ''
  const previewSvg = useMemo(
    () => (previewCode ? renderBarcodeSvg(previewCode, { height: 34, showText: true }) : ''),
    [previewCode],
  )
  const previewNoTextSvg = useMemo(
    () => (previewCode ? renderBarcodeSvg(previewCode, { height: 70, showText: false }) : ''),
    [previewCode],
  )

  function handleFormatChange(val: string | null) {
    if (!val) return
    const next = val as LabelFormatKey
    setFormat(next)
    saveFormat(next)
  }

  function handlePrint() {
    if (totalLabels === 0) return
    const html = buildLabelHtml(activeItems, format, { showPrice, showSku, showShopName })
    printHtmlDocument(html)
  }

  return (
    <AppEditorModal
      opened={opened}
      size="wide"
      title={<MetricLabel icon={IconBarcode}>{title}</MetricLabel>}
      onClose={onClose}
      footer={
        <Group justify="space-between" w="100%">
          <Text size="sm" c="dimmed">
            Усього цінників / етикеток до друку: <strong>{totalLabels}</strong>
          </Text>
          <Group gap="xs">
            <Button variant="default" onClick={onClose}>
              Закрити
            </Button>
            <Button leftSection={<IconPrinter size={16} />} disabled={totalLabels === 0} onClick={handlePrint}>
              Друкувати ({totalLabels})
            </Button>
          </Group>
        </Group>
      }
    >
      <Stack gap="md">
        <Group align="end" gap="md" wrap="wrap">
          <Select
            label="Формат цінника / етикетки"
            style={{ flex: '1 1 320px' }}
            allowDeselect={false}
            checkIconPosition="right"
            comboboxProps={{ withinPortal: true, shadow: 'md', radius: 'md' }}
            value={format}
            data={SELECT_FORMAT_DATA}
            onChange={handleFormatChange}
          />
          <Group gap="md" pb={4}>
            <Switch label="Ціна" checked={showPrice} onChange={(e) => setShowPrice(e.currentTarget.checked)} />
            <Switch label="Артикул / підпис штрихкоду" checked={showSku} onChange={(e) => setShowSku(e.currentTarget.checked)} />
            {!classic ? (
              <Switch label="Poli-Valko" checked={showShopName} onChange={(e) => setShowShopName(e.currentTarget.checked)} />
            ) : null}
          </Group>
        </Group>

        {previewItem ? (
          <div
            style={{
              display: 'flex',
              justifyContent: 'center',
              padding: 16,
              borderRadius: 12,
              background: 'var(--app-ground)',
              border: '1px solid var(--app-line)',
            }}
          >
            <LabelPreview
              item={previewItem}
              format={format}
              showPrice={showPrice}
              showSku={showSku}
              showShopName={showShopName}
              barcodeSvg={previewSvg}
              barcodeNoTextSvg={previewNoTextSvg}
            />
          </div>
        ) : null}

        {items.length > 1 ? (
          <Group justify="space-between" gap="xs" wrap="wrap">
            <Text size="xs" c="dimmed">
              Оберіть товари й кількість копій (для товарів без штрихкоду друкується Code 128 за артикулом).
            </Text>
            <Group gap="xs">
              <Button
                size="compact-xs"
                variant="default"
                onClick={() => setCounts(Object.fromEntries(items.map((i) => [i.id, 1])))}
              >
                Усім по 1 шт
              </Button>
              <Button
                size="compact-xs"
                variant="default"
                onClick={() => setCounts(Object.fromEntries(items.map((i) => [i.id, Math.max(1, Math.round(i.quantity || 1))])))}
              >
                За кількістю в документі
              </Button>
            </Group>
          </Group>
        ) : (
          <Group gap="xs">
            <Text size="xs" c="dimmed">Швидко задати кількість:</Text>
            {[1, 4, 10, 20, 49].map((n) => (
              <Button
                key={n}
                size="compact-xs"
                variant={counts[items[0]?.id ?? ''] === n ? 'filled' : 'default'}
                onClick={() => items[0] && setCounts({ [items[0].id]: n })}
              >
                {n} шт
              </Button>
            ))}
          </Group>
        )}

        <Table striped highlightOnHover verticalSpacing="xs">
          <Table.Thead>
            <Table.Tr>
              {items.length > 1 ? <Table.Th style={{ width: 32 }} /> : null}
              <Table.Th>Товар</Table.Th>
              <Table.Th>Штрихкод</Table.Th>
              <Table.Th style={{ textAlign: 'right' }}>Ціна</Table.Th>
              <Table.Th style={{ width: 150, textAlign: 'right' }}>Копій</Table.Th>
            </Table.Tr>
          </Table.Thead>
          <Table.Tbody>
            {items.map((item) => {
              const checked = selected[item.id] !== false
              const qty = counts[item.id] ?? 1
              return (
                <Table.Tr key={item.id} style={{ opacity: checked ? 1 : 0.45 }}>
                  {items.length > 1 ? (
                    <Table.Td>
                      <Checkbox
                        aria-label={`Друкувати ${item.name}`}
                        checked={checked}
                        onChange={(e) => setSelected((prev) => ({ ...prev, [item.id]: e.currentTarget.checked }))}
                      />
                    </Table.Td>
                  ) : null}
                  <Table.Td>
                    <Text size="sm" fw={500}>{item.name}</Text>
                    <ProductMeta id={item.productId ?? item.id} code={item.internalCode} sku={labelArticle(item)} />
                  </Table.Td>
                  <Table.Td>
                    <Text size="xs" ff="monospace">
                      {item.barcode || (item.sku ? `${item.sku} (Code 128)` : '—')}
                    </Text>
                  </Table.Td>
                  <Table.Td style={{ textAlign: 'right', whiteSpace: 'nowrap' }}>
                    {item.price !== null ? formatPriceUah(item.price) : '—'}
                  </Table.Td>
                  <Table.Td>
                    <Group gap={4} justify="flex-end" wrap="nowrap">
                      <ActionIcon
                        size="sm"
                        variant="default"
                        aria-label="Зменшити кількість"
                        disabled={!checked || qty <= 0}
                        onClick={() => setCounts((prev) => ({ ...prev, [item.id]: Math.max(0, (prev[item.id] ?? 1) - 1) }))}
                      >
                        <IconMinus size={12} />
                      </ActionIcon>
                      <NumberInput
                        size="xs"
                        w={62}
                        min={0}
                        max={500}
                        hideControls
                        disabled={!checked}
                        value={qty}
                        onChange={(val) => setCounts((prev) => ({ ...prev, [item.id]: typeof val === 'number' ? val : 0 }))}
                      />
                      <ActionIcon
                        size="sm"
                        variant="default"
                        aria-label="Збільшити кількість"
                        disabled={!checked || qty >= 500}
                        onClick={() => setCounts((prev) => ({ ...prev, [item.id]: Math.min(500, (prev[item.id] ?? 1) + 1) }))}
                      >
                        <IconPlus size={12} />
                      </ActionIcon>
                    </Group>
                  </Table.Td>
                </Table.Tr>
              )
            })}
          </Table.Tbody>
        </Table>
      </Stack>
    </AppEditorModal>
  )
}
