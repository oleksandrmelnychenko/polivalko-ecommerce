import assert from 'node:assert/strict'
import test from 'node:test'
import {
  cyrillicToLatinBarcode,
  isEditableEventTarget,
  isValidGtinChecksum,
  latinToUkrainianText,
  parseBarcodeScan,
  physicalKeyFromCode,
  sanitizeBarcode,
  uniqueScanMatch,
  manualCatalogMatch,
  resolvePosScan,
  currentLookup,
  scaleFallback,
} from './barcodeScanner.ts'

test('manual Enter only adds a unique literal barcode or SKU in the current catalog', () => {
  const item = { exactMatch: true, barcode: '0012345678905', sku: 'Ab-33' }
  const other = { ...item, barcode: '1111111111111', sku: 'YY-7' }
  const partial = { ...other, exactMatch: false }
  assert.equal(manualCatalogMatch([partial, item], item.barcode), item)
  assert.equal(manualCatalogMatch([item], 'ab-33'), item)
  assert.equal(manualCatalogMatch([item], '12345678905'), undefined)
  assert.equal(manualCatalogMatch([partial], partial.sku), undefined)
  assert.equal(manualCatalogMatch([item, other], item.barcode), undefined)
  assert.equal(manualCatalogMatch([], item.barcode), undefined)
})

test('invalid GTIN never invents a different code, mixed script prefixes remain literal', () => {
  for (const raw of ['14821234567893', '4821234567890', 'ABВ4821234567895']) {
    const scan = parseBarcodeScan(raw)
    assert.equal(scan.rescuedFromPrefix, false)
    assert.equal(scan.candidates.some(value => /^\d+$/.test(value) && value !== raw), false)
  }
  assert.equal(parseBarcodeScan('АБВ4821234567895').rescuedFromPrefix, true)
})

test('a cashier choice keeps the label weight and cannot reuse an earlier query', () => {
  const scale = scaleFallback(parseBarcodeScan('2012345007505'))
  assert.deepEqual(scale, { code: '12345', quantity: 0.75 })
  const batch = { query: '2012345007505', items: ['a', 'b'], quantity: scale.quantity }
  assert.equal(currentLookup(batch, batch.query).quantity, 0.75)
  assert.equal(currentLookup(batch, '12345'), null)
  assert.equal(scaleFallback(parseBarcodeScan('2012345000001')), null)
})

test('sanitizeBarcode strips control prefixes/suffixes and trims', () => {
  assert.equal(sanitizeBarcode('  4820012345678\r\n'), '4820012345678')
  assert.equal(sanitizeBarcode('\u001d014820012345678\t'), '014820012345678')
})

test('physicalKeyFromCode decodes digits and Latin letters independent of OS layout', () => {
  assert.equal(physicalKeyFromCode('Digit4', false), '4')
  assert.equal(physicalKeyFromCode('Numpad8', false), '8')
  assert.equal(physicalKeyFromCode('KeyP', true), 'P')
  assert.equal(physicalKeyFromCode('KeyV', false), 'v')
  assert.equal(physicalKeyFromCode('Minus', false), '-')
  assert.equal(physicalKeyFromCode('Minus', true), '_')
  assert.equal(physicalKeyFromCode('ArrowDown', false), null)
})

test('cyrillicToLatinBarcode and latinToUkrainianText handle bidirectional layout typos', () => {
  assert.equal(cyrillicToLatinBarcode('ЗМ-1042'), 'PV-1042')
  assert.equal(cyrillicToLatinBarcode('вуьщ-006'), 'demo-006')
  assert.equal(cyrillicToLatinBarcode('4820012345678'), null)
  assert.equal(cyrillicToLatinBarcode('дощувач роторний'), null)

  assert.equal(latinToUkrainianText('ufpjy'), 'газон')
  assert.equal(latinToUkrainianText('ikfyu 30'), 'шланг 30')
})

test('isValidGtinChecksum validates EAN-13, UPC-A, EAN-8, and GTIN-14', () => {
  assert.equal(isValidGtinChecksum('4820024700016'), true)
  assert.equal(isValidGtinChecksum('4820024700017'), false)
  assert.equal(isValidGtinChecksum('036000291452'), true)
  assert.equal(isValidGtinChecksum('96385074'), true)
})

test('parseBarcodeScan rescues glued stale prefix like газоно611698159668 and expands UPC-A/EAN-13/GTIN-14', () => {
  const parsed = parseBarcodeScan('газоно611698159668')
  assert.equal(parsed.code, '611698159668')
  assert.equal(parsed.rescuedFromPrefix, true)
  assert.equal(parsed.format, 'UPC-A')
  assert.ok(parsed.candidates.includes('611698159668'))
  assert.ok(parsed.candidates.includes('0611698159668'))
  assert.ok(parsed.candidates.includes('00611698159668'))

  // Real Hunter rotator UPC-A <-> GTIN-14 box indicator (20...) bidirectional match
  const rotator = parseBarcodeScan('611698152850')
  assert.ok(rotator.candidates.includes('20611698152854'))
  const rotatorBox = parseBarcodeScan('20611698152854')
  assert.equal(rotatorBox.format, 'GTIN-14')
  assert.ok(rotatorBox.candidates.includes('611698152850'))
  assert.ok(rotatorBox.candidates.includes('0611698152850'))

  // Corrupted 15-digit DNTrade double-scan rescues valid 13-digit EAN-13
  const doubleScan = parseBarcodeScan('482307371011148')
  assert.ok(doubleScan.candidates.includes('4823073710111'))
})

test('parseBarcodeScan parses GS1-128 GTIN-14 and extracts EAN-13', () => {
  const parsed = parseBarcodeScan('(01)04820024700016(17)261231')
  assert.equal(parsed.format, 'GS1')
  assert.equal(parsed.code, '4820024700016')
  assert.equal(parsed.validChecksum, true)
  assert.ok(parsed.candidates.includes('4820024700016'))
  assert.ok(parsed.candidates.includes('04820024700016'))
})

test('parseBarcodeScan recognizes weighted scale EAN-13 barcodes (20..29)', () => {
  // 22 + 12345 + 00500 -> check digit: compute for 221234500500
  // body = 2 2 1 2 3 4 5 0 0 5 0 0 -> check = 6? Let's test actual valid check digit:
  // sum = 0*3 + 0*1 + 5*3 + 0*1 + 0*3 + 5*1 + 4*3 + 3*1 + 2*3 + 1*1 + 2*3 + 2*1 = 0+0+15+0+0+5+12+3+6+1+6+2 = 50 -> check = 0
  const parsed = parseBarcodeScan('2212345005000')
  assert.equal(parsed.format, 'SCALE')
  assert.equal(parsed.validChecksum, true)
  assert.equal(parsed.scalePlu, '12345')
  assert.equal(parsed.scaleWeightKg, 0.5)
})

test('isEditableEventTarget detects form inputs and contentEditable', () => {
  assert.equal(isEditableEventTarget({ tagName: 'INPUT' }), true)
  assert.equal(isEditableEventTarget({ tagName: 'textarea' }), true)
  assert.equal(isEditableEventTarget({ tagName: 'SELECT' }), true)
  assert.equal(isEditableEventTarget({ tagName: 'DIV', isContentEditable: true }), true)
  assert.equal(isEditableEventTarget({ tagName: 'BUTTON' }), false)
  assert.equal(isEditableEventTarget(null), false)
})

test('letter-prefixed SKUs never turn into a numeric scan', () => {
  for (const sku of ['X12785640', 'T02227834', 'T-02227834', 'ABC123456789012']) {
    const parsed = parseBarcodeScan(sku)
    assert.equal(parsed.code, sku)
    assert.equal(parsed.rescuedFromPrefix, false)
  }
})

test('scanner never selects a partial, ambiguous or prefix-only hit automatically', () => {
  const hit = { exactMatch: true }
  const partial = { exactMatch: false }
  assert.equal(uniqueScanMatch([partial], false), undefined)
  assert.equal(uniqueScanMatch([hit, hit], false), undefined)
  assert.equal(uniqueScanMatch([hit], true), undefined)
  assert.equal(uniqueScanMatch([partial, hit], false), hit)
})

test('failed scans do not suggest binding or retry a scale barcode as PLU', async () => {
  const calls = []
  for (const mode of ['offline', 'http-error']) {
    const result = await resolvePosScan('2012345007505', async code => {
      calls.push(code)
      if (mode === 'offline') throw new Error('offline')
      return undefined
    })
    assert.equal(result.kind, 'error')
    assert.equal(result.bindable, false)
  }
  assert.deepEqual(calls, ['2012345007505', '2012345007505'])
})

test('weighted scans cannot sell a piece product as a fraction', async () => {
  const label = '2012345007505'
  const item = { sku: '12345', barcode: null, unit: 'шт', exactMatch: true }
  const run = items => resolvePosScan(label, async code => code === label ? [] : items)
  const wrongUnit = await run([item])
  assert.equal(wrongUnit.kind, 'missing')
  assert.equal(wrongUnit.bindable, false)
  const kilos = { ...item, unit: 'кг' }
  assert.deepEqual(await run([kilos]), { kind: 'add', item: kilos, quantity: 0.75, code: label })
  const choice = await run([kilos, { ...kilos, sku: 'other' }])
  assert.equal(choice.kind, 'choose')
  assert.equal(choice.quantity, 0.75)
})

test('legacy SKU plus truncated EAN needs manual confirmation even for a valid check digit', async () => {
  const item = { sku: '97715', barcode: '977156411501311', unit: 'шт', exactMatch: true }
  for (const code of ['6411501311993', '6411501311009']) {
    const result = await resolvePosScan(code, async () => [item])
    assert.equal(result.kind, 'choose')
  }
  const literal = await resolvePosScan(item.barcode, async () => [item])
  assert.equal(literal.kind, 'add')
})
