import test from 'node:test'
import assert from 'node:assert/strict'
import { ean13CheckDigit, generateInternalEan13, isValidEan13, renderBarcodeSvg, buildNbuPaymentQrUrl, renderNbuPaymentQrSvg } from './barcodes.ts'
import { uahInWords } from './moneyWordsUk.ts'

test('ean13 check digit and validation match real Ukrainian product barcode', () => {
  assert.equal(ean13CheckDigit('482013378007'), '7')
  assert.equal(isValidEan13('4820133780077'), true)
  assert.equal(isValidEan13('4820133780078'), false)
  assert.equal(isValidEan13('12345'), false)
})

test('generateInternalEan13 produces valid 200-prefix EAN-13', () => {
  const fromSku = generateInternalEan13('8652')
  assert.equal(fromSku.startsWith('200'), true)
  assert.equal(fromSku.length, 13)
  assert.equal(isValidEan13(fromSku), true)

  const randomCode = generateInternalEan13()
  assert.equal(randomCode.startsWith('200'), true)
  assert.equal(isValidEan13(randomCode), true)
})

test('renderBarcodeSvg renders EAN-13 and Code 128B SVGs', () => {
  const eanSvg = renderBarcodeSvg('4820133780077')
  assert.match(eanSvg, /^<svg/)
  assert.match(eanSvg, /4820133780077/)

  const code128Svg = renderBarcodeSvg('1539W7266')
  assert.match(code128Svg, /^<svg/)
  assert.match(code128Svg, /1539W7266/)
})

test('buildNbuPaymentQrUrl encodes valid NBU v002 link', () => {
  const url = buildNbuPaymentQrUrl({
    recipientName: 'ФОП Валко Анатолій Борисович',
    iban: 'UA583220010000026006380088785',
    taxId: '2386511720',
    amount: 1250.5,
    purpose: 'Оплата рахунку № 12',
  })
  assert.ok(url)
  assert.equal(url.startsWith('https://bank.gov.ua/qr/'), true)
  const decoded = Buffer.from(url.replace('https://bank.gov.ua/qr/', ''), 'base64url').toString('utf8')
  assert.match(decoded, /^BCD\n002\n1\nUCT\n\nФОП Валко Анатолій Борисович\nUA583220010000026006380088785\nUAH1250\.50\n2386511720/)
})

test('payment QR loads its renderer on demand and skips incomplete details', async () => {
  const sample = { recipientName: 'Тест', iban: 'UA000000000000000000000000000', amount: 1, purpose: 'Тест' }
  assert.equal(await renderNbuPaymentQrSvg({ ...sample, iban: '' }), null)
  assert.match(await renderNbuPaymentQrSvg(sample), /^<svg\b/)
})

test('uahInWords formats Ukrainian hryvnias and kopecks grammatically', () => {
  assert.equal(uahInWords(0), 'Нуль гривень 00 копійок')
  assert.equal(uahInWords(1.01), 'Одна гривня 01 копійка')
  assert.equal(uahInWords(2.02), 'Дві гривні 02 копійки')
  assert.equal(uahInWords(2345.5), 'Дві тисячі триста сорок п’ять гривень 50 копійок')
  assert.equal(uahInWords(11011.15), 'Одинадцять тисяч одинадцять гривень 15 копійок')
})
