const ONES_M = ['', 'один', 'два', 'три', 'чотири', 'п’ять', 'шість', 'сім', 'вісім', 'дев’ять']
const ONES_F = ['', 'одна', 'дві', 'три', 'чотири', 'п’ять', 'шість', 'сім', 'вісім', 'дев’ять']
const TEENS = [
  'десять', 'одинадцять', 'дванадцять', 'тринадцять', 'чотирнадцять',
  'п’ятнадцять', 'шістнадцять', 'сімнадцять', 'вісімнадцять', 'дев’ятнадцять',
]
const TENS = ['', '', 'двадцять', 'тридцять', 'сорок', 'п’ятдесят', 'шістдесят', 'сімдесят', 'вісімдесят', 'дев’яносто']
const HUNDREDS = ['', 'сто', 'двісті', 'триста', 'чотириста', 'п’ятсот', 'шістсот', 'сімсот', 'вісімсот', 'дев’ятсот']

function plural(n: number, forms: [string, string, string]): string {
  const mod100 = Math.abs(n) % 100
  const mod10 = mod100 % 10
  if (mod100 >= 11 && mod100 <= 19) return forms[2]
  if (mod10 === 1) return forms[0]
  if (mod10 >= 2 && mod10 <= 4) return forms[1]
  return forms[2]
}

function tripletToWords(n: number, feminine: boolean): string {
  const parts: string[] = []
  const h = Math.floor(n / 100)
  const rem = n % 100
  const t = Math.floor(rem / 10)
  const o = rem % 10
  if (h > 0) parts.push(HUNDREDS[h])
  if (rem >= 10 && rem <= 19) {
    parts.push(TEENS[rem - 10])
  } else {
    if (t > 0) parts.push(TENS[t])
    if (o > 0) parts.push(feminine ? ONES_F[o] : ONES_M[o])
  }
  return parts.join(' ')
}

/** Converts a numeric UAH amount (e.g. 2345.5) into Ukrainian legal wording for invoices and waybills. */
export function uahInWords(amount: number): string {
  const safe = Number.isFinite(amount) ? Math.abs(amount) : 0
  const totalKopecks = Math.round(safe * 100)
  const hryvnias = Math.floor(totalKopecks / 100)
  const kopecks = totalKopecks % 100

  const words: string[] = []
  if (hryvnias === 0) {
    words.push('нуль')
  } else {
    const billions = Math.floor(hryvnias / 1_000_000_000)
    const millions = Math.floor((hryvnias % 1_000_000_000) / 1_000_000)
    const thousands = Math.floor((hryvnias % 1_000_000) / 1_000)
    const rest = hryvnias % 1_000

    if (billions > 0) {
      words.push(tripletToWords(billions, false), plural(billions, ['мільярд', 'мільярди', 'мільярдів']))
    }
    if (millions > 0) {
      words.push(tripletToWords(millions, false), plural(millions, ['мільйон', 'мільйони', 'мільйонів']))
    }
    if (thousands > 0) {
      words.push(tripletToWords(thousands, true), plural(thousands, ['тисяча', 'тисячі', 'тисяч']))
    }
    if (rest > 0) {
      words.push(tripletToWords(rest, true))
    }
  }

  const uahWord = plural(hryvnias, ['гривня', 'гривні', 'гривень'])
  const kopWord = plural(kopecks, ['копійка', 'копійки', 'копійок'])
  const kopStr = String(kopecks).padStart(2, '0')
  const sentence = `${words.join(' ')} ${uahWord} ${kopStr} ${kopWord}`.trim()
  return sentence.charAt(0).toUpperCase() + sentence.slice(1)
}
