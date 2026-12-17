// Pure helpers for HID keyboard-wedge barcode scanners (USB / Bluetooth / 2.4GHz)
// and smart POS barcode / search query parsing. Kept DOM-free for Node unit tests.

// Ukrainian + Russian standard QWERTY physical key map -> Latin ASCII.
const CYRILLIC_TO_LATIN: Record<string, string> = {
  й: 'q',
  ц: 'w',
  у: 'e',
  к: 'r',
  е: 't',
  н: 'y',
  г: 'u',
  ш: 'i',
  щ: 'o',
  з: 'p',
  х: '[',
  ї: ']',
  ъ: ']',
  ф: 'a',
  і: 's',
  ы: 's',
  в: 'd',
  а: 'f',
  п: 'g',
  р: 'h',
  о: 'j',
  л: 'k',
  д: 'l',
  ж: ';',
  є: "'",
  э: "'",
  я: 'z',
  ч: 'x',
  с: 'c',
  м: 'v',
  и: 'b',
  т: 'n',
  ь: 'm',
  б: ',',
  ю: '.',
  ґ: '\\',
  ё: '`',
}

const LATIN_TO_UKRAINIAN: Record<string, string> = {
  q: 'й',
  w: 'ц',
  e: 'у',
  r: 'к',
  t: 'е',
  y: 'н',
  u: 'г',
  i: 'ш',
  o: 'щ',
  p: 'з',
  '[': 'х',
  ']': 'ї',
  a: 'ф',
  s: 'і',
  d: 'в',
  f: 'а',
  g: 'п',
  h: 'р',
  j: 'о',
  k: 'л',
  l: 'д',
  ';': 'ж',
  "'": 'є',
  z: 'я',
  x: 'ч',
  c: 'с',
  v: 'м',
  b: 'и',
  n: 'т',
  m: 'ь',
  ',': 'б',
  '.': 'ю',
}

export type BarcodeFormat = 'EAN-13' | 'UPC-A' | 'EAN-8' | 'GTIN-14' | 'GS1' | 'SCALE' | 'SKU'

export type ParsedBarcodeScan = {
  /** Primary normalized code to look up (e.g. "611698159668" even if scanned after stale text "газоно611698159668"). */
  code: string
  /** Detected retail barcode format. */
  format: BarcodeFormat
  /** Ordered unique lookup candidates (includes UPC-A <-> EAN-13 leading-zero variants, GS1 GTIN, layout flip). */
  candidates: string[]
  /** True when a trailing numeric barcode was rescued from stale text glued before it (e.g. "газоно611698159668"). */
  rescuedFromPrefix: boolean
  /** True when a valid EAN/UPC/GTIN checksum was verified. */
  validChecksum: boolean
  /** For weighted EAN-13 scale barcodes (prefixes 20..29): extracted PLU code & weight in kg if applicable. */
  scalePlu: string | null
  scaleWeightKg: number | null
}

/** Strips invisible scanner control prefixes/suffixes (CR, LF, TAB, GS1 \x1d) and trims spaces. */
export function sanitizeBarcode(raw: string): string {
  return raw.replace(/[\u0000-\u001f\u007f]+/g, '').trim()
}

/** Computes the GS1 Modulo-10 check digit for EAN-8 (7), UPC-A (11), EAN-13 (12), or GTIN-14 (13) bodies. */
export function computeGtinCheckDigit(body: string): string | null {
  if (!/^\d{7}$|^\d{11}$|^\d{12}$|^\d{13}$/.test(body)) return null
  let sum = 0
  for (let i = body.length - 1, pos = 0; i >= 0; i -= 1, pos += 1) {
    sum += Number(body[i]) * (pos % 2 === 0 ? 3 : 1)
  }
  return String((10 - (sum % 10)) % 10)
}

/** Standard GS1 Modulo-10 checksum validation for EAN-8, UPC-A (12), EAN-13, GTIN-14. */
export function isValidGtinChecksum(digits: string): boolean {
  if (!/^\d{8}$|^\d{12}$|^\d{13}$|^\d{14}$/.test(digits)) return false
  const actual = computeGtinCheckDigit(digits.slice(0, -1))
  return actual !== null && actual === digits[digits.length - 1]
}

/**
 * Converts a physical `KeyboardEvent.code` into its layout-independent ASCII character
 * so alphanumeric barcodes (Code 128 / Code 39 / SKU) scan accurately even when
 * Ukrainian or Russian keyboard layout is active on the cashier's workstation.
 */
export function physicalKeyFromCode(code: string, shiftKey: boolean): string | null {
  if (!code) return null

  if (code.startsWith('Digit') && code.length === 6) {
    const digit = code[5]
    if (!shiftKey) return digit
    const shifted: Record<string, string> = {
      '1': '!',
      '2': '@',
      '3': '#',
      '4': '$',
      '5': '%',
      '6': '^',
      '7': '&',
      '8': '*',
      '9': '(',
      '0': ')',
    }
    return shifted[digit] ?? digit
  }

  if (code.startsWith('Numpad') && code.length === 7 && code[6] >= '0' && code[6] <= '9') {
    return code[6]
  }

  if (code.startsWith('Key') && code.length === 4) {
    const letter = code[3]
    return shiftKey ? letter.toUpperCase() : letter.toLowerCase()
  }

  switch (code) {
    case 'Minus':
      return shiftKey ? '_' : '-'
    case 'NumpadSubtract':
      return '-'
    case 'Period':
    case 'NumpadDecimal':
      return '.'
    case 'Slash':
    case 'NumpadDivide':
      return '/'
    case 'Equal':
      return shiftKey ? '+' : '='
    case 'NumpadAdd':
      return '+'
    case 'Space':
      return ' '
    default:
      return null
  }
}

/**
 * If a cashier scans an alphanumeric barcode directly into the search input while
 * Ukrainian/Russian keyboard layout is active (e.g. "ЗМ-1042" instead of "PV-1042"),
 * converts it to the corresponding Latin QWERTY string for a fallback lookup.
 */
export function cyrillicToLatinBarcode(raw: string): string | null {
  const cleaned = sanitizeBarcode(raw)
  if (cleaned.length < 3 || /\s/.test(cleaned)) return null

  let changed = false
  let out = ''
  for (const ch of cleaned) {
    const lower = ch.toLowerCase()
    const mapped = CYRILLIC_TO_LATIN[lower]
    if (mapped) {
      changed = true
      out += ch !== lower ? mapped.toUpperCase() : mapped
    } else {
      out += ch
    }
  }
  return changed ? out : null
}

/** Converts Latin QWERTY mistyped Ukrainian search text (e.g. "ufpjy" -> "газон"). */
export function latinToUkrainianText(raw: string): string | null {
  const cleaned = sanitizeBarcode(raw)
  if (cleaned.length < 2) return null

  let changed = false
  let out = ''
  for (const ch of cleaned) {
    const lower = ch.toLowerCase()
    const mapped = LATIN_TO_UKRAINIAN[lower]
    if (mapped) {
      changed = true
      out += ch !== lower ? mapped.toUpperCase() : mapped
    } else {
      out += ch
    }
  }
  return changed ? out : null
}

function addGtin14PackagingVariants(set: Set<string>, body12: string): void {
  if (body12.length !== 12) return
  for (let ind = 0; ind <= 9; ind += 1) {
    const body13 = `${ind}${body12}`
    const check = computeGtinCheckDigit(body13)
    if (check !== null) set.add(`${body13}${check}`)
  }
}

function addNumericVariants(set: Set<string>, digits: string): void {
  set.add(digits)
  if (digits.length !== 15 && !isValidGtinChecksum(digits)) return
  if (digits.length !== 15 && digits.startsWith('0')) {
    const stripped = digits.replace(/^0+/, '')
    if (stripped.length >= 8) set.add(stripped)
  }
  if (digits.length === 12) {
    set.add(`0${digits}`)
    set.add(`00${digits}`)
    addGtin14PackagingVariants(set, `0${digits.slice(0, 11)}`)
  } else if (digits.length === 13) {
    set.add(`0${digits}`)
    if (digits.startsWith('0')) set.add(digits.slice(1))
    addGtin14PackagingVariants(set, digits.slice(0, 12))
  } else if (digits.length === 14) {
    const inner12 = digits.slice(1, 13)
    const eanCheck = computeGtinCheckDigit(inner12)
    if (eanCheck !== null) set.add(`${inner12}${eanCheck}`)
    if (inner12.startsWith('0')) {
      const upc11 = inner12.slice(1)
      const upcCheck = computeGtinCheckDigit(upc11)
      if (upcCheck !== null) set.add(`${upc11}${upcCheck}`)
    }
    if (digits.startsWith('0')) {
      const ean13 = digits.slice(1)
      set.add(ean13)
      if (ean13.startsWith('0')) set.add(ean13.slice(1))
    }
    addGtin14PackagingVariants(set, inner12)
  } else if (digits.length === 15) {
    const prefix13 = digits.slice(0, 13)
    if (isValidGtinChecksum(prefix13)) {
      addNumericVariants(set, prefix13)
    }
  }
}

/**
 * Full POS barcode parser supporting:
 * - EAN-13, UPC-A (12), EAN-8, GTIN-14 with leading-zero equivalence
 * - GS1-128 / DataMatrix `(01)<14-digit GTIN>...` or `01<14-digit GTIN>...`
 * - Glued stale-prefix recovery (e.g. "газоно611698159668" -> "611698159668")
 * - Weighted EAN-13 scale labels (prefix 20..29)
 * - Alphanumeric SKUs typed/scanned on Ukrainian layout
 */
export function parseBarcodeScan(raw: string): ParsedBarcodeScan {
  const cleaned = sanitizeBarcode(raw)
  const candidates = new Set<string>()
  let code = cleaned
  let format: BarcodeFormat = 'SKU'
  let rescuedFromPrefix = false
  let scalePlu: string | null = null
  let scaleWeightKg: number | null = null

  // 1. GS1-128 / DataMatrix with AI (01) GTIN-14
  const gs1Match =
    cleaned.match(/\(01\)(\d{14})/) ??
    cleaned.match(/^01(\d{14})(?:10|11|17|21|30|310\d)/)

  if (gs1Match) {
    const gtin14 = gs1Match[1]
    code = gtin14.startsWith('0') ? gtin14.slice(1) : gtin14
    format = 'GS1'
    addNumericVariants(candidates, gtin14)
    candidates.add(cleaned)
  } else {
    // 2. Glued stale text + trailing 8..15 digit barcode (e.g. "газоно611698159668")
    const glued = cleaned.match(/^([^\d].*?)(\d{8,15})$/)
    if (glued && glued[2].length >= 12 && /^[а-яіїєґ]{3,}$/iu.test(glued[1])) {
      code = glued[2]
      rescuedFromPrefix = true
      addNumericVariants(candidates, code)
    } else {
      const compactDigits = cleaned.replace(/\s+/g, '')
      if (/^\d{8,15}$/.test(compactDigits)) {
        code = compactDigits
        addNumericVariants(candidates, compactDigits)
      } else {
        candidates.add(cleaned)
        const latin = cyrillicToLatinBarcode(cleaned)
        if (latin) candidates.add(latin)
      }
    }
  }

  const validChecksum = /^\d+$/.test(code) ? isValidGtinChecksum(code) : false

  if (format !== 'GS1' && /^\d+$/.test(code)) {
    if (code.length === 13) {
      const prefix2 = Number(code.slice(0, 2))
      if (validChecksum && prefix2 >= 20 && prefix2 <= 29) {
        format = 'SCALE'
        scalePlu = code.slice(2, 7)
        const grams = Number(code.slice(7, 12))
        scaleWeightKg = Number.isFinite(grams) && grams > 0 ? grams / 1000 : null
      } else {
        format = 'EAN-13'
      }
    } else if (code.length === 12) {
      format = 'UPC-A'
    } else if (code.length === 8) {
      format = 'EAN-8'
    } else if (code.length === 14) {
      format = 'GTIN-14'
    }
  }

  return {
    code,
    format,
    candidates: Array.from(candidates).filter((c) => c.length > 0),
    rescuedFromPrefix,
    validChecksum,
    scalePlu,
    scaleWeightKg,
  }
}

/** True when focus is inside an editable form field that should receive normal typing. */
export function isEditableEventTarget(target: EventTarget | null): boolean {
  if (!target || typeof target !== 'object') return false
  const el = target as { tagName?: string; isContentEditable?: boolean }
  if (el.isContentEditable) return true
  const tag = el.tagName?.toUpperCase()
  return tag === 'INPUT' || tag === 'TEXTAREA' || tag === 'SELECT'
}

export function currentLookup<T>(batch: { query: string; items: T[]; quantity: number } | null, query: string) {
  return batch?.query === query ? batch : null
}

export function scaleFallback(scan: ReturnType<typeof parseBarcodeScan>) {
  return scan.format === 'SCALE' && scan.scalePlu && scan.scaleWeightKg
    ? { code: scan.scalePlu, quantity: scan.scaleWeightKg }
    : null
}

// Partial matches and inferred numeric suffixes require a cashier's choice.
export function uniqueScanMatch<T extends { exactMatch: boolean }>(items: T[], rescued: boolean): T | undefined {
  if (rescued) return undefined
  const exact = items.filter(item => item.exactMatch)
  return exact.length === 1 ? exact[0] : undefined
}

// Manual entry uses only the filtered catalog. Never auto-add a fuzzy hit or a product ID.
export function manualCatalogMatch<T extends { exactMatch: boolean; barcode?: string | null; sku: string }>(
  items: T[], term: string,
): T | undefined {
  const match = uniqueScanMatch(items, false)
  if (!term || !match) return undefined
  return match.barcode === term || match.sku.toLowerCase() === term.toLowerCase() ? match : undefined
}

export type ScanReview<T> = {
  kind: 'choose' | 'missing' | 'error'
  code: string
  items: T[]
  quantity: number
  bindable: boolean
}

type ScannableItem = { exactMatch: boolean; barcode: string | null; unit: string; sku: string }

// A failed request is never evidence that an identifier is free, or that PLU fallback is safe.
export async function resolvePosScan<T extends ScannableItem>(
  raw: string,
  lookup: (code: string) => Promise<T[] | undefined>,
): Promise<ScanReview<T> | { kind: 'add'; item: T; code: string; quantity: number }> {
  const parsed = parseBarcodeScan(raw)
  const code = parsed.rescuedFromPrefix ? raw.trim() : parsed.code
  const error: ScanReview<T> = { kind: 'error', code, items: [], quantity: 1, bindable: false }
  try {
    let items = await lookup(code)
    if (!items) return error
    let quantity = 1
    const scale = scaleFallback(parsed)
    if (items.length === 0 && scale) {
      items = await lookup(scale.code)
      if (!items) return error
      quantity = scale.quantity
      // A PLU can also be the internal code of an unrelated piece product.
      items = items.filter(item => /^(кг|kg)\.?$/i.test(item.unit.trim()))
    }
    if (!items.length) {
      const bindable = !parsed.rescuedFromPrefix && parsed.format !== 'SCALE' &&
        (parsed.format !== 'SKU' || /^\d{6,15}$/.test(code))
      return { kind: 'missing', code, items, quantity, bindable }
    }
    const exact = uniqueScanMatch(items, parsed.rescuedFromPrefix)
    if (exact) {
      const stored = exact.barcode?.replace(/\s/g, '')
      // A legacy SKU + truncated EAN can match several valid GTINs. Ask before selling.
      const truncated = stored?.length === 15 && stored.startsWith(exact.sku.trim()) &&
        !parsed.candidates.includes(stored) && !parsed.candidates.includes(stored.slice(0, 13))
      if (!truncated) return { kind: 'add', item: exact, code, quantity }
    }
    return { kind: 'choose', code, items, quantity, bindable: false }
  } catch {
    return error
  }
}
