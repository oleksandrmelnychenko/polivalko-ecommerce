import type {
  Run,
  YoyCategoryMonthsResponse,
  YoyCategoryNode,
  YoyDelta,
  YoyDeltaStatus,
  YoyGroupBy,
  YoyMetric,
  YoyNodePairCounts,
  YoyProductMonthRow,
  YoyProductMonthsResponse,
  YoyProductRow,
  YoyProductsResponse,
  YoySortKey,
  YoyTreeResponse,
  YoyTrend,
  YoyWindowMode,
  YoyYearCell,
} from './businessAnalytics'

const YEARS = ['2024', '2025', '2026'] as const
const MONTH_SHORT = ['Січ', 'Лют', 'Бер', 'Кві', 'Тра', 'Чер', 'Лип', 'Сер', 'Вер', 'Жов', 'Лис', 'Гру']
const MONTH_FULL = [
  'Січень',
  'Лютий',
  'Березень',
  'Квітень',
  'Травень',
  'Червень',
  'Липень',
  'Серпень',
  'Вересень',
  'Жовтень',
  'Листопад',
  'Грудень',
]
// Seasonal weight curve for garden & irrigation store (spring-summer peak)
const SEASON_WEIGHTS = [0.03, 0.04, 0.09, 0.14, 0.17, 0.15, 0.12, 0.1, 0.07, 0.04, 0.03, 0.02]

type SeedSku = {
  id: string
  sku: string
  name: string
  brand: string
  unit: string
  rootId: string
  rootName: string
  catId: string
  catName: string
  stock: number
  price24: number
  price25: number
  price26: number
  qty24: number
  qty25: number
  qty26: number
  marginPct: number
}

const SEED_SKUS: SeedSku[] = [
  // Системи поливу -> Крапельний полив
  {
    id: 'sku-drip-tape',
    sku: '11201',
    name: 'Крапельна стрічка Irritec 16 мм (100 м)',
    brand: 'Irritec',
    unit: 'шт',
    rootId: 'cat-irrigation',
    rootName: 'Системи поливу',
    catId: 'cat-drip',
    catName: 'Крапельний полив',
    stock: 48,
    price24: 490,
    price25: 530,
    price26: 560,
    qty24: 320,
    qty25: 410,
    qty26: 520,
    marginPct: 38,
  },
  {
    id: 'sku-drip-fitting',
    sku: '11214',
    name: 'Стартовий кран для крапельної стрічки з гумкою',
    brand: 'Irritec',
    unit: 'шт',
    rootId: 'cat-irrigation',
    rootName: 'Системи поливу',
    catId: 'cat-drip',
    catName: 'Крапельний полив',
    stock: 640,
    price24: 18,
    price25: 20,
    price26: 22,
    qty24: 2800,
    qty25: 3400,
    qty26: 4100,
    marginPct: 46,
  },
  {
    id: 'sku-drip-emitter',
    sku: '11229',
    name: 'Крапельниця регульована 0–70 л/год',
    brand: 'Irritec',
    unit: 'шт',
    rootId: 'cat-irrigation',
    rootName: 'Системи поливу',
    catId: 'cat-drip',
    catName: 'Крапельний полив',
    stock: 310,
    price24: 7.5,
    price25: 8,
    price26: 8.5,
    qty24: 4200,
    qty25: 4900,
    qty26: 5400,
    marginPct: 50,
  },
  {
    id: 'sku-pe-pipe',
    sku: '11245',
    name: 'Труба магістральна ПЕ 32 мм PN6 (бухта 100 м)',
    brand: 'Presto-PS',
    unit: 'м',
    rootId: 'cat-irrigation',
    rootName: 'Системи поливу',
    catId: 'cat-drip',
    catName: 'Крапельний полив',
    stock: 190,
    price24: 26,
    price25: 28,
    price26: 31,
    qty24: 1850,
    qty25: 2100,
    qty26: 2450,
    marginPct: 31,
  },

  // Системи поливу -> Дощувачі та зрошувачі
  {
    id: 'sku-hunter-pgp',
    sku: '11610',
    name: 'Дощувач роторний Hunter PGP-ADJ',
    brand: 'Hunter',
    unit: 'шт',
    rootId: 'cat-irrigation',
    rootName: 'Системи поливу',
    catId: 'cat-sprinklers',
    catName: 'Дощувачі та зрошувачі',
    stock: 72,
    price24: 720,
    price25: 760,
    price26: 790,
    qty24: 210,
    qty25: 265,
    qty26: 340,
    marginPct: 35,
  },
  {
    id: 'sku-hunter-psu',
    sku: '11622',
    name: 'Вієрний дощувач Hunter PSU-04 з форсункою 12A',
    brand: 'Hunter',
    unit: 'шт',
    rootId: 'cat-irrigation',
    rootName: 'Системи поливу',
    catId: 'cat-sprinklers',
    catName: 'Дощувачі та зрошувачі',
    stock: 135,
    price24: 215,
    price25: 230,
    price26: 245,
    qty24: 540,
    qty25: 680,
    qty26: 820,
    marginPct: 40,
  },
  {
    id: 'sku-hunter-mp',
    sku: '11648',
    name: 'Форсунка Hunter MP Rotator 2000 (90–210°)',
    brand: 'Hunter',
    unit: 'шт',
    rootId: 'cat-irrigation',
    rootName: 'Системи поливу',
    catId: 'cat-sprinklers',
    catName: 'Дощувачі та зрошувачі',
    stock: 95,
    price24: 340,
    price25: 365,
    price26: 390,
    qty24: 0,
    qty25: 190,
    qty26: 310,
    marginPct: 42,
  },

  // Системи поливу -> Контролери та клапани (частина в падінні / нульовий залишок)
  {
    id: 'sku-hunter-node',
    sku: '11699',
    name: 'Автоматичний контролер Hunter NODE 100 valve-B',
    brand: 'Hunter',
    unit: 'шт',
    rootId: 'cat-irrigation',
    rootName: 'Системи поливу',
    catId: 'cat-controllers',
    catName: 'Контролери та клапани',
    stock: 0,
    price24: 3450,
    price25: 3620,
    price26: 3768,
    qty24: 48,
    qty25: 62,
    qty26: 28,
    marginPct: 44,
  },
  {
    id: 'sku-hunter-pgv',
    sku: '11704',
    name: 'Електромагнітний клапан Hunter PGV-101G (1")',
    brand: 'Hunter',
    unit: 'шт',
    rootId: 'cat-irrigation',
    rootName: 'Системи поливу',
    catId: 'cat-controllers',
    catName: 'Контролери та клапани',
    stock: 19,
    price24: 1120,
    price25: 1180,
    price26: 1290,
    qty24: 95,
    qty25: 112,
    qty26: 84,
    marginPct: 37,
  },

  // Добрива та захист -> Добрива Agrecol
  {
    id: 'sku-agrecol-lawn',
    sku: '10731',
    name: 'Агреколь для газонів швидкий килимовий ефект (5 кг)',
    brand: 'Agrecol',
    unit: 'шт',
    rootId: 'cat-fertilizers',
    rootName: 'Добрива та захист',
    catId: 'cat-agrecol',
    catName: 'Добрива Agrecol',
    stock: 26,
    price24: 680,
    price25: 720,
    price26: 754,
    qty24: 165,
    qty25: 215,
    qty26: 290,
    marginPct: 38,
  },
  {
    id: 'sku-agrecol-conifer',
    sku: '10717',
    name: 'Агреколь для хвойних (1.2 кг)',
    brand: 'Agrecol',
    unit: 'шт',
    rootId: 'cat-fertilizers',
    rootName: 'Добрива та захист',
    catId: 'cat-agrecol',
    catName: 'Добрива Agrecol',
    stock: 54,
    price24: 225,
    price25: 240,
    price26: 251,
    qty24: 380,
    qty25: 440,
    qty26: 510,
    marginPct: 34,
  },
  {
    id: 'sku-agrecol-autumn',
    sku: '11886',
    name: 'Агреколь для газону осіннє (3 кг)',
    brand: 'Agrecol',
    unit: 'шт',
    rootId: 'cat-fertilizers',
    rootName: 'Добрива та захист',
    catId: 'cat-agrecol',
    catName: 'Добрива Agrecol',
    stock: 14,
    price24: 410,
    price25: 435,
    price26: 455,
    qty24: 140,
    qty25: 175,
    qty26: 195,
    marginPct: 27,
  },

  // Добрива та захист -> Засоби захисту рослин
  {
    id: 'sku-avadar',
    sku: '8589',
    name: 'Авадар 20 г (інсектицид)',
    brand: 'Сімейний Сад',
    unit: 'шт',
    rootId: 'cat-fertilizers',
    rootName: 'Добрива та захист',
    catId: 'cat-protection',
    catName: 'Засоби захисту рослин',
    stock: 0,
    price24: 16,
    price25: 18,
    price26: 20,
    qty24: 1400,
    qty25: 1650,
    qty26: 920,
    marginPct: 50,
  },
  {
    id: 'sku-skor',
    sku: '8612',
    name: 'Фунгіцид Скор 250 EC (2 мл)',
    brand: 'Syngenta',
    unit: 'шт',
    rootId: 'cat-fertilizers',
    rootName: 'Добрива та захист',
    catId: 'cat-protection',
    catName: 'Засоби захисту рослин',
    stock: 88,
    price24: 48,
    price25: 54,
    price26: 62,
    qty24: 950,
    qty25: 1120,
    qty26: 980,
    marginPct: 41,
  },

  // Насіння -> Газонні трави
  {
    id: 'sku-barenbrug',
    sku: '14011',
    name: 'Газонна трава Barenbrug Sport (5 кг)',
    brand: 'Barenbrug',
    unit: 'шт',
    rootId: 'cat-seeds',
    rootName: 'Насіння',
    catId: 'cat-lawn',
    catName: 'Газонні трави',
    stock: 22,
    price24: 1850,
    price25: 1990,
    price26: 2150,
    qty24: 68,
    qty25: 84,
    qty26: 118,
    marginPct: 33,
  },
  {
    id: 'sku-seedera-lawn',
    sku: '14025',
    name: 'Газонна трава Посухостійка SeedEra (1 кг)',
    brand: 'SeedEra',
    unit: 'шт',
    rootId: 'cat-seeds',
    rootName: 'Насіння',
    catId: 'cat-lawn',
    catName: 'Газонні трави',
    stock: 41,
    price24: 320,
    price25: 345,
    price26: 370,
    qty24: 190,
    qty25: 230,
    qty26: 265,
    marginPct: 39,
  },

  // Насіння -> Насіння овочів (з новими SKU у 2026)
  {
    id: 'sku-tomato-pink',
    sku: '14308',
    name: 'Томат Пінк Парадайз F1 (100 нас.)',
    brand: 'Sakata',
    unit: 'шт',
    rootId: 'cat-seeds',
    rootName: 'Насіння',
    catId: 'cat-veg',
    catName: 'Насіння овочів',
    stock: 35,
    price24: 0,
    price25: 0,
    price26: 420,
    qty24: 0,
    qty25: 0,
    qty26: 185,
    marginPct: 45,
  },
  {
    id: 'sku-cucumber-artist',
    sku: '14319',
    name: 'Огірок Артист F1 (50 нас.)',
    brand: 'Bejo',
    unit: 'шт',
    rootId: 'cat-seeds',
    rootName: 'Насіння',
    catId: 'cat-veg',
    catName: 'Насіння овочів',
    stock: 64,
    price24: 165,
    price25: 180,
    price26: 195,
    qty24: 260,
    qty25: 310,
    qty26: 390,
    marginPct: 43,
  },

  // Садовий інструмент (прямі SKU без підкатегорій, один без продажів у 2026)
  {
    id: 'sku-felco-2',
    sku: '19002',
    name: 'Секатор садовий Felco 2',
    brand: 'Felco',
    unit: 'шт',
    rootId: 'cat-tools',
    rootName: 'Садовий інструмент',
    catId: 'cat-tools',
    catName: 'Садовий інструмент',
    stock: 11,
    price24: 2450,
    price25: 2650,
    price26: 2790,
    qty24: 34,
    qty25: 42,
    qty26: 51,
    marginPct: 32,
  },
  {
    id: 'sku-hose-50',
    sku: '19044',
    name: 'Шланг садовий армований 3/4" (50 м)',
    brand: 'Presto-PS',
    unit: 'шт',
    rootId: 'cat-tools',
    rootName: 'Садовий інструмент',
    catId: 'cat-tools',
    catName: 'Садовий інструмент',
    stock: 8,
    price24: 1380,
    price25: 1490,
    price26: 1620,
    qty24: 75,
    qty25: 92,
    qty26: 64,
    marginPct: 36,
  },
  {
    id: 'sku-spray-gun',
    sku: '19077',
    name: 'Пістолет-розпилювач металевий 7 режимів',
    brand: 'Presto-PS',
    unit: 'шт',
    rootId: 'cat-tools',
    rootName: 'Садовий інструмент',
    catId: 'cat-tools',
    catName: 'Садовий інструмент',
    stock: 0,
    price24: 310,
    price25: 340,
    price26: 340,
    qty24: 140,
    qty25: 165,
    qty26: 0,
    marginPct: 44,
  },
]

function round2(v: number): number {
  return Math.round(v * 100) / 100
}

function emptyCell(): YoyYearCell {
  return {
    net: 0,
    gross: 0,
    returns: 0,
    profit: 0,
    coverage: 100,
    margin: null,
    qty: 0,
    soldQty: 0,
    returnedQty: 0,
    avgPrice: null,
    lines: 0,
  }
}

function windowFactor(fromMonth: number, toMonth: number): number {
  let sum = 0
  for (let m = fromMonth; m <= toMonth; m++) {
    sum += SEASON_WEIGHTS[m - 1] ?? 0.08
  }
  return sum
}

function makeSkuCell(sku: SeedSku, year: string, factor: number): YoyYearCell {
  const baseQty = year === '2024' ? sku.qty24 : year === '2025' ? sku.qty25 : sku.qty26
  const price = year === '2024' ? sku.price24 : year === '2025' ? sku.price25 : sku.price26
  const qty = Math.round(baseQty * factor)
  if (qty <= 0 || price <= 0) return emptyCell()
  const returnedQty = qty > 25 ? Math.max(1, Math.round(qty * 0.02)) : 0
  const soldQty = qty + returnedQty
  const gross = round2(soldQty * price)
  const returns = round2(returnedQty * price)
  const net = round2(gross - returns)
  const profit = round2(net * (sku.marginPct / 100))
  return {
    net,
    gross,
    returns,
    profit,
    coverage: 100,
    margin: sku.marginPct,
    qty,
    soldQty,
    returnedQty,
    avgPrice: price,
    lines: Math.max(1, Math.round(qty / 4)),
  }
}

function sumCells(cells: YoyYearCell[], mixedUnits: boolean): YoyYearCell {
  let net = 0
  let gross = 0
  let returns = 0
  let profit = 0
  let qty = 0
  let soldQty = 0
  let returnedQty = 0
  let lines = 0
  for (const c of cells) {
    net += c.net
    gross += c.gross
    returns += c.returns
    profit += c.profit ?? 0
    qty += c.qty ?? 0
    soldQty += c.soldQty ?? 0
    returnedQty += c.returnedQty ?? 0
    lines += c.lines
  }
  net = round2(net)
  gross = round2(gross)
  returns = round2(returns)
  profit = round2(profit)
  return {
    net,
    gross,
    returns,
    profit,
    coverage: net > 0 ? 100 : null,
    margin: net > 0 ? round2((profit / net) * 100) : null,
    qty: mixedUnits ? null : qty,
    soldQty: mixedUnits ? null : soldQty,
    returnedQty: mixedUnits ? null : returnedQty,
    avgPrice: !mixedUnits && qty > 0 ? round2(net / qty) : null,
    lines,
  }
}

function computeDelta(base: YoyYearCell | undefined, comp: YoyYearCell | undefined, metric: YoyMetric): YoyDelta {
  const bNet = base?.net ?? 0
  const cNet = comp?.net ?? 0
  const bProf = base?.profit ?? 0
  const cProf = comp?.profit ?? 0
  const bQty = base?.qty ?? null
  const cQty = comp?.qty ?? null
  const netAbs = round2(cNet - bNet)
  const netPct = bNet > 0 ? round2(((cNet - bNet) / bNet) * 100) : null
  const profitAbs = round2(cProf - bProf)
  const profitPct = bProf > 0 ? round2(((cProf - bProf) / bProf) * 100) : null
  const qtyAbs = bQty != null && cQty != null ? round2(cQty - bQty) : null
  const qtyPct = bQty != null && cQty != null && bQty > 0 ? round2(((cQty - bQty) / bQty) * 100) : null
  const avgPriceAbs =
    base?.avgPrice != null && comp?.avgPrice != null ? round2(comp.avgPrice - base.avgPrice) : null
  const avgPricePct =
    base?.avgPrice != null && comp?.avgPrice != null && base.avgPrice > 0
      ? round2(((comp.avgPrice - base.avgPrice) / base.avgPrice) * 100)
      : null
  const marginDiff =
    base?.margin != null && comp?.margin != null ? round2(comp.margin - base.margin) : null

  const bVal = metric === 'profit' ? bProf : metric === 'qty' ? (bQty ?? 0) : bNet
  const cVal = metric === 'profit' ? cProf : metric === 'qty' ? (cQty ?? 0) : cNet
  let status: YoyDeltaStatus = 'flat'
  if (bVal <= 0 && cVal > 0) status = 'new'
  else if (bVal > 0 && cVal <= 0) status = 'lost'
  else if (cVal > bVal * 1.01) status = 'growing'
  else if (cVal < bVal * 0.99) status = 'falling'

  return { netAbs, netPct, profitAbs, profitPct, qtyAbs, qtyPct, avgPriceAbs, avgPricePct, marginDiff, status }
}

function parseQuery(paramsStr: string) {
  const p = new URLSearchParams(paramsStr)
  const windowMode = (p.get('window') as YoyWindowMode) || 'ytd'
  const quarter = p.get('quarter') ? Number(p.get('quarter')) : null
  let fromMonth = Number(p.get('fromMonth')) || 1
  let toMonth = Number(p.get('toMonth')) || 12
  let windowLabel = 'Увесь рік (Січ–Гру)'
  if (windowMode === 'ytd') {
    fromMonth = 1
    toMonth = 12
    windowLabel = 'З початку року (YTD)'
  } else if (windowMode === 'quarter' && quarter && quarter >= 1 && quarter <= 4) {
    fromMonth = (quarter - 1) * 3 + 1
    toMonth = quarter * 3
    windowLabel = `${quarter} квартал (${MONTH_SHORT[fromMonth - 1]}–${MONTH_SHORT[toMonth - 1]})`
  } else if (windowMode === 'months') {
    windowLabel =
      fromMonth === toMonth
        ? MONTH_FULL[fromMonth - 1] ?? `Місяць ${fromMonth}`
        : `${MONTH_SHORT[fromMonth - 1]}–${MONTH_SHORT[toMonth - 1]}`
  }
  const baseYear = p.get('baseYear') || '2025'
  const compareYear = p.get('compareYear') || '2026'
  const metric = (p.get('metric') as YoyMetric) || 'net'
  const trend = (p.get('trend') as YoyTrend) || 'all'
  const sort = (p.get('sort') as YoySortKey) || 'compare_desc'
  const groupBy = (p.get('groupBy') as YoyGroupBy) || 'category'
  const search = (p.get('search') || '').trim().toLowerCase()
  const brandFilter = (p.get('brand') || '').trim()
  const stockout = p.get('stockout') === '1' || p.get('stockout') === 'true'
  const priceUpQtyDown = p.get('priceUpQtyDown') === '1' || p.get('priceUpQtyDown') === 'true'
  return {
    p,
    windowMode,
    windowLabel,
    quarter,
    fromMonth,
    toMonth,
    baseYear,
    compareYear,
    metric,
    trend,
    sort,
    groupBy,
    search,
    brandFilter,
    stockout,
    priceUpQtyDown,
  }
}

function buildProductRow(sku: SeedSku, factor: number, baseYear: string, compareYear: string, metric: YoyMetric): YoyProductRow {
  const byYear: Record<string, YoyYearCell> = {}
  for (const y of YEARS) byYear[y] = makeSkuCell(sku, y, factor)
  return {
    id: sku.id,
    catalogId: sku.id,
    name: sku.name,
    sku: sku.sku,
    brand: sku.brand,
    unit: sku.unit,
    category: sku.catId,
    stock: sku.stock,
    byYear,
    delta: computeDelta(byYear[baseYear], byYear[compareYear], metric),
  }
}

function pairCounts(rows: YoyProductRow[]): YoyNodePairCounts {
  let n = 0
  let lost = 0
  let growing = 0
  let falling = 0
  let stockoutFalling = 0
  for (const r of rows) {
    if (r.delta.status === 'new') n++
    else if (r.delta.status === 'lost') lost++
    else if (r.delta.status === 'growing') growing++
    else if (r.delta.status === 'falling') {
      falling++
      if (r.stock === 0) stockoutFalling++
    }
  }
  return { new: n, lost, growing, falling, stockoutFalling }
}

function makeNode(
  id: string,
  name: string,
  depth: number,
  rows: YoyProductRow[],
  children: YoyCategoryNode[],
  baseYear: string,
  compareYear: string,
  metric: YoyMetric,
  searchActive: boolean,
): YoyCategoryNode {
  const units = new Set(rows.map((r) => r.unit))
  const mixedUnits = units.size > 1
  const unit = mixedUnits ? '' : (rows[0]?.unit ?? 'шт')
  const byYear: Record<string, YoyYearCell> = {}
  for (const y of YEARS) {
    byYear[y] = sumCells(
      rows.map((r) => r.byYear[y] ?? emptyCell()),
      mixedUnits,
    )
  }
  const directRows = children.length === 0 ? rows : []
  const pairKey = `${baseYear}:${compareYear}`
  return {
    id,
    name,
    depth,
    skuCount: rows.length,
    directSkuCount: directRows.length,
    childCount: children.length,
    unit,
    mixedUnits,
    byYear,
    delta: computeDelta(byYear[baseYear], byYear[compareYear], metric),
    skuPairCounts: { [pairKey]: pairCounts(rows) },
    children,
    ...(searchActive && children.length === 0
      ? { matchedProducts: rows, matchedProductsTotal: rows.length }
      : {}),
  }
}

function filterRows(rows: YoyProductRow[], q: ReturnType<typeof parseQuery>): YoyProductRow[] {
  return rows.filter((r) => {
    if (q.brandFilter && r.brand !== q.brandFilter) return false
    if (q.search && !`${r.name} ${r.sku} ${r.brand}`.toLowerCase().includes(q.search)) return false
    if (q.trend !== 'all' && r.delta.status !== q.trend) return false
    if (q.stockout && !(r.stock === 0 && (r.delta.status === 'falling' || r.delta.status === 'lost'))) return false
    if (
      q.priceUpQtyDown &&
      !((r.delta.avgPricePct ?? 0) > 0 && (r.delta.qtyPct ?? 0) < 0)
    ) {
      return false
    }
    return true
  })
}

function buildMockYoyTree(paramsStr: string): YoyTreeResponse {
  const q = parseQuery(paramsStr)
  const factor = windowFactor(q.fromMonth, q.toMonth)
  const allRows = SEED_SKUS.map((s) => buildProductRow(s, factor, q.baseYear, q.compareYear, q.metric))
  const visibleRows = filterRows(allRows, q)

  const nodes: YoyCategoryNode[] = []
  if (q.groupBy === 'brand') {
    const byBrand = new Map<string, YoyProductRow[]>()
    for (const r of visibleRows) {
      const list = byBrand.get(r.brand) ?? []
      list.push(r)
      byBrand.set(r.brand, list)
    }
    for (const [brand, bRows] of byBrand.entries()) {
      nodes.push(makeNode(`brand:${brand}`, brand, 0, bRows, [], q.baseYear, q.compareYear, q.metric, Boolean(q.search)))
    }
  } else {
    const rootOrder = Array.from(new Map(SEED_SKUS.map((s) => [s.rootId, s.rootName])).entries())
    for (const [rootId, rootName] of rootOrder) {
      const rootSkus = SEED_SKUS.filter((s) => s.rootId === rootId)
      const rootVisible = visibleRows.filter((r) => rootSkus.some((s) => s.id === r.id))
      if (rootVisible.length === 0) continue

      const subOrder = Array.from(
        new Map(rootSkus.filter((s) => s.catId !== rootId).map((s) => [s.catId, s.catName])).entries(),
      )
      const children: YoyCategoryNode[] = []
      for (const [catId, catName] of subOrder) {
        const subRows = rootVisible.filter((r) => r.category === catId)
        if (subRows.length === 0) continue
        children.push(makeNode(catId, catName, 1, subRows, [], q.baseYear, q.compareYear, q.metric, Boolean(q.search)))
      }
      nodes.push(makeNode(rootId, rootName, 0, rootVisible, children, q.baseYear, q.compareYear, q.metric, Boolean(q.search)))
    }
  }

  const allUnits = new Set(visibleRows.map((r) => r.unit))
  const mixedUnits = allUnits.size > 1
  const summaryByYear: Record<string, YoyYearCell> = {}
  const skuCountByYear: Record<string, number> = {}
  for (const y of YEARS) {
    summaryByYear[y] = sumCells(
      visibleRows.map((r) => r.byYear[y] ?? emptyCell()),
      mixedUnits,
    )
    skuCountByYear[y] = visibleRows.filter((r) => (r.byYear[y]?.net ?? 0) > 0).length
  }

  const metricAbs = (n: YoyCategoryNode) =>
    q.metric === 'profit'
      ? (n.delta.profitAbs ?? 0)
      : q.metric === 'qty'
        ? (n.delta.qtyAbs ?? 0)
        : (n.delta.netAbs ?? 0)
  const metricPct = (n: YoyCategoryNode) =>
    q.metric === 'profit'
      ? n.delta.profitPct
      : q.metric === 'qty'
        ? n.delta.qtyPct
        : n.delta.netPct
  const metricVal = (n: YoyCategoryNode) =>
    q.metric === 'profit'
      ? (n.byYear[q.compareYear]?.profit ?? 0)
      : q.metric === 'qty'
        ? (n.byYear[q.compareYear]?.qty ?? 0)
        : (n.byYear[q.compareYear]?.net ?? 0)

  const sortedByDelta = [...nodes].sort((a, b) => metricAbs(b) - metricAbs(a))
  const topG = sortedByDelta.find((n) => metricAbs(n) > 0) ?? null
  const topF = [...nodes].sort((a, b) => metricAbs(a) - metricAbs(b)).find((n) => metricAbs(n) < 0) ?? null

  const pc = pairCounts(visibleRows)
  const priceUpQtyDownCount = visibleRows.filter(
    (r) => (r.delta.avgPricePct ?? 0) > 0 && (r.delta.qtyPct ?? 0) < 0,
  ).length
  const brands = Array.from(new Set(SEED_SKUS.map((s) => s.brand))).sort()

  return {
    asOf: '2026-12-14',
    window: q.windowMode,
    windowLabel: q.windowLabel,
    quarter: q.quarter,
    fromMonth: q.fromMonth,
    toMonth: q.toMonth,
    years: [...YEARS],
    partialYear: null,
    baseYear: q.baseYear,
    compareYear: q.compareYear,
    metric: q.metric,
    trend: q.trend,
    sort: q.sort,
    groupBy: q.groupBy,
    search: q.search,
    stockout: q.stockout,
    priceUpQtyDown: q.priceUpQtyDown,
    summary: {
      byYear: summaryByYear,
      delta: computeDelta(summaryByYear[q.baseYear], summaryByYear[q.compareYear], q.metric),
      mixedUnits,
      unit: mixedUnits ? '' : (visibleRows[0]?.unit ?? 'шт'),
      topGrowing: topG
        ? { id: topG.id, name: topG.name, deltaAbs: metricAbs(topG), deltaPct: metricPct(topG), compareValue: metricVal(topG) }
        : null,
      topFalling: topF
        ? { id: topF.id, name: topF.name, deltaAbs: metricAbs(topF), deltaPct: metricPct(topF), compareValue: metricVal(topF) }
        : null,
      activeSkusCompare: skuCountByYear[q.compareYear] ?? 0,
      activeSkusBase: skuCountByYear[q.baseYear] ?? 0,
      newSkusCount: pc.new,
      lostSkusCount: pc.lost,
      stockoutFallingCount: pc.stockoutFalling,
      priceUpQtyDownCount,
      skuCountByYear,
      skuPairStats: {
        [`${q.baseYear}:${q.compareYear}`]: {
          activeBase: skuCountByYear[q.baseYear] ?? 0,
          activeCompare: skuCountByYear[q.compareYear] ?? 0,
          newCount: pc.new,
          lostCount: pc.lost,
          stockoutFallingCount: pc.stockoutFalling,
          priceUpQtyDownCount,
        },
      },
      totalGroups: nodes.length,
    },
    nodes,
    options: {
      org: [{ value: 'org-1', label: 'ФОП Полі-Валько' }],
      store: [{ value: 'store-1', label: 'Основний склад' }],
      brand: brands.map((b) => ({ value: b, label: b })),
      origin: [
        { value: 'accounting', label: 'Облік (накладні й чеки)' },
        { value: 'web', label: 'Інтернет-магазин' },
      ],
      years: [...YEARS],
    },
  }
}

function buildMockYoyProducts(paramsStr: string): YoyProductsResponse {
  const q = parseQuery(paramsStr)
  const category = q.p.get('category') || ''
  const scope = (q.p.get('scope') as 'direct' | 'subtree') || 'direct'
  const page = Math.max(1, Number(q.p.get('page')) || 1)
  const pageSize = Math.max(1, Number(q.p.get('pageSize')) || 200)
  const factor = windowFactor(q.fromMonth, q.toMonth)

  let matchedSkus: SeedSku[]
  let categoryName = category
  if (category.startsWith('brand:')) {
    const brand = category.slice('brand:'.length)
    categoryName = brand
    matchedSkus = SEED_SKUS.filter((s) => s.brand === brand)
  } else {
    matchedSkus = SEED_SKUS.filter((s) =>
      scope === 'subtree' ? s.catId === category || s.rootId === category : s.catId === category,
    )
    categoryName = matchedSkus[0]?.catName ?? matchedSkus[0]?.rootName ?? category
  }

  const rows = filterRows(
    matchedSkus.map((s) => buildProductRow(s, factor, q.baseYear, q.compareYear, q.metric)),
    q,
  )
  const start = (page - 1) * pageSize
  return {
    rows: rows.slice(start, start + pageSize),
    total: rows.length,
    page,
    pageSize,
    category,
    categoryName,
    scope,
    years: [...YEARS],
    baseYear: q.baseYear,
    compareYear: q.compareYear,
    window: q.windowMode,
    quarter: q.quarter,
    fromMonth: q.fromMonth,
    toMonth: q.toMonth,
    totalPages: Math.max(1, Math.ceil(rows.length / pageSize)),
  }
}

function buildMonthlyRows(skus: SeedSku[], baseYear: string, compareYear: string, metric: YoyMetric): YoyProductMonthRow[] {
  const mixedUnits = new Set(skus.map((s) => s.unit)).size > 1
  return MONTH_SHORT.map((label, idx) => {
    const w = SEASON_WEIGHTS[idx] ?? 0.08
    const byYear: Record<string, YoyYearCell> = {}
    for (const y of YEARS) {
      byYear[y] = sumCells(
        skus.map((s) => makeSkuCell(s, y, w)),
        mixedUnits,
      )
    }
    return {
      month: idx + 1,
      label,
      fullLabel: MONTH_FULL[idx] ?? label,
      byYear,
      delta: computeDelta(byYear[baseYear], byYear[compareYear], metric),
    }
  })
}

function buildMockYoyCategoryMonths(paramsStr: string): YoyCategoryMonthsResponse {
  const q = parseQuery(paramsStr)
  const category = q.p.get('category') || ''
  const scope = (q.p.get('scope') as 'direct' | 'subtree') || 'subtree'
  const skus = category.startsWith('brand:')
    ? SEED_SKUS.filter((s) => s.brand === category.slice('brand:'.length))
    : SEED_SKUS.filter((s) => (scope === 'subtree' ? s.catId === category || s.rootId === category : s.catId === category))
  const list = skus.length > 0 ? skus : SEED_SKUS
  const name = category.startsWith('brand:')
    ? category.slice('brand:'.length)
    : list[0]?.catId === category
      ? list[0].catName
      : list[0]?.rootName ?? 'Усі категорії'
  const mixedUnits = new Set(list.map((s) => s.unit)).size > 1
  const months = buildMonthlyRows(list, q.baseYear, q.compareYear, q.metric)
  const totalsByYear: Record<string, YoyYearCell> = {}
  for (const y of YEARS) {
    totalsByYear[y] = sumCells(
      months.map((m) => m.byYear[y] ?? emptyCell()),
      mixedUnits,
    )
  }
  return {
    asOf: '2026-12-14',
    category: {
      id: category,
      name,
      categoryPath: list[0] && list[0].rootId !== list[0].catId && list[0].catId === category ? `${list[0].rootName} / ${name}` : name,
      scope,
      skuCount: list.length,
      unit: mixedUnits ? '' : (list[0]?.unit ?? 'шт'),
      mixedUnits,
    },
    years: [...YEARS],
    baseYear: q.baseYear,
    compareYear: q.compareYear,
    totalsByYear,
    delta: computeDelta(totalsByYear[q.baseYear], totalsByYear[q.compareYear], q.metric),
    months,
  }
}

function buildMockYoyProductMonths(paramsStr: string): YoyProductMonthsResponse {
  const q = parseQuery(paramsStr)
  const productId = q.p.get('product') || ''
  const sku = SEED_SKUS.find((s) => s.id === productId) ?? SEED_SKUS[0]
  const months = buildMonthlyRows([sku], q.baseYear, q.compareYear, q.metric)
  const totalsByYear: Record<string, YoyYearCell> = {}
  for (const y of YEARS) {
    totalsByYear[y] = sumCells(
      months.map((m) => m.byYear[y] ?? emptyCell()),
      false,
    )
  }
  return {
    asOf: '2026-12-14',
    product: {
      id: sku.id,
      catalogId: sku.id,
      name: sku.name,
      sku: sku.sku,
      brand: sku.brand,
      unit: sku.unit,
      mixedUnits: false,
      category: sku.catId,
      categoryPath: sku.rootId === sku.catId ? sku.catName : `${sku.rootName} / ${sku.catName}`,
      stock: sku.stock,
    },
    years: [...YEARS],
    baseYear: q.baseYear,
    compareYear: q.compareYear,
    totalsByYear,
    delta: computeDelta(totalsByYear[q.baseYear], totalsByYear[q.compareYear], q.metric),
    months,
  }
}

export function buildLocalYoyMock(op: string, params: string): unknown | undefined {
  switch (op) {
    case 'yoy':
      return buildMockYoyTree(params)
    case 'yoy-products':
      return buildMockYoyProducts(params)
    case 'yoy-category-months':
      return buildMockYoyCategoryMonths(params)
    case 'yoy-product-months':
      return buildMockYoyProductMonths(params)
    case 'status':
      return {
        state: 'ready',
        updated: '2026-12-14T12:00:00Z',
        error: null,
        version: 'local-test',
        policiesWritable: false,
      } satisfies Run
    default:
      return undefined
  }
}
