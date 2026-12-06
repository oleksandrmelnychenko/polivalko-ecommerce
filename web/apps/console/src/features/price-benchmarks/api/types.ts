import type { components } from '@polivalko/shared/api/schema'

export type DomainParserProfileDto = {
  priceSelector?: string | null
  oldPriceSelector?: string | null
  availabilitySelector?: string | null
  titleSelector?: string | null
  skuSelector?: string | null
  catalogItemSelector?: string | null
  catalogLinkSelector?: string | null
  catalogPriceSelector?: string | null
  catalogTitleSelector?: string | null
  inStockPatterns?: string | null
  outOfStockPatterns?: string | null
}

export type PriceBenchmarkSiteDto = {
  id: string
  name: string
  domain: string
  baseUrl: string
  color: string
  isEnabled: boolean
  sortOrder: number
  parserProfile: DomainParserProfileDto | null
  linksCount: number
  lastParsedAt: string | null
}

export type UpsertPriceBenchmarkSiteRequest = {
  name: string
  baseUrl: string
  color: string
  isEnabled: boolean
  sortOrder: number
  parserProfile: DomainParserProfileDto | null
}

export type ParsePreviewRequest = {
  url?: string | null
  rawContent?: string | null
  siteId?: string | null
  parserProfile?: DomainParserProfileDto | null
}

export type ParsedOfferPreviewDto = {
  success: boolean
  url: string | null
  domain: string | null
  title: string | null
  externalSku: string | null
  price: number | null
  oldPrice: number | null
  currency: string
  inStock: boolean | null
  sourceMethod: string | null
  error: string | null
}

export type PriceBenchmarkWorkspaceSummaryDto = {
  id: string
  name: string
  description: string | null
  categoryId: string | null
  siteCount: number
  updatedAt: string
}

export type WorkspaceScopeDto = {
  categoryId: string | null
  includeSubcategories: boolean
  brandIds: string[]
  onlyInStock: boolean
  onlyVisible: boolean
  search: string | null
  includedProductIds: string[]
  excludedProductIds: string[]
}

export type TableColumnPin = 'left' | 'right' | null

export type ColumnLayoutItemDto = {
  key: string
  visible: boolean
  pinned: TableColumnPin
  width: number | null
}

export type TableGroupBy = 'none' | 'category' | 'brand'
export type TableDensity = 'compact' | 'comfortable'

export type WorkspaceTableConfigDto = {
  columns: ColumnLayoutItemDto[]
  groupBy: TableGroupBy
  density: TableDensity
  highlightThresholdPct: number
  showSparklines: boolean
}

export type FormulaBaseSource =
  | 'min_competitor'
  | 'avg_competitor'
  | 'median_competitor'
  | 'max_competitor'
  | 'specific_site'
  | 'purchase_cost'
  | 'current_price'

export type FormulaRoundingMode = 'none' | 'int' | '5' | '10' | '9' | '99'

export type FormulaOldPriceRule = 'unchanged' | 'clear' | 'previous_when_lowered' | 'max_market'

export type WorkspaceFormulaDto = {
  baseSource: FormulaBaseSource
  specificSiteId: string | null
  ignoreOutOfStockCompetitors: boolean
  adjustmentPercent: number
  adjustmentFixed: number
  minMarginPercent: number | null
  minMarkupFixed: number | null
  maxChangePercent: number | null
  roundingMode: FormulaRoundingMode
  oldPriceRule: FormulaOldPriceRule
}

export type PriceBenchmarkWorkspaceDetailDto = {
  id: string
  name: string
  description: string | null
  scope: WorkspaceScopeDto
  siteIds: string[]
  tableConfig: WorkspaceTableConfigDto
  formula: WorkspaceFormulaDto
  updatedAt: string
}

export type UpsertPriceBenchmarkWorkspaceRequest = {
  name: string
  description: string | null
  scope: WorkspaceScopeDto
  siteIds: string[]
  tableConfig: WorkspaceTableConfigDto
  formula: WorkspaceFormulaDto
}

export type PriceHistoryPointDto = {
  capturedAt: string
  price: number | null
  inStock: boolean | null
}

export type CompetitorCellDto = {
  linkId: string
  siteId: string
  productUrl: string
  externalTitle: string | null
  externalSku: string | null
  price: number | null
  oldPrice: number | null
  manualPriceOverride: number | null
  inStock: boolean | null
  currency: string
  sourceMethod: string | null
  lastParsedAt: string | null
  lastError: string | null
  previousPrice: number | null
  history: PriceHistoryPointDto[]
}

export type PriceBenchmarkRowDto = {
  productId: string
  sku: string
  navkoloId: string | null
  name: string
  slug: string
  imageUrl: string | null
  categoryId: string
  categoryName: string
  parentCategoryId: string | null
  parentCategoryName: string | null
  brandId: string | null
  brandName: string | null
  availableStock: number
  isVisible: boolean
  price: number
  oldPrice: number | null
  priceUpdatedAt: string
  purchaseCost: number | null
  purchaseDate: string | null
  supplierName: string | null
  recommendedPrice: number | null
  recommendedOldPrice: number | null
  links: Record<string, CompetitorCellDto>
}

export type PriceBenchmarkMatrixSummaryDto = {
  totalProducts: number
  linkedProducts: number
  withPurchaseCost: number
  cheaperThanMarket: number
  moreExpensiveThanMarket: number
  parseErrors: number
}

export type PriceBenchmarkMatrixDto = {
  workspace: PriceBenchmarkWorkspaceDetailDto
  sites: PriceBenchmarkSiteDto[]
  rows: PriceBenchmarkRowDto[]
  summary: PriceBenchmarkMatrixSummaryDto
}

export type UpsertCompetitorLinkRequest = {
  productId: string
  siteId: string
  productUrl: string
  parseNow: boolean
  manualPriceOverride: number | null
}

export type RefreshPriceBenchmarksRequest = {
  workspaceId?: string | null
  productIds?: string[] | null
  siteIds?: string[] | null
  linkIds?: string[] | null
}

export type RefreshPriceBenchmarksResultDto = {
  total: number
  succeeded: number
  failed: number
  updatedCells: CompetitorCellDto[]
}

export type DiscoverMatchesRequest = {
  siteId: string
  workspaceId?: string | null
  categoryId?: string | null
  sourceUrl?: string | null
  rawContent?: string | null
}

export type ProductMatchCandidateDto = {
  productId: string
  sku: string
  name: string
  currentPrice: number
  confidence: number
  matchReason: string
}

export type DiscoveredCatalogMatchDto = {
  externalUrl: string
  externalTitle: string
  externalSku: string | null
  price: number | null
  oldPrice: number | null
  inStock: boolean | null
  candidates: ProductMatchCandidateDto[]
}

export type BulkLinkItemRequest = {
  productId: string
  siteId: string
  productUrl: string
  externalTitle?: string | null
  externalSku?: string | null
  initialPrice?: number | null
  initialOldPrice?: number | null
  initialInStock?: boolean | null
}

export type BulkLinkResultDto = {
  saved: number
}

export type CatalogCategoryDto = components['schemas']['ConsoleCategoryDto']
export type CatalogBrandDto = components['schemas']['BrandDto']
export type CatalogProductListItemDto = components['schemas']['ConsoleProductListItemDto']
export type AdjustUpstreamPriceChange = components['schemas']['AdjustUpstreamPriceChange']
export type AdjustUpstreamPriceConflict = components['schemas']['AdjustUpstreamPriceConflict']
