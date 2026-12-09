import { api, requestJson, type JsonApiResult } from '@/shared/api/client'
import { withCsrf } from '@/shared/api/csrf'
import type {
  AdjustUpstreamPriceChange,
  BulkLinkItemRequest,
  BulkLinkResultDto,
  CompetitorCellDto,
  DiscoverMatchesRequest,
  DiscoveredCatalogMatchDto,
  ParsedOfferPreviewDto,
  ParsePreviewRequest,
  PriceBenchmarkMatrixDto,
  PriceBenchmarkSiteDto,
  PriceBenchmarkWorkspaceDetailDto,
  PriceBenchmarkWorkspaceSummaryDto,
  RefreshPriceBenchmarksRequest,
  RefreshPriceBenchmarksResultDto,
  UpsertCompetitorLinkRequest,
  UpsertPriceBenchmarkSiteRequest,
  UpsertPriceBenchmarkWorkspaceRequest,
} from './types'

const BASE_PATH = '/api/v1/console/price-benchmarks'

function getJson<T>(path: string, init?: RequestInit): Promise<JsonApiResult<T>> {
  return requestJson<T>(`${BASE_PATH}${path}`, init)
}

function mutateJson<T>(path: string, method: 'POST' | 'PUT' | 'DELETE', body?: unknown): Promise<JsonApiResult<T>> {
  return withCsrf((headers) =>
    getJson<T>(path, {
      method,
      headers: body !== undefined ? { ...headers, 'Content-Type': 'application/json' } : headers,
      body: body !== undefined ? JSON.stringify(body) : undefined,
    }),
  )
}

export function getBenchmarkSites() {
  return getJson<{ items: PriceBenchmarkSiteDto[] }>('/sites', { cache: 'no-store' })
}

export function saveBenchmarkSite(siteId: string | null, body: UpsertPriceBenchmarkSiteRequest) {
  return siteId
    ? mutateJson<PriceBenchmarkSiteDto>(`/sites/${encodeURIComponent(siteId)}`, 'PUT', body)
    : mutateJson<PriceBenchmarkSiteDto>('/sites', 'POST', body)
}

export function deleteBenchmarkSite(siteId: string) {
  return mutateJson<void>(`/sites/${encodeURIComponent(siteId)}`, 'DELETE')
}

export function previewOfferParse(body: ParsePreviewRequest) {
  return mutateJson<ParsedOfferPreviewDto>('/parse-preview', 'POST', body)
}

export function getBenchmarkWorkspaces() {
  return getJson<{ items: PriceBenchmarkWorkspaceSummaryDto[] }>('/workspaces', { cache: 'no-store' })
}

export function getBenchmarkWorkspace(workspaceId: string) {
  return getJson<PriceBenchmarkWorkspaceDetailDto>(`/workspaces/${encodeURIComponent(workspaceId)}`, {
    cache: 'no-store',
  })
}

export function saveBenchmarkWorkspace(workspaceId: string | null, body: UpsertPriceBenchmarkWorkspaceRequest) {
  return workspaceId
    ? mutateJson<PriceBenchmarkWorkspaceDetailDto>(`/workspaces/${encodeURIComponent(workspaceId)}`, 'PUT', body)
    : mutateJson<PriceBenchmarkWorkspaceDetailDto>('/workspaces', 'POST', body)
}

export function deleteBenchmarkWorkspace(workspaceId: string) {
  return mutateJson<void>(`/workspaces/${encodeURIComponent(workspaceId)}`, 'DELETE')
}

export function getBenchmarkMatrix(workspaceId: string, params?: { search?: string; onlyLinked?: boolean }) {
  const qs = new URLSearchParams()
  if (params?.search?.trim()) qs.set('search', params.search.trim())
  if (params?.onlyLinked) qs.set('onlyLinked', 'true')
  const suffix = qs.toString() ? `?${qs.toString()}` : ''
  return getJson<PriceBenchmarkMatrixDto>(`/workspaces/${encodeURIComponent(workspaceId)}/matrix${suffix}`, {
    cache: 'no-store',
  })
}

export function upsertCompetitorLink(body: UpsertCompetitorLinkRequest) {
  return mutateJson<CompetitorCellDto>('/links', 'PUT', body)
}

export function deleteCompetitorLink(linkId: string) {
  return mutateJson<void>(`/links/${encodeURIComponent(linkId)}`, 'DELETE')
}

export function refreshBenchmarkPrices(body: RefreshPriceBenchmarksRequest) {
  return mutateJson<RefreshPriceBenchmarksResultDto>('/refresh', 'POST', body)
}

export function discoverCompetitorMatches(body: DiscoverMatchesRequest) {
  return mutateJson<{ items: DiscoveredCatalogMatchDto[] }>('/discover-matches', 'POST', body)
}

export function saveBulkCompetitorLinks(items: BulkLinkItemRequest[]) {
  return mutateJson<BulkLinkResultDto>('/links/bulk', 'POST', { items })
}

export function getCatalogCategories() {
  return api.GET('/api/v1/console/catalog/categories')
}

export function getCatalogBrands() {
  return api.GET('/api/v1/console/catalog/brands')
}

export function searchCatalogProducts(q: string, signal?: AbortSignal) {
  return api.GET('/api/v1/console/catalog/products', {
    params: {
      query: {
        q: q.trim() || undefined,
        page: 1,
        pageSize: 30,
        archived: false,
      },
    },
    signal,
  })
}

export function applyUpstreamPriceChanges(changes: AdjustUpstreamPriceChange[]) {
  return withCsrf((headers) =>
    api.POST('/api/v1/console/catalog/products/price', {
      headers,
      body: { changes },
    }),
  )
}
