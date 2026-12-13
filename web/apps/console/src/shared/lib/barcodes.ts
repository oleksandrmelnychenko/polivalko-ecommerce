
const EAN_L = ['0001101', '0011001', '0010011', '0111101', '0100011', '0110001', '0101111', '0111011', '0110111', '0001011']
const EAN_G = ['0100111', '0110011', '0011011', '0100001', '0011101', '0111001', '0000101', '0010001', '0001001', '0010111']
const EAN_R = ['1110010', '1100110', '1101100', '1000010', '1011100', '1001110', '1010000', '1000100', '1001000', '1110100']
const EAN_PARITY = [
  'LLLLLL', 'LLGLGG', 'LLGGLG', 'LLGGGL', 'LGLLGG',
  'LGGLLG', 'LGGGLL', 'LGLGLG', 'LGLGGL', 'LGGLGL',
]

// Code 128B patterns (values 0..106)
const CODE128_PATTERNS = [
  '212222', '222122', '222221', '121223', '121322', '131222', '122213', '122312', '132212', '221213',
  '221312', '231212', '112232', '122132', '122231', '113222', '123122', '123221', '223211', '221132',
  '221231', '213212', '223112', '312131', '311222', '321122', '321221', '312212', '322112', '322211',
  '212123', '212321', '232121', '111323', '131123', '131321', '112313', '132113', '132311', '211313',
  '231113', '231311', '112133', '112331', '132131', '113123', '113321', '133121', '313121', '211331',
  '231131', '213113', '213311', '213131', '311123', '311321', '331121', '312113', '312311', '332111',
  '314111', '221411', '431111', '111224', '111422', '121124', '121421', '141122', '141221', '112214',
  '112412', '122114', '122411', '142112', '142211', '241211', '221114', '413111', '241112', '134111',
  '111242', '121142', '121241', '114212', '124112', '124211', '411212', '421112', '421211', '212141',
  '214121', '412121', '111143', '111341', '131141', '114113', '114311', '411113', '411311', '113141',
  '114131', '311141', '411131', '211412', '211214', '211232', '2331112',
]

export function ean13CheckDigit(digits12: string): string {
  let sum = 0
  for (let i = 0; i < 12; i++) {
    const d = digits12.charCodeAt(i) - 48
    sum += i % 2 === 0 ? d : d * 3
  }
  return String((10 - (sum % 10)) % 10)
}

export function isValidEan13(code: string): boolean {
  const clean = code.trim()
  if (!/^\d{13}$/.test(clean)) return false
  return ean13CheckDigit(clean.slice(0, 12)) === clean[12]
}

/** Generates a valid internal store EAN-13 code (prefix 200) with proper GS1 check digit. */
export function generateInternalEan13(skuSeed?: string): string {
  const numericSeed = (skuSeed ?? '').replace(/\D/g, '')
  let body9: string
  if (numericSeed.length >= 4 && numericSeed.length <= 9) {
    body9 = numericSeed.padStart(9, '0')
  } else {
    const rand = Math.floor(100_000_000 + Math.random() * 899_999_999)
    body9 = String(rand)
  }
  const base12 = '200' + body9
  return base12 + ean13CheckDigit(base12)
}

function escapeXml(text: string): string {
  return text.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/"/g, '&quot;')
}

function renderEan13Svg(code: string, height: number, showText: boolean): string {
  const first = Number(code[0])
  const parity = EAN_PARITY[first]
  let bits = '101' // start guard
  for (let i = 0; i < 6; i++) {
    const digit = Number(code[i + 1])
    bits += parity[i] === 'L' ? EAN_L[digit] : EAN_G[digit]
  }
  bits += '01010' // center guard
  for (let i = 7; i < 13; i++) {
    bits += EAN_R[Number(code[i])]
  }
  bits += '101' // end guard

  const quietLeft = 10
  const quietRight = 7
  const totalWidth = quietLeft + bits.length + quietRight
  const guardHeight = height + (showText ? 6 : 0)
  const svgHeight = height + (showText ? 15 : 2)

  const rects: string[] = []
  for (let i = 0; i < bits.length; i++) {
    if (bits[i] !== '1') continue
    const isGuard = i < 3 || (i >= 45 && i < 50) || i >= 92
    const h = isGuard ? guardHeight : height
    rects.push(`<rect x="${quietLeft + i}" y="1" width="1" height="${h}" fill="#000"/>`)
  }

  const textLayer = showText
    ? `<g font-family="'JetBrains Mono', monospace" font-size="10.5" fill="#000" text-anchor="middle">
        <text x="5" y="${height + 13}">${code[0]}</text>
        <text x="${quietLeft + 24}" y="${height + 13}" letter-spacing="1.1">${code.slice(1, 7)}</text>
        <text x="${quietLeft + 71}" y="${height + 13}" letter-spacing="1.1">${code.slice(7, 13)}</text>
      </g>`
    : ''

  return `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 ${totalWidth} ${svgHeight}" width="100%" height="100%" preserveAspectRatio="xMidYMid meet" role="img" aria-label="Штрихкод ${escapeXml(code)}">
    <rect width="100%" height="100%" fill="#fff"/>
    ${rects.join('')}
    ${textLayer}
  </svg>`
}

function renderCode128Svg(raw: string, height: number, showText: boolean): string {
  const clean = raw
    .trim()
    .split('')
    .filter((ch) => {
      const code = ch.charCodeAt(0)
      return code >= 32 && code <= 126
    })
    .join('')
  if (!clean) return ''

  const values: number[] = [104] // Start B
  for (let i = 0; i < clean.length; i++) {
    values.push(clean.charCodeAt(i) - 32)
  }
  let checksum = values[0]
  for (let i = 1; i < values.length; i++) {
    checksum += values[i] * i
  }
  values.push(checksum % 103)
  values.push(106) // Stop

  const quiet = 10
  let x = quiet
  const rects: string[] = []
  for (const val of values) {
    const pattern = CODE128_PATTERNS[val]
    for (let i = 0; i < pattern.length; i++) {
      const w = Number(pattern[i])
      if (i % 2 === 0) {
        rects.push(`<rect x="${x}" y="1" width="${w}" height="${height}" fill="#000"/>`)
      }
      x += w
    }
  }
  const totalWidth = x + quiet
  const svgHeight = height + (showText ? 15 : 2)
  const textLayer = showText
    ? `<text x="${totalWidth / 2}" y="${height + 13}" font-family="'JetBrains Mono', monospace" font-size="10.5" fill="#000" text-anchor="middle">${escapeXml(clean)}</text>`
    : ''

  return `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 ${totalWidth} ${svgHeight}" width="100%" height="100%" preserveAspectRatio="xMidYMid meet" role="img" aria-label="Штрихкод ${escapeXml(clean)}">
    <rect width="100%" height="100%" fill="#fff"/>
    ${rects.join('')}
    ${textLayer}
  </svg>`
}

/** Renders a crisp vector SVG barcode: EAN-13 for valid 13-digit codes, Code 128B for any SKU/text. */
export function renderBarcodeSvg(code: string, options?: { height?: number; showText?: boolean }): string {
  const trimmed = code.trim()
  if (!trimmed) return ''
  const height = options?.height ?? 42
  const showText = options?.showText ?? true
  if (isValidEan13(trimmed)) {
    return renderEan13Svg(trimmed, height, showText)
  }
  return renderCode128Svg(trimmed, height, showText)
}

function toBase64UrlUtf8(input: string): string {
  const bytes = new TextEncoder().encode(input)
  let binary = ''
  for (const b of bytes) binary += String.fromCharCode(b)
  return btoa(binary).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '')
}

/**
 * Builds an official NBU payment QR URL (v002, UTF-8, UCT) scannable by Privat24, monobank, Oschad, etc.
 * Returns null if IBAN or recipient name is missing.
 */
export function buildNbuPaymentQrUrl(params: {
  recipientName: string
  iban: string
  taxId?: string | null
  amount: number
  purpose: string
}): string | null {
  const iban = params.iban.replace(/\s+/g, '').toUpperCase()
  const name = params.recipientName.trim()
  if (!iban || !name) return null
  const amountStr = Number.isFinite(params.amount) && params.amount > 0 ? `UAH${params.amount.toFixed(2)}` : ''
  const taxId = (params.taxId ?? '').replace(/\D/g, '')
  const purpose = params.purpose.trim().slice(0, 140)
  const payload = [
    'BCD',
    '002',
    '1',
    'UCT',
    '',
    name.slice(0, 70),
    iban,
    amountStr,
    taxId,
    '',
    '',
    purpose,
    '',
  ].join('\n')
  return `https://bank.gov.ua/qr/${toBase64UrlUtf8(payload)}`
}

export async function renderNbuPaymentQrSvg(params: {
  recipientName: string
  iban: string
  taxId?: string | null
  amount: number
  purpose: string
}): Promise<string | null> {
  const url = buildNbuPaymentQrUrl(params)
  if (!url) return null
  const { default: QRCode } = await import('qrcode')
  return QRCode.toString(url, { type: 'svg', margin: 1, errorCorrectionLevel: 'M' })
}

function collectFontFaceCss(): string {
  const rules: string[] = []
  try {
    for (const sheet of Array.from(document.styleSheets)) {
      let cssRules: CSSRuleList | undefined
      try {
        cssRules = sheet.cssRules
      } catch {
        continue
      }
      if (!cssRules) continue
      for (const rule of Array.from(cssRules)) {
        if (rule.type === CSSRule.FONT_FACE_RULE) {
          const text = rule.cssText
          if (/onest|jetbrains/i.test(text)) {
            rules.push(text)
          }
        }
      }
    }
  } catch {
    // Ignore cross-origin stylesheet errors
  }
  return rules.join('\n')
}

/** Prints a standalone HTML document via a hidden iframe (avoids browser popup blockers, waits for fonts & images). */
export function printHtmlDocument(html: string): void {
  const iframe = document.createElement('iframe')
  iframe.style.position = 'fixed'
  iframe.style.right = '0'
  iframe.style.bottom = '0'
  iframe.style.width = '0'
  iframe.style.height = '0'
  iframe.style.border = '0'
  iframe.setAttribute('aria-hidden', 'true')
  document.body.appendChild(iframe)

  const doc = iframe.contentDocument
  const win = iframe.contentWindow
  if (!doc || !win) {
    iframe.remove()
    return
  }

  let cleaned = false
  const cleanup = () => {
    if (cleaned) return
    cleaned = true
    window.setTimeout(() => iframe.remove(), 500)
  }

  const fontCss = collectFontFaceCss()
  const baseHref = window.location.origin + '/'
  const printCsp = `<meta http-equiv="Content-Security-Policy" content="default-src 'self' data:; img-src 'self' data: blob:; style-src 'unsafe-inline'; font-src 'self' data:; script-src 'none'; object-src 'none'; base-uri 'self'" />`
  const injectedHead = `${printCsp}<base href="${baseHref}" />${fontCss ? `<style>${fontCss}</style>` : ''}`
  const preparedHtml = html.includes('<head>')
    ? html.replace('<head>', () => `<head>${injectedHead}`)
    : html

  doc.open()
  doc.write(preparedHtml)
  doc.close()

  win.onafterprint = cleanup

  const triggerPrint = () => {
    try {
      win.focus()
      win.print()
    } finally {
      window.setTimeout(cleanup, 60_000)
    }
  }

  const waitImages = Array.from(doc.images).map((img) =>
    img.complete
      ? Promise.resolve()
      : new Promise<void>((resolve) => {
          img.onload = () => resolve()
          img.onerror = () => resolve()
        }),
  )
  const waitFonts = doc.fonts?.ready ?? Promise.resolve()

  Promise.race([
    Promise.all([waitFonts, ...waitImages]),
    new Promise<void>((resolve) => window.setTimeout(resolve, 1500)),
  ]).then(() => {
    window.setTimeout(triggerPrint, 80)
  })
}
